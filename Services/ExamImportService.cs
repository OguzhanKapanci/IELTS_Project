using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using IELTS_Project.Data;
using IELTS_Project.Models;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // JSON dosyalarındaki şema
    // Listening dosyalarında ayrıca "speakers" ve "script" var; konuşmanın metni (transcript) bunlardan çıkarılır.
    // Writing dosyalarında "task" var (görev metni, kelime sınırı, varsa grafik verisi); soru grubu yok.
    public record ImportFileDto(TestDto Test, PassageDto Passage, List<GroupDto> QuestionGroups,
                                Dictionary<string, SpeakerDto>? Speakers = null, List<ScriptItemDto>? Script = null,
                                JsonElement? Task = null);
    public record TestDto(string Title, string? Skill, string? Module, int TotalMinutes, int TotalQuestions);
    public record PassageDto(int Order, string Title, int EstimatedMinutes, bool IsApproved, JsonElement? Paragraphs, string? AudioPath);
    public record GroupDto(int Order, string Type, int StartNumber, int EndNumber, string Instructions,
                           List<string>? Options, int? WordLimit, List<QuestionDto> Questions,
                           List<OptionDto>? OptionList = null, JsonElement? Layout = null);
    public record QuestionDto(int Number, string Text, string Answer, List<string>? AcceptedAnswers,
                              List<OptionDto>? Options = null);
    public record OptionDto(string Key, string Text);
    public record SpeakerDto(string Name, string? Voice, string? Lang);
    // Script öğesi: { "s": "rec", "text": "...", "q": [1] }  |  { "narrator": "..." }  |  { "pause": 30 }
    public record ScriptItemDto(string? S, string? Text, List<int>? Q, string? Narrator, double? Pause);

    // Sonuç sayfasında gösterilen transcript satırı
    public record TranscriptLineDto(string Speaker, string Text, List<int>? Q);

    public class ExamImportService
    {
        private readonly AppDbContext _db;
        private readonly ILogger<ExamImportService> _logger;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public ExamImportService(AppDbContext db, ILogger<ExamImportService> logger)
        {
            _db = db;
            _logger = logger;
        }

        // Klasördeki tüm .json dosyalarını içe aktarır. Daha önce aktarılanları atlar.
        public async Task ImportFolderAsync(string folder)
        {
            if (!Directory.Exists(folder))
            {
                _logger.LogWarning("SeedData klasörü bulunamadı: {Folder}", folder);
                return;
            }

            // Yönetim panelinden yapılan düzeltmeler dosyaların üstüne uygulanır
            var fixes = (await _db.ContentFixes.AsNoTracking()
                    .Select(f => new { Fix = f, f.ExamPassage.ExamTest.Title, f.ExamPassage.Order })
                    .ToListAsync())
                .ToLookup(x => (x.Title, x.Order), x => x.Fix);

            foreach (var file in Directory.GetFiles(folder, "*.json").OrderBy(f => f))
            {
                try
                {
                    var imported = (await ImportFileAsync(file, (title, order) => fixes[(title, order)])).Changed;
                    _logger.LogInformation("{File}: {Result}", Path.GetFileName(file),
                        imported ? "içe aktarıldı" : "zaten var, atlandı");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "{File} içe aktarılamadı", Path.GetFileName(file));
                }
            }
        }

        // Hangi bölüm hangi dosyadan geldi (açılışta dolar; yönetim paneli dosyayı buradan bulur)
        private static readonly ConcurrentDictionary<(string Title, int Order), string> Files = new();

        public static string? FileOf(string testTitle, int passageOrder) => Files.GetValueOrDefault((testTitle, passageOrder));

        // Changed: bir şey eklendi ya da güncellendi. Raised: cevap düzeltmesiyle puanı yükselen deneme sayısı.
        public record ImportResult(bool Changed, int Raised = 0);

        // fromPanel: değişiklik yönetim panelinden geliyor. Panelde yalnızca düzeltme yapılabildiği için
        // bölüm "yeniden yazılmış" sayılmaz (eski sonuçlar görünmeye devam eder), değişen cevaplar yeniden puanlanır.
        public async Task<ImportResult> ImportFileAsync(string path, Func<string, int, IEnumerable<ContentFix>> fixesFor, bool fromPanel = false)
        {
            var json = await File.ReadAllTextAsync(path);
            var dto = JsonSerializer.Deserialize<ImportFileDto>(json, JsonOptions)
                      ?? throw new InvalidDataException("JSON okunamadı.");
            Files[(dto.Test.Title, dto.Passage.Order)] = path;

            var fixes = fixesFor(dto.Test.Title, dto.Passage.Order).ToList();
            if (fixes.Count > 0)
            {
                var root = JsonNode.Parse(json)!;
                foreach (var stale in ContentPatcher.Apply(root, fixes))
                    _logger.LogWarning("{Title} / bölüm {Order}: paneldeki düzeltme uygulanmadı, dosya sonradan değişmiş ({Path})",
                        dto.Test.Title, dto.Passage.Order, stale.Path);
                dto = JsonSerializer.Deserialize<ImportFileDto>(root.ToJsonString(ContentPatcher.Json), JsonOptions)!;
            }

            Validate(dto);

            var test = await _db.ExamTests
                .Include(t => t.Passages)
                .FirstOrDefaultAsync(t => t.Title == dto.Test.Title);

            if (test == null)
            {
                test = new ExamTest
                {
                    Title = dto.Test.Title,
                    Skill = Enum.TryParse<ExamSkill>(dto.Test.Skill, true, out var skill) ? skill : ExamSkill.Reading,
                    Module = dto.Test.Module ?? "Academic",
                    TotalMinutes = dto.Test.TotalMinutes,
                    TotalQuestions = dto.Test.TotalQuestions
                };
                _db.ExamTests.Add(test);
            }

            var existing = test.Passages.FirstOrDefault(p => p.Order == dto.Passage.Order);
            if (existing != null)
            {
                // Dosya değiştiyse metin (passage, transcript, görev) ve soru grupları güncellenir.
                // Soru kayıtları silinmez, numarasına göre yerinde güncellenir: geçmiş denemelerin cevapları o kayıtlara bağlı.
                // Soru numaraları değiştiyse grup güncellenmez (eski cevaplar yanlış soruya bağlanmasın).
                var changed = false;
                var content = BuildContentJson(dto);
                var oldContent = existing.ContentJson;
                if (existing.ContentJson != content)
                {
                    existing.ContentJson = content;
                    changed = true;
                }
                var sameText = !changed || PlainText(oldContent) == PlainText(content);
                if (existing.Title != dto.Passage.Title)
                {
                    existing.Title = dto.Passage.Title;
                    changed = true;
                }

                if (existing.AudioPath != dto.Passage.AudioPath || existing.EstimatedMinutes != dto.Passage.EstimatedMinutes)
                {
                    existing.AudioPath = dto.Passage.AudioPath;
                    existing.EstimatedMinutes = dto.Passage.EstimatedMinutes;
                    changed = true;
                }
                if (test.TotalMinutes != dto.Test.TotalMinutes)
                {
                    test.TotalMinutes = dto.Test.TotalMinutes;
                    changed = true;
                }

                var groups = await _db.QuestionGroups.Include(g => g.Questions)
                    .Where(g => g.ExamPassageId == existing.Id).ToListAsync();

                // Bölüm yeniden yazıldıysa grupların sınırları değişmiş olabilir (ör. 5+5 yerine 4+6).
                // Soru numaraları bölüm genelinde aynıysa gruplar yeniden kurulur, soru kayıtları numarasına göre taşınır:
                // geçmiş denemelerin cevapları aynı numaralı soruya bağlı kalır.
                if (!SameGrouping(groups, dto.QuestionGroups) && SameNumbers(groups, dto.QuestionGroups))
                {
                    RebuildGroups(existing, groups, dto.QuestionGroups);
                    existing.QuestionsRevisedAt = DateTime.UtcNow;
                    await _db.SaveChangesAsync();
                    _logger.LogInformation("{Title} / bölüm {Order}: soru grupları yeniden kuruldu", dto.Test.Title, dto.Passage.Order);
                    return new(true);
                }

                // Cevap anahtarı değiştiyse ya da hem metin hem sorular değiştiyse bölüm yeniden yazılmış sayılır:
                // eski denemelerin cevapları artık bu sorulara ait değildir (bkz. ExamPassage.QuestionsRevisedAt)
                // Yalnızca birkaç cevap düzeltildiyse eski denemeler görünmeye devam eder ve yeniden puanlanır.
                var correction = fromPanel || (sameText && IsCorrection(groups, dto.QuestionGroups));
                if (!correction && IsRevision(groups, dto.QuestionGroups, !sameText))
                    existing.QuestionsRevisedAt = DateTime.UtcNow;
                var corrected = correction ? CorrectedNumbers(groups, dto.QuestionGroups) : new();

                foreach (var g in dto.QuestionGroups)
                {
                    var stored = groups.FirstOrDefault(x => x.Order == g.Order);
                    if (stored == null) continue;
                    if (UpdateGroup(stored, g)) changed = true;
                    else if (!stored.Questions.Select(q => q.Number).OrderBy(n => n)
                                 .SequenceEqual(g.Questions.Select(q => q.Number).OrderBy(n => n)))
                        _logger.LogWarning("{Title} / grup {Order}: soru numaraları değişmiş, grup güncellenmedi", dto.Test.Title, g.Order);
                }

                var raised = 0;
                if (corrected.Count > 0)
                {
                    raised = await RemarkAsync(existing, groups, corrected);
                    _logger.LogInformation("{Title} / bölüm {Order}: {Numbers}. soruların cevabı düzeltildi, {Count} denemenin puanı yükseldi",
                        dto.Test.Title, dto.Passage.Order, string.Join(", ", corrected.Order()), raised);
                }

                // Düzeltme ve yeni puanlar birlikte kaydedilir
                if (changed) await _db.SaveChangesAsync();
                return new(changed, raised);
            }

            var passage = new ExamPassage
            {
                Order = dto.Passage.Order,
                Title = dto.Passage.Title,
                EstimatedMinutes = dto.Passage.EstimatedMinutes,
                IsApproved = dto.Passage.IsApproved,
                AudioPath = dto.Passage.AudioPath,
                ContentJson = BuildContentJson(dto)
            };

            foreach (var g in dto.QuestionGroups.OrderBy(g => g.Order))
            {
                var group = new QuestionGroup { Order = g.Order };
                ApplyGroup(group, g);

                foreach (var q in g.Questions)
                {
                    var question = new Question { Number = q.Number };
                    ApplyQuestion(question, q);
                    group.Questions.Add(question);
                }

                passage.QuestionGroups.Add(group);
            }

            test.Passages.Add(passage);
            await _db.SaveChangesAsync();
            return new(true);
        }

        // Bundan fazla sorunun cevabı değiştiyse düzeltme değil, yeniden yazma sayılır
        private const int MaxCorrectedAnswers = 3;

        // Yalnızca cevap düzeltmesi mi: sorular, şıklar ve düzen aynı, en fazla birkaç sorunun cevabı farklı.
        // (Kabul edilen yazımların eklenmesi sınırsız: "colour" yanına "color" gibi.)
        private static bool IsCorrection(List<QuestionGroup> stored, List<GroupDto> groups)
        {
            var answersChanged = 0;
            foreach (var g in groups)
            {
                var sg = stored.FirstOrDefault(s => s.Order == g.Order);
                if (sg == null) return false;
                var fresh = new QuestionGroup();
                ApplyGroup(fresh, g);
                if (sg.Type != fresh.Type || sg.OptionsJson != fresh.OptionsJson || sg.OptionListJson != fresh.OptionListJson
                    || !SameJson(sg.LayoutJson, fresh.LayoutJson))
                    return false;

                foreach (var q in g.Questions)
                {
                    var sq = sg.Questions.FirstOrDefault(x => x.Number == q.Number);
                    if (sq == null) return false;
                    var fq = new Question();
                    ApplyQuestion(fq, q);
                    if (sq.Text != fq.Text || sq.OptionsJson != fq.OptionsJson) return false;
                    if (sq.Answer != fq.Answer) answersChanged++;
                }
            }
            return answersChanged <= MaxCorrectedAnswers;
        }

        // Boşluk ve girinti farkı değişiklik sayılmaz
        private static bool SameJson(string? a, string? b) =>
            a == b || (a != null && b != null && JsonNode.DeepEquals(JsonNode.Parse(a), JsonNode.Parse(b)));

        // Cevabı ya da kabul edilen yazımları değişen soruların numaraları
        private static HashSet<int> CorrectedNumbers(List<QuestionGroup> stored, List<GroupDto> groups)
        {
            var byNumber = stored.SelectMany(s => s.Questions).ToDictionary(q => q.Number);
            return groups.SelectMany(g => g.Questions).Where(q =>
            {
                var fresh = new Question();
                ApplyQuestion(fresh, q);
                return byNumber[q.Number].Answer != fresh.Answer || byNumber[q.Number].AcceptedAnswersJson != fresh.AcceptedAnswersJson;
            }).Select(q => q.Number).ToHashSet();
        }

        // Düzeltilen soruların eski cevaplarını yeni anahtarla işaretler; puanı yükselen deneme sayısını döner.
        // Kimsenin puanı düşmez: eski anahtara göre doğru sayılan cevap doğru kalır.
        // Bölüm daha önce yeniden yazıldıysa ondan önceki denemelere dokunulmaz (cevapları başka sorulara ait).
        private async Task<int> RemarkAsync(ExamPassage passage, List<QuestionGroup> groups, HashSet<int> corrected)
        {
            var raised = new HashSet<int>();
            var since = passage.QuestionsRevisedAt;

            foreach (var group in groups.Where(g => g.Questions.Any(q => corrected.Contains(q.Number))))
            {
                // Choose TWO letters birlikte puanlanır, diğer türlerde yalnızca düzeltilen soru
                var sets = group.Type == QuestionType.ChooseMultiple
                    ? new List<List<Question>> { group.Questions.OrderBy(q => q.Number).ToList() }
                    : group.Questions.Where(q => corrected.Contains(q.Number)).Select(q => new List<Question> { q }).ToList();

                foreach (var questions in sets)
                {
                    var ids = questions.Select(q => q.Id).ToList();
                    var answers = await _db.AttemptAnswers.Include(a => a.TestAttempt)
                        .Where(a => ids.Contains(a.QuestionId) && a.TestAttempt.SubmittedAt != null
                                    && (since == null || a.TestAttempt.SubmittedAt > since))
                        .ToListAsync();

                    foreach (var byAttempt in answers.GroupBy(a => a.TestAttemptId))
                    {
                        var rows = questions.Select(q => byAttempt.FirstOrDefault(a => a.QuestionId == q.Id)).ToList();
                        var marks = BandScoring.MarkGroup(group.Type, questions, rows.Select(r => r?.UserAnswer).ToList());
                        var gain = marks.Count(m => m) - rows.Count(r => r?.IsCorrect == true);
                        if (gain <= 0) continue;

                        for (var i = 0; i < rows.Count; i++)
                            if (rows[i] != null) rows[i]!.IsCorrect = marks[i];
                        var attempt = byAttempt.First().TestAttempt;
                        attempt.Score = (attempt.Score ?? 0) + gain;
                        raised.Add(attempt.Id);
                    }
                }
            }
            return raised.Count;
        }

        // Metnin kendisi: Reading'de cevap işaretleri, Listening'de satırların soru numaraları sayılmaz.
        // Cevap düzeltilirken bu işaretler de değişir, metin ise aynı kalır.
        private static string PlainText(string contentJson)
        {
            using var doc = JsonDocument.Parse(contentJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return contentJson;
            return string.Join("\n", doc.RootElement.EnumerateArray().Select(item =>
                item.ValueKind != JsonValueKind.Object ? item.GetRawText()
                : string.Join("|", item.EnumerateObject().Where(p => p.Name is not ("answers" or "q")).Select(p => p.Name + "=" + p.Value.ToString()))));
        }

        private static bool IsRevision(List<QuestionGroup> stored, List<GroupDto> groups, bool passageTextChanged)
        {
            var byNumber = stored.SelectMany(s => s.Questions).ToDictionary(q => q.Number);
            var keyChanged = false;
            var textChanged = false;
            foreach (var q in groups.SelectMany(g => g.Questions))
            {
                if (!byNumber.TryGetValue(q.Number, out var sq)) continue;
                var fresh = new Question();
                ApplyQuestion(fresh, q);
                if (sq.Answer != fresh.Answer || sq.OptionsJson != fresh.OptionsJson) keyChanged = true;
                if (sq.Text != fresh.Text) textChanged = true;
            }
            return keyChanged || (passageTextChanged && textChanged);
        }

        // Her grubun (sırasına göre) soru numaraları dosyadakiyle aynı mı
        private static bool SameGrouping(List<QuestionGroup> stored, List<GroupDto> groups) =>
            stored.Count == groups.Count && groups.All(g =>
                stored.FirstOrDefault(s => s.Order == g.Order) is { } s
                && s.Questions.Select(q => q.Number).OrderBy(n => n).SequenceEqual(g.Questions.Select(q => q.Number).OrderBy(n => n)));

        // Bölümün tüm soru numaraları aynı mı (gruplara dağılımı farklı olabilir)
        private static bool SameNumbers(List<QuestionGroup> stored, List<GroupDto> groups) =>
            stored.SelectMany(s => s.Questions.Select(q => q.Number)).OrderBy(n => n)
                .SequenceEqual(groups.SelectMany(g => g.Questions.Select(q => q.Number)).OrderBy(n => n));

        private void RebuildGroups(ExamPassage passage, List<QuestionGroup> stored, List<GroupDto> groups)
        {
            var byNumber = stored.SelectMany(s => s.Questions).ToDictionary(q => q.Number);
            foreach (var g in groups.OrderBy(g => g.Order))
            {
                var group = new QuestionGroup { Order = g.Order, ExamPassage = passage };
                ApplyGroup(group, g);
                foreach (var q in g.Questions)
                {
                    var question = byNumber[q.Number];
                    ApplyQuestion(question, q);
                    question.QuestionGroup = group;
                    group.Questions.Add(question);
                }
                _db.QuestionGroups.Add(group);
            }
            // Sorular yeni gruplara geçtikten sonra eski gruplar silinir (silme sorulara yayılmasın)
            _db.ChangeTracker.DetectChanges();
            foreach (var s in stored)
                _db.QuestionGroups.Remove(s);
        }

        private static void ApplyGroup(QuestionGroup group, GroupDto g)
        {
            TryParseType(g.Type, out var type);
            // Kutuda listelenen seçenekler varsa, cevap anahtarı kontrolü için harfleri de Options olarak sakla
            var optionKeys = g.OptionList?.Select(o => o.Key).ToList() ?? g.Options;

            group.Type = type;
            group.StartNumber = g.StartNumber;
            group.EndNumber = g.EndNumber;
            group.Instructions = g.Instructions;
            group.WordLimit = g.WordLimit;
            group.OptionsJson = optionKeys == null ? null : JsonSerializer.Serialize(optionKeys);
            group.OptionListJson = g.OptionList == null ? null : JsonSerializer.Serialize(g.OptionList, CamelCase);
            group.LayoutJson = g.Layout is { ValueKind: JsonValueKind.Object } layout ? layout.GetRawText() : null;
        }

        private static void ApplyQuestion(Question question, QuestionDto q)
        {
            question.Text = q.Text;
            question.Answer = q.Answer;
            question.OptionsJson = q.Options == null ? null : JsonSerializer.Serialize(q.Options, CamelCase);
            question.AcceptedAnswersJson = JsonSerializer.Serialize(q.AcceptedAnswers ?? new List<string> { q.Answer });
        }

        // Var olan grubu dosyaya göre günceller; değişiklik olduysa true.
        // Soru numaraları aynı değilse dokunmaz (false).
        private static bool UpdateGroup(QuestionGroup stored, GroupDto g)
        {
            var byNumber = stored.Questions.ToDictionary(q => q.Number);
            if (byNumber.Count != g.Questions.Count || g.Questions.Any(q => !byNumber.ContainsKey(q.Number)))
                return false;

            var fresh = new QuestionGroup();
            ApplyGroup(fresh, g);
            var changed = stored.Type != fresh.Type || stored.StartNumber != fresh.StartNumber || stored.EndNumber != fresh.EndNumber
                          || stored.Instructions != fresh.Instructions || stored.WordLimit != fresh.WordLimit
                          || stored.OptionsJson != fresh.OptionsJson || stored.OptionListJson != fresh.OptionListJson
                          || stored.LayoutJson != fresh.LayoutJson;
            if (changed) ApplyGroup(stored, g);

            foreach (var q in g.Questions)
            {
                var sq = byNumber[q.Number];
                var fq = new Question();
                ApplyQuestion(fq, q);
                if (sq.Text != fq.Text || sq.Answer != fq.Answer || sq.OptionsJson != fq.OptionsJson || sq.AcceptedAnswersJson != fq.AcceptedAnswersJson)
                {
                    ApplyQuestion(sq, q);
                    changed = true;
                }
            }
            return changed;
        }

        // Hatalı JSON'u veritabanına girmeden yakalar
        private static void Validate(ImportFileDto dto)
        {
            foreach (var g in dto.QuestionGroups)
            {
                if (!TryParseType(g.Type, out var groupType))
                    throw new InvalidDataException($"Grup {g.Order}: bilinmeyen soru tipi '{g.Type}'.");

                // "Choose TWO letters": seçenekler kutuda, her soru numarası farklı bir doğru harf
                if (groupType == QuestionType.ChooseMultiple)
                {
                    if (g.OptionList is not { Count: > 2 })
                        throw new InvalidDataException($"Grup {g.Order}: birden fazla seçimli soruda 'optionList' gerekli.");
                    if (g.Questions.Select(q => q.Answer.ToUpperInvariant()).Distinct().Count() != g.Questions.Count)
                        throw new InvalidDataException($"Grup {g.Order}: birden fazla seçimli soruda doğru harfler farklı olmalı.");
                }

                ValidateLayout(g);

                var expected = g.EndNumber - g.StartNumber + 1;
                if (g.Questions.Count != expected)
                    throw new InvalidDataException(
                        $"Grup {g.Order}: {expected} soru bekleniyordu, {g.Questions.Count} bulundu.");

                foreach (var q in g.Questions)
                {
                    if (q.Number < g.StartNumber || q.Number > g.EndNumber)
                        throw new InvalidDataException($"Soru {q.Number}, grup aralığının ({g.StartNumber}-{g.EndNumber}) dışında.");

                    // Cevap, geçerli seçeneklerden biri olmalı: önce soruya özel şıklar, sonra grubun seçenekleri
                    var keys = q.Options?.Select(o => o.Key).ToList()
                               ?? g.OptionList?.Select(o => o.Key).ToList()
                               ?? g.Options;

                    if (keys is { Count: > 0 } && !keys.Contains(q.Answer, StringComparer.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Soru {q.Number}: cevap '{q.Answer}' seçenekler arasında yok.");
                }
            }

            if (dto.Passage.Paragraphs is not { ValueKind: JsonValueKind.Array } && dto.Script == null
                && dto.Task is not { ValueKind: JsonValueKind.Object })
                throw new InvalidDataException("Dosyada 'paragraphs', 'script' ya da 'task' yok.");

            foreach (var item in dto.Script ?? new())
            {
                if (item.S != null && (dto.Speakers == null || !dto.Speakers.ContainsKey(item.S)))
                    throw new InvalidDataException($"Script'te tanımsız konuşmacı: '{item.S}'.");
            }

            var numbers = dto.QuestionGroups.SelectMany(g => g.Questions.Select(q => q.Number)).ToList();
            if (numbers.Distinct().Count() != numbers.Count)
                throw new InvalidDataException("Aynı soru numarası birden fazla kez kullanılmış.");
        }

        // Not kağıdı / tablo / akış şeması düzeninde grubun her sorusu tam bir kez yer almalı
        private static void ValidateLayout(GroupDto g)
        {
            if (g.Layout is not { ValueKind: JsonValueKind.Object } layout) return;

            var refs = new List<int>();
            if (layout.TryGetProperty("lines", out var lines))
            {
                foreach (var line in lines.EnumerateArray())
                    if (line.TryGetProperty("q", out var q)) refs.Add(q.GetInt32());
            }
            if (layout.TryGetProperty("table", out var table))
            {
                foreach (var row in table.GetProperty("rows").EnumerateArray())
                    foreach (var cell in row.EnumerateArray())
                        foreach (System.Text.RegularExpressions.Match m in LayoutToken.Matches(cell.GetString() ?? ""))
                            refs.Add(int.Parse(m.Groups[1].Value));
            }
            if (layout.TryGetProperty("flow", out var flow))
            {
                foreach (var step in flow.EnumerateArray())
                    foreach (System.Text.RegularExpressions.Match m in LayoutToken.Matches(step.GetString() ?? ""))
                        refs.Add(int.Parse(m.Groups[1].Value));
            }
            if (refs.Count == 0) return; // sadece başlık

            var numbers = g.Questions.Select(q => q.Number).OrderBy(n => n).ToList();
            if (!refs.OrderBy(n => n).SequenceEqual(numbers))
                throw new InvalidDataException($"Grup {g.Order}: düzendeki soru numaraları ({string.Join(",", refs)}) grubun sorularıyla eşleşmiyor.");
        }

        // Tablo hücresinde sorunun yeri: "checking {9}"
        public static readonly System.Text.RegularExpressions.Regex LayoutToken = new(@"\{(\d+)\}");

        // Reading: paragraflar olduğu gibi saklanır.
        // Listening: script'teki konuşma satırları transcript olarak saklanır (anlatıcı ve sessizlikler hariç).
        private static string BuildContentJson(ImportFileDto dto)
        {
            if (dto.Passage.Paragraphs is { ValueKind: JsonValueKind.Array } paragraphs)
                return paragraphs.GetRawText();

            // Writing: görev tanımı olduğu gibi saklanır
            if (dto.Task is { ValueKind: JsonValueKind.Object } task)
                return task.GetRawText();

            var lines = dto.Script!
                .Where(i => i.S != null && i.Text != null)
                .Select(i => new TranscriptLineDto(dto.Speakers![i.S!].Name, i.Text!, i.Q))
                .ToList();

            return JsonSerializer.Serialize(lines, CamelCase);
        }

        private static readonly JsonSerializerOptions CamelCase = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        // "TRUE_FALSE_NOT_GIVEN" -> QuestionType.TrueFalseNotGiven
        private static bool TryParseType(string value, out QuestionType type)
            => Enum.TryParse(value.Replace("_", ""), true, out type);
    }
}