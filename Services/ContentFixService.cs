using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // Yönetim > Testler: yazım ve cevap düzeltme, testi gizleme.
    // Düzeltme ContentFix olarak saklanır ve bölüm dosyadan yeniden okunur: sayfa ile açılıştaki yükleme aynı yoldan geçer.
    public class ContentFixService
    {
        public const int MaxField = 4000;
        private const int MaxAnswer = 60;      // sınavdaki cevap kutusunun sınırı
        private const int MaxOthers = 20;

        // İki düzeltme aynı anda aynı bölümü yeniden okumasın
        private static readonly SemaphoreSlim EditLock = new(1, 1);

        private readonly AppDbContext _db;
        private readonly ExamImportService _import;
        private readonly ILogger<ContentFixService> _logger;

        public ContentFixService(AppDbContext db, ExamImportService import, ILogger<ContentFixService> logger)
        {
            _db = db;
            _import = import;
            _logger = logger;
        }

        // Kaydetmenin sonucu: Error doluysa hiçbir şey değişmedi
        public record Outcome(string? Error, bool Changed = false, int Raised = 0);

        // ---------------- Listeler ----------------

        public async Task<AdminTestsVm> TestsAsync(ExamSkill skill)
        {
            var tests = await _db.ExamTests.AsNoTracking()
                .Where(t => t.Skill == skill)
                .Select(t => new
                {
                    t.Id, t.Title, t.HiddenAt,
                    Parts = t.Passages.OrderBy(p => p.Order).Select(p => p.Order).ToList(),
                    Fixes = _db.ContentFixes.Count(f => f.ExamPassage.ExamTestId == t.Id)
                })
                .ToListAsync();

            var fixes = await _db.ContentFixes.AsNoTracking()
                .Include(f => f.ExamPassage).ThenInclude(p => p.ExamTest)
                .Where(f => f.ExamPassage.ExamTest.Skill == skill)
                .OrderByDescending(f => f.UpdatedAt)
                .ToListAsync();

            // Hangi düzeltme kullanılıyor: bölümün dosyasına bakılır
            var unused = new HashSet<int>();
            foreach (var part in fixes.GroupBy(f => f.ExamPassageId))
            {
                var root = await ReadAsync(part.First().ExamPassage);
                if (root != null) unused.UnionWith(ContentPatcher.Apply(root, part).Select(f => f.Id));
            }

            return new AdminTestsVm
            {
                Skill = skill,
                Tests = tests.Select(t => new AdminTestRow(t.Id, t.Title, t.HiddenAt, t.Fixes, t.Parts)).ByTestNumber(t => t.Title),
                Fixes = fixes.Select(f =>
                {
                    var (old, fresh) = Snippets(Show(f.Path, f.OldJson), Show(f.Path, f.NewJson));
                    return new AdminFixRow(f.Id, f.ExamPassage.ExamTestId, f.ExamPassage.ExamTest.Title, f.ExamPassage.Order,
                        Where(f.Path), old, fresh, f.UpdatedAt, !unused.Contains(f.Id));
                }).ToList()
            };
        }

        // "Reading Test 3 · Soru 12" (hata bildirimi başlığı) -> test, bölüm ve soru
        public async Task<(int TestId, int Part, int? Question)?> FindAsync(string? subject)
        {
            var pieces = (subject ?? "").Split('·', 2, StringSplitOptions.TrimEntries);
            var testId = await _db.ExamTests.Where(t => t.Title == pieces[0]).Select(t => (int?)t.Id).FirstOrDefaultAsync();
            if (testId == null) return null;

            var number = pieces.Length > 1 && Regex.Match(pieces[1], @"\d+") is { Success: true } m && int.TryParse(m.Value, out var n) ? n : (int?)null;
            var part = await _db.Questions
                .Where(q => q.Number == number && q.QuestionGroup.ExamPassage.ExamTestId == testId)
                .Select(q => (int?)q.QuestionGroup.ExamPassage.Order).FirstOrDefaultAsync();
            return (testId.Value, part ?? 1, part == null ? null : number);
        }

        public async Task<AdminPartVm?> PartAsync(int testId, int part)
        {
            var passage = await _db.ExamPassages.AsNoTracking().Include(p => p.ExamTest)
                .FirstOrDefaultAsync(p => p.ExamTestId == testId && p.Order == part);
            if (passage == null) return null;

            var parts = await _db.ExamPassages.Where(p => p.ExamTestId == testId).OrderBy(p => p.Order).Select(p => p.Order).ToListAsync();
            var fixes = await _db.ContentFixes.AsNoTracking().Where(f => f.ExamPassageId == passage.Id).ToListAsync();
            var test = passage.ExamTest;
            var vm = new AdminPartVm
            {
                Test = new AdminTestRow(test.Id, test.Title, test.HiddenAt, fixes.Count, parts),
                Skill = test.Skill,
                PassageId = passage.Id,
                Part = part,
                PassageTitle = passage.Title
            };

            var root = await ReadAsync(passage);
            if (root == null)
            {
                vm.Problem = "Bu bölümün dosyası okunamadı, bu yüzden buradan düzeltilemiyor.";
                return vm;
            }
            var unused = ContentPatcher.Apply(root, fixes);
            vm.Sections = Sections(root, test.Skill, fixes.Except(unused).Select(f => f.Path).ToHashSet());
            return vm;
        }

        // ---------------- Kaydetme ----------------

        public async Task<Outcome> SaveAsync(AdminFixInput input)
        {
            await EditLock.WaitAsync();
            try
            {
                var (passage, file, original) = await LoadAsync(input.PassageId);
                if (passage == null || file == null || original == null) return new("Bu bölümün dosyası bulunamadı. Hiçbir şey değişmedi.");

                var fixes = await _db.ContentFixes.Where(f => f.ExamPassageId == passage.Id).ToListAsync();
                var current = original.DeepClone();
                ContentPatcher.Apply(current, fixes);

                Dictionary<string, JsonNode> changes;
                try
                {
                    changes = Changes(current, original, input);
                }
                catch (InvalidDataException ex)
                {
                    return new(ex.Message + " Hiçbir şey değişmedi.");
                }
                if (changes.Count == 0) return new(null);

                // Dosya site açıldıktan sonra değiştiyse önce o kendi kurallarıyla yüklenir; panel yalnızca düzeltmeyi ekler
                await _import.ImportFileAsync(file, (_, _) => fixes);

                var fields = ContentPatcher.Fields(original);
                var next = fixes.ToList();
                foreach (var (path, value) in changes)
                {
                    var field = fields[path];
                    var fix = next.FirstOrDefault(f => f.Path == path);
                    if (JsonNode.DeepEquals(field.Get(), value))
                    {
                        // Dosyadaki haline dönüldü: düzeltmeye gerek kalmadı
                        if (fix != null)
                        {
                            _db.ContentFixes.Remove(fix);
                            next.Remove(fix);
                        }
                        continue;
                    }
                    if (fix == null)
                    {
                        fix = new ContentFix { ExamPassageId = passage.Id, Path = path };
                        _db.ContentFixes.Add(fix);
                        next.Add(fix);
                    }
                    fix.OldJson = field.Get()!.ToJsonString(ContentPatcher.Json);
                    fix.NewJson = value.ToJsonString(ContentPatcher.Json);
                    fix.Context = field.Context;
                    fix.UpdatedAt = DateTime.UtcNow;
                }

                return await ApplyAsync(passage, file, next, string.Join(", ", changes.Keys));
            }
            finally
            {
                EditLock.Release();
            }
        }

        // Düzeltmeyi siler, bölüm dosyadaki haline döner. Yeniden puanlamada yükselen puanlar düşmez.
        public async Task<(int TestId, Outcome Result)?> UndoAsync(int fixId)
        {
            await EditLock.WaitAsync();
            try
            {
                var fix = await _db.ContentFixes.FindAsync(fixId);
                if (fix == null) return null;
                var (passage, file, _) = await LoadAsync(fix.ExamPassageId);
                if (passage == null || file == null) return (0, new("Bu bölümün dosyası bulunamadı. Hiçbir şey değişmedi."));

                var fixes = await _db.ContentFixes.Where(f => f.ExamPassageId == passage.Id).ToListAsync();
                await _import.ImportFileAsync(file, (_, _) => fixes);
                _db.ContentFixes.Remove(fix);
                fixes.Remove(fix);
                return (passage.ExamTestId, await ApplyAsync(passage, file, fixes, "geri alındı: " + fix.Path));
            }
            finally
            {
                EditLock.Release();
            }
        }

        // Düzeltme kaydı, bölümün yeni hali ve yeni puanlar tek seferde kaydedilir
        private async Task<Outcome> ApplyAsync(ExamPassage passage, string file, List<ContentFix> fixes, string what)
        {
            var result = await _import.ImportFileAsync(file, (_, _) => fixes, fromPanel: true);
            await _db.SaveChangesAsync();
            _logger.LogInformation("Panelden düzeltme: {Title} / bölüm {Order}: {What}", passage.ExamTest.Title, passage.Order, what);
            return new(null, true, result.Raised);
        }

        public async Task<bool> SetHiddenAsync(int testId, bool hidden) =>
            await _db.ExamTests.Where(t => t.Id == testId)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.HiddenAt, hidden ? DateTime.UtcNow : (DateTime?)null)) > 0;

        // ---------------- Dosya ----------------

        private async Task<(ExamPassage? Passage, string? File, JsonNode? Root)> LoadAsync(int passageId)
        {
            var passage = await _db.ExamPassages.Include(p => p.ExamTest).FirstOrDefaultAsync(p => p.Id == passageId);
            if (passage == null) return (null, null, null);
            return (passage, ExamImportService.FileOf(passage.ExamTest.Title, passage.Order), await ReadAsync(passage));
        }

        private static async Task<JsonNode?> ReadAsync(ExamPassage passage)
        {
            var file = ExamImportService.FileOf(passage.ExamTest.Title, passage.Order);
            return file == null || !File.Exists(file) ? null : JsonNode.Parse(await File.ReadAllTextAsync(file));
        }

        // ---------------- Formdan değişiklikler ----------------

        // Formdaki alanlardan gerçekten değişenler. Geçersiz bir değer varsa InvalidDataException (mesajı kullanıcıya gösterilir).
        private static Dictionary<string, JsonNode> Changes(JsonNode current, JsonNode original, AdminFixInput input)
        {
            var fields = ContentPatcher.Fields(current);
            var item = Sections(current, null, new()).SelectMany(s => s.Items).FirstOrDefault(i => i.Key == input.Key)
                       ?? throw new InvalidDataException("Düzeltilecek yer bulunamadı.");
            var changes = new Dictionary<string, JsonNode>();

            foreach (var field in item.Fields)
            {
                if (!input.Fields.TryGetValue(field.Path, out var typed)) continue;
                var text = Clean(typed, field.Value);
                if (text == field.Value) continue;
                CheckText(field, text);
                changes[field.Path] = JsonValue.Create(text);

                // Choose TWO: iki sorunun da metni aynıdır, birlikte değişir
                if (item.Key[0] == 'g' && field.Path[0] == 'q')
                    foreach (var number in QuestionNumbers(current, item.Key).Skip(1))
                        changes[$"q{number}.text"] = JsonValue.Create(text);
            }

            if (item.Answer is { } answer && input.Answer.Count > 0)
            {
                var path = item.Key + ".key";
                var value = answer.Count > 1 ? Letters(answer, input.Answer) : Key(answer, input, ContentPatcher.Fields(original)[path].Get());
                if (value != null && !JsonNode.DeepEquals(value, fields[path].Get())) changes[path] = value;
            }
            return changes;
        }

        // Tarayıcı satır sonlarını \r\n gönderir; özgün metin tek satırsa araya satır sonu girmesin
        private static string Clean(string? typed, string before)
        {
            var text = (typed ?? "").Replace("\r\n", "\n").Trim();
            return before.Contains('\n') ? text : Regex.Replace(text, @"\s*\n\s*", " ");
        }

        private static void CheckText(AdminFieldVm field, string text)
        {
            if (text.Length == 0) throw new InvalidDataException($"{field.Label} boş bırakılamaz.");
            var max = field.Path == "title" ? 300 : MaxField;
            if (text.Length > max) throw new InvalidDataException($"{field.Label} en fazla {max} karakter olabilir.");

            // Cevap kutusunun yeri: "________" ya da "{12}"
            static string Blanks(string s) => string.Join(",", Regex.Matches(s, @"_{3,}|\{\d+\}").Select(m => m.Value[0] == '_' ? "_" : m.Value).Order());
            if (Blanks(text) != Blanks(field.Value))
                throw new InvalidDataException($"{field.Label}: cevap kutusunun yerini gösteren ________ ya da {{12}} gibi işaretler silinmemeli ve eklenmemeli.");
        }

        private static JsonArray Letters(AdminAnswerVm answer, List<string> typed)
        {
            var letters = typed.Distinct().Where(answer.Choices.Contains).ToList();
            if (letters.Count != answer.Count) throw new InvalidDataException($"Tam {answer.Count} doğru şık seçilmeli.");
            // Aynı harfler seçiliyse sırası da aynı kalsın
            if (letters.ToHashSet().SetEquals(answer.Current)) letters = answer.Current;
            return new JsonArray(letters.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray());
        }

        // Cevap ve kabul edilen yazımlar; değişmediyse null
        private static JsonNode? Key(AdminAnswerVm answer, AdminFixInput input, JsonNode? original)
        {
            var typed = Regex.Replace(input.Answer[0] ?? "", @"\s+", " ").Trim();
            if (answer.Choices.Count > 0)
            {
                if (!answer.Choices.Contains(typed)) throw new InvalidDataException("Cevap, şıklardan biri olmalı.");
                return typed == answer.Current[0] ? null : KeyNode(typed, new(), original);
            }

            if (typed.Length == 0) throw new InvalidDataException("Cevap boş bırakılamaz.");
            var others = (input.Others ?? "").Split('\n').Select(s => Regex.Replace(s, @"\s+", " ").Trim())
                .Where(s => s.Length > 0 && !Same(s, typed)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (others.Append(typed).Any(s => s.Length > MaxAnswer)) throw new InvalidDataException($"Bir cevap en fazla {MaxAnswer} karakter olabilir.");
            if (others.Count > MaxOthers) throw new InvalidDataException($"En fazla {MaxOthers} yazım eklenebilir.");
            return typed == answer.Current[0] && others.SequenceEqual(answer.Others) ? null : KeyNode(typed, others, original);
        }

        private static JsonNode KeyNode(string answer, List<string> others, JsonNode? original)
        {
            // Dosyadaki anahtarla aynıysa dosyadaki biçimiyle dönülür (düzeltme kaydı silinebilsin)
            var file = ContentPatcher.KeyOf(original);
            if (file.Answer == answer && OthersOf(file).SequenceEqual(others)) return original!.DeepClone();
            var accepted = others.Count == 0 ? null : others.Prepend(answer).ToList();
            return JsonSerializer.SerializeToNode(new AnswerKey(answer, accepted), ContentPatcher.Json)!;
        }

        private static List<string> OthersOf(AnswerKey key) => (key.Accepted ?? new()).Where(a => !Same(a, key.Answer)).ToList();

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static List<int> QuestionNumbers(JsonNode root, string groupKey) =>
            root["questionGroups"]!.AsArray().First(g => "g" + g!["order"] == groupKey)!["questions"]!.AsArray()
                .Select(q => q!["number"]!.GetValue<int>()).ToList();

        // ---------------- Sayfadaki sıra ----------------

        private static List<AdminSectionVm> Sections(JsonNode root, ExamSkill? skill, HashSet<string> fixedPaths)
        {
            var fields = ContentPatcher.Fields(root);
            var sections = new List<AdminSectionVm>();

            AdminItemVm Item(string key, string heading, IEnumerable<string> paths, AdminAnswerVm? answer = null)
            {
                var list = paths.Where(fields.ContainsKey).Select(p => new AdminFieldVm(p, Label(p), fields[p].Text)).ToList();
                return new AdminItemVm
                {
                    Key = key,
                    Heading = heading,
                    Summary = list.Count > 0 ? list[0].Value : "",
                    Fields = list,
                    Answer = answer,
                    IsFixed = list.Any(f => fixedPaths.Contains(f.Path)) || fixedPaths.Contains(key + ".key")
                };
            }

            var texts = new List<AdminItemVm> { Item("title", "Bölüm başlığı", new[] { "title" }) };
            if (root["passage"]!["paragraphs"] is JsonArray paragraphs)
                texts.AddRange(paragraphs.Select((p, i) =>
                    Item($"p{i}", p!["label"]?.GetValue<string>() is { Length: > 0 } l ? $"Paragraf {l}" : $"{i + 1}. paragraf", new[] { $"p{i}" })));
            texts.AddRange(fields.Keys.Where(k => k.StartsWith("t.")).Select(k => Item(k, Label(k), new[] { k })));
            sections.Add(new(root["passage"]!["paragraphs"] is JsonArray ? "Metin" : root["task"] is JsonObject ? "Görev" : "Başlık",
                skill == ExamSkill.Speaking ? "Sınav görevlisinin sesi eski cümleye göre hazırlandı. Değiştirdiğin cümleyi görevli hazır kayıt yerine canlı sesle okur." : null,
                false, texts));

            foreach (var node in root["questionGroups"] as JsonArray ?? new())
            {
                var g = node!.AsObject();
                var gk = "g" + g["order"];
                var questions = g["questions"]!.AsArray();
                var numbers = questions.Select(q => q!["number"]!.GetValue<int>()).ToList();
                var several = ContentPatcher.IsChooseMultiple(g);
                var boxLetters = (g["optionList"] as JsonArray)?.Select(o => o!["key"]!.GetValue<string>()).ToList();
                var groupChoices = boxLetters ?? (g["options"] as JsonArray)?.Select(o => o!.GetValue<string>()).ToList() ?? new();

                var paths = fields.Keys.Where(k => k.StartsWith(gk + ".") && !k.EndsWith(".key"));
                if (several) paths = paths.Prepend($"q{numbers[0]}.text");
                var items = new List<AdminItemVm>
                {
                    Item(gk, several ? $"Soru {numbers[0]} ve {numbers[^1]}" : "Yönerge ve ortak metinler", paths, several
                        ? new AdminAnswerVm(questions.Select(q => q!["answer"]!.GetValue<string>()).ToList(), new(), groupChoices, numbers.Count)
                        : null)
                };
                if (!several)
                    items.AddRange(questions.Select(q =>
                    {
                        var qk = "q" + q!["number"];
                        var choices = (q["options"] as JsonArray)?.Select(o => o!["key"]!.GetValue<string>()).ToList() ?? groupChoices;
                        var key = ContentPatcher.KeyOf(fields[qk + ".key"].Get());
                        return Item(qk, $"Soru {q["number"]}", fields.Keys.Where(k => k == qk + ".text" || k.StartsWith(qk + ".opt.")),
                            new AdminAnswerVm(new() { key.Answer }, OthersOf(key), choices));
                    }));
                sections.Add(new($"Soru {g["startNumber"]}–{g["endNumber"]}", null, false, items));
            }

            if (root["script"] is JsonArray script)
                sections.Add(new("Konuşma metni", "Sonuç sayfasındaki metin değişir, ses kaydı değişmez.", true,
                    fields.Keys.Where(k => Regex.IsMatch(k, @"^s\d+$")).Select(k =>
                    {
                        var speaker = script[int.Parse(k[1..])]!["s"]!.GetValue<string>();
                        return Item(k, root["speakers"]?[speaker]?["name"]?.GetValue<string>() ?? speaker, new[] { k });
                    }).ToList()));
            return sections;
        }

        // ---------------- Yazılar ----------------

        // Form alanının adı
        private static string Label(string path)
        {
            if (path == "title") return "Bölüm başlığı";
            if (path[0] is 'p' or 's') return "Metin";
            var parts = path.Split('.');
            if (parts[0] == "t") return TaskLabel(parts);
            return parts[1] switch
            {
                "text" => "Soru metni",
                "opt" or "box" => $"{parts[2]} seçeneği",
                "key" => "Cevap",
                "instructions" => "Yönerge",
                _ => parts[2] switch
                {
                    "title" => "Başlık",
                    "boxTitle" => "Kutunun başlığı",
                    "imageAlt" => "Haritanın yazılı açıklaması (ekran okuyucu için)",
                    "table" when parts[3] == "columns" => $"Tablo, {int.Parse(parts[4]) + 1}. sütunun başlığı",
                    "table" => $"Tablo, {int.Parse(parts[4]) + 1}. satır {int.Parse(parts[5]) + 1}. sütun",
                    "flow" => $"Akış şeması, {int.Parse(parts[3]) + 1}. kutu",
                    _ => $"Not kâğıdı, {int.Parse(parts[3]) + 1}. satır"
                }
            };
        }

        private static string TaskLabel(string[] parts)
        {
            var number = int.TryParse(parts[^1], out var n) ? $" {n + 1}" : "";
            var name = (number.Length > 0 ? parts[^2] : parts[^1]) switch
            {
                "prompt" => "Görev metni",
                "yLabel" => "Dikey eksen yazısı",
                "categories" => "Kategori",
                "caption" => "Görselin yazısı",
                "facts" => "Yapay zekâya verilen bilgi",
                "questions" => "Soru",
                "intro" => "Giriş ve ilk soru",
                "topic" => "Konu kartı",
                "points" => "Karttaki madde",
                "ending" => "Kartın son satırı",
                "roundingOff" => "Kapanış sorusu",
                "theme" => "Konu",
                "name" => parts[1] == "chart" ? $"Grafik serisi {int.Parse(parts[3]) + 1}" : "Konu adı",
                "title" => "Grafiğin başlığı",
                var other => other
            } + number;
            if (parts[1].StartsWith("part")) name = $"Part {parts[1][4..]}" + (parts[1] == "part1" ? $", {int.Parse(parts[3]) + 1}. konu" : "") + $": {name}";
            return name;
        }

        // Düzeltme listesinde yerin adı
        private static string Where(string path)
        {
            var label = Label(path);
            return path[0] switch
            {
                'q' => $"Soru {path[1..path.IndexOf('.')]}, {char.ToLower(label[0])}{label[1..]}",
                'g' when path.EndsWith(".key") => "Birden çok doğru şık",
                'g' => $"{path[1..path.IndexOf('.')]}. soru grubu, {char.ToLower(label[0])}{label[1..]}",
                'p' => $"{int.Parse(path[1..]) + 1}. paragraf",
                's' => "Konuşma metni",
                _ => label
            };
        }

        // Kayıttaki değerin okunur hali
        private static string Show(string path, string json)
        {
            var node = JsonNode.Parse(json);
            if (!path.EndsWith(".key")) return node!.GetValue<string>();
            if (node is JsonArray letters) return string.Join(", ", letters.Select(l => l!.GetValue<string>()));
            var key = ContentPatcher.KeyOf(node);
            var others = OthersOf(key);
            return others.Count == 0 ? key.Answer : $"{key.Answer} (kabul edilen: {string.Join(", ", others)})";
        }

        // Uzun metinde yalnızca değişen yer ve çevresi gösterilir
        public static (string Old, string New) Snippets(string a, string b)
        {
            const int Short = 90, Around = 30;
            if (a.Length <= Short && b.Length <= Short) return (a, b);

            var start = 0;
            while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
            var end = 0;
            while (end < a.Length - start && end < b.Length - start && a[^(end + 1)] == b[^(end + 1)]) end++;

            var from = Math.Max(0, start - Around);
            while (from > 0 && a[from - 1] != ' ') from--;
            string Cut(string s)
            {
                var to = Math.Min(s.Length, s.Length - end + Around);
                while (to < s.Length && s[to] != ' ') to++;
                return (from > 0 ? "… " : "") + s[from..to] + (to < s.Length ? " …" : "");
            }
            return (Cut(a), Cut(b));
        }
    }
}
