using System.Security.Claims;
using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.Services;
using IELTS_Project.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Controllers
{
    // Kelime defteri: sınavda seçilen kelimeler, anlamları ve aralıklı tekrar kartları
    [Authorize]
    public class VocabularyController : Controller
    {
        private const int MaxEntriesPerUser = 3000;
        private const int CardsPerSession = 20;

        private readonly AppDbContext _db;
        private readonly WordGameService _game;
        private readonly MembershipService _membership;
        private readonly GlossaryService _glossary;

        public VocabularyController(AppDbContext db, WordGameService game, MembershipService membership, GlossaryService glossary)
        {
            _membership = membership;
            _db = db;
            _game = game;
            _glossary = glossary;
        }

        // Speaking konularının Türkçe adları (konu adı speaking.txt'deki ile aynı olmalı)
        private static readonly Dictionary<string, string> TopicNames = new()
        {
            ["Work & Studies"] = "İş ve okul",
            ["Hometown"] = "Memleket",
            ["Home"] = "Ev",
            ["Family"] = "Aile",
            ["Hobbies"] = "Hobiler ve boş zaman",
            ["Shopping"] = "Alışveriş",
            ["Art"] = "Sanat",
            ["Cities"] = "Şehir hayatı",
            ["Media & News"] = "Medya ve haberler",
            ["Advertising"] = "Reklam",
            ["Childhood"] = "Çocukluk",
            ["Crime"] = "Suç ve hukuk",
            ["Work-life Balance"] = "İş-yaşam dengesi",
            ["Money & Personal Finance"] = "Para ve kişisel finans",
            ["Science & Innovation"] = "Bilim ve yenilik",
            ["Traditions & Culture"] = "Gelenekler ve kültür",
            ["Public Services"] = "Kamu hizmetleri",
            ["Time Management"] = "Zaman yönetimi",
            ["Personal Development"] = "Kişisel gelişim",
            ["Social Relationships"] = "Sosyal ilişkiler",
            ["Dreams & Ambitions"] = "Hayaller ve hedefler",
            ["Travel & Holidays"] = "Seyahat ve tatil",
            ["Sport"] = "Spor",
            ["Education"] = "Eğitim",
            ["Friends"] = "Arkadaşlık",
            ["Technology"] = "Teknoloji",
            ["Food"] = "Yemek",
            ["Fashion"] = "Moda",
            ["Animals"] = "Hayvanlar",
            ["Transport"] = "Ulaşım",
            ["Idioms"] = "Deyimler",
            ["Weather"] = "Hava durumu",
            ["Music"] = "Müzik",
            ["Books & Films"] = "Kitaplar ve filmler",
            ["Environment"] = "Çevre",
            ["Health"] = "Sağlık",
            ["Emotions"] = "Duygular"
        };

        private static string TopicTr(string name) => TopicNames.TryGetValue(name, out var tr) ? tr : name;

        private IQueryable<WordFavorite> MyFavorites => _db.WordFavorites.Where(f => f.UserId == UserId);

        // Listedeki kelimeleri kullanıcının oyun ilerlemesi ve favorileriyle birlikte satıra çevirir
        private async Task<List<WordRowVm>> RowsAsync(IQueryable<WordListItem> query, bool withSource = false)
        {
            var items = await query.OrderBy(w => w.Order).ToListAsync();
            var counts = await _game.CorrectCountsAsync(UserId);
            var favorites = (await MyFavorites.Select(f => f.TermKey).ToListAsync()).ToHashSet();
            return items.Select(w => new WordRowVm(w.Id, w.Term, w.Meaning, w.PartOfSpeech, w.Level, w.Synonyms, w.Example, w.ExampleTr,
                counts.TryGetValue(w.TermKey, out var c) ? c : 0, favorites.Contains(w.TermKey),
                withSource ? (w.Kind == WordListKind.Speaking ? "Speaking · " + TopicTr(w.Topic!) : WordGameService.SourceName(w.Kind, w.Topic)) : null))
                .ToList();
        }

        // GET /Vocabulary/Words?list=ielts&level=B2  -> IELTS sık kelimeler ve Oxford listesi
        public async Task<IActionResult> Words(string? list, string? level)
        {
            var kind = list == "oxford" ? WordListKind.Oxford : WordListKind.Ielts;
            level = level is "B1" or "B2" or "C1" or "C2" ? level : "all";

            var inList = _db.WordListItems.Where(w => w.Kind == kind);
            var vm = new WordListPageVm
            {
                List = kind == WordListKind.Oxford ? "oxford" : "ielts",
                Level = level,
                ListCounts = new()
                {
                    ["ielts"] = await _db.WordListItems.CountAsync(w => w.Kind == WordListKind.Ielts),
                    ["oxford"] = await _db.WordListItems.CountAsync(w => w.Kind == WordListKind.Oxford)
                },
                LevelCounts = await inList.Where(w => w.Level != null).GroupBy(w => w.Level!)
                    .ToDictionaryAsync(g => g.Key, g => g.Count()),
                Items = await RowsAsync(level == "all" ? inList : inList.Where(w => w.Level == level))
            };
            vm.Learned = vm.Items.Count(i => i.Correct >= WordGameService.RetireAfter);
            return View(vm);
        }

        // GET /Vocabulary/Topics  -> Speaking konuları
        public async Task<IActionResult> Topics()
        {
            var words = await _db.WordListItems.Where(w => w.Kind == WordListKind.Speaking)
                .OrderBy(w => w.Order).Select(w => new { w.Topic, w.Term, w.TermKey }).ToListAsync();
            var counts = await _game.CorrectCountsAsync(UserId);

            var cards = words.GroupBy(w => w.Topic!)
                .Select(g => new TopicCardVm(g.Key, TopicTr(g.Key), g.Count(),
                    g.Count(w => counts.TryGetValue(w.TermKey, out var c) && c >= WordGameService.RetireAfter)))
                .ToList();
            return View(cards);
        }

        // GET /Vocabulary/Topic?name=Sport
        public async Task<IActionResult> Topic(string? name)
        {
            var topics = await _db.WordListItems.Where(w => w.Kind == WordListKind.Speaking)
                .OrderBy(w => w.Order).Select(w => w.Topic!).ToListAsync();
            topics = topics.Distinct().ToList();
            var i = topics.IndexOf(name ?? string.Empty);
            if (i < 0) return RedirectToAction(nameof(Topics));

            return View(new TopicPageVm
            {
                Name = topics[i],
                TurkishName = TopicTr(topics[i]),
                Items = await RowsAsync(_db.WordListItems.Where(w => w.Kind == WordListKind.Speaking && w.Topic == topics[i])),
                Previous = i > 0 ? topics[i - 1] : null,
                Next = i < topics.Count - 1 ? topics[i + 1] : null
            });
        }

        // GET /Vocabulary/Favorites  -> yıldızlanan kelimeler (IELTS, Oxford, Speaking karışık; en son yıldızlanan en üstte)
        public async Task<IActionResult> Favorites()
        {
            var favs = await MyFavorites.OrderByDescending(f => f.CreatedAt).Select(f => f.TermKey).ToListAsync();
            var rows = await RowsAsync(_db.WordListItems.Where(w => favs.Contains(w.TermKey)), withSource: true);

            // Aynı kelime birden çok listedeyse bir kez göster; yıldızlanma sırasına göre diz
            var order = favs.Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i);
            var items = rows.GroupBy(r => VocabularyService.KeyOf(r.Term)).Select(g => g.First())
                .OrderBy(r => order.TryGetValue(VocabularyService.KeyOf(r.Term), out var i) ? i : int.MaxValue)
                .ToList();
            return View(new FavoritesPageVm { Items = items });
        }

        // POST /Vocabulary/ToggleFavorite  (JSON)  form: id (listedeki kelime)  -> yıldızlar ya da yıldızı kaldırır
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ToggleFavorite(int id)
        {
            var key = await _db.WordListItems.Where(w => w.Id == id).Select(w => w.TermKey).FirstOrDefaultAsync();
            if (key == null) return NotFound();

            var existing = await MyFavorites.FirstOrDefaultAsync(f => f.TermKey == key);
            if (existing != null)
                _db.WordFavorites.Remove(existing);
            else
                _db.WordFavorites.Add(new WordFavorite { UserId = UserId, TermKey = key, CreatedAt = DateTime.UtcNow });

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Aynı anda iki kez basıldı (benzersiz indeks): ilki geçerli
            }
            return Json(new { favorite = existing == null });
        }

        // GET /Vocabulary/Game  -> oyun seçimi
        public IActionResult Game() => View();

        // GET /Vocabulary/Pasaparola        -> turlar
        // GET /Vocabulary/Pasaparola?tur=3  -> üçüncü tur
        public async Task<IActionResult> Pasaparola(int? tur, [FromServices] PasaparolaService pasaparola)
        {
            if (tur == null) return View("PasaparolaRounds", await pasaparola.RoundsAsync(UserId));
            var game = await pasaparola.RoundAsync(tur.Value);
            return game == null ? RedirectToAction(nameof(Pasaparola)) : View(game);
        }

        // POST /Vocabulary/PasaparolaResult  (JSON)  form: round, correct, seconds
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> PasaparolaResult(int round, int correct, int seconds, [FromServices] PasaparolaService pasaparola)
        {
            var best = await pasaparola.SaveAsync(UserId, round, correct, seconds);
            return best == null ? BadRequest() : Json(new { bestCorrect = best.BestCorrect, bestSeconds = best.BestSeconds, plays = best.Plays });
        }

        // GET /Vocabulary/Quiz  -> kelime oyunu (dört şıklı)
        public async Task<IActionResult> Quiz()
        {
            var s = await _game.StatsAsync(UserId);
            return View(new WordGameVm
            {
                Total = s.Total,
                Retired = s.Retired,
                InProgress = s.InProgress,
                RetireAfter = WordGameService.RetireAfter,
                Seconds = WordGameService.SecondsPerQuestion,
                PerRound = WordGameService.QuestionsPerRound
            });
        }

        // GET /Vocabulary/GameRound  -> bir turluk sorular (JSON)
        public async Task<IActionResult> GameRound() => Json(await _game.RoundAsync(UserId));

        // POST /Vocabulary/GameAnswer  (JSON)  form: key, correct
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GameAnswer(string? key, bool correct)
        {
            if (string.IsNullOrWhiteSpace(key)) return BadRequest();
            var r = await _game.AnswerAsync(UserId, key, correct);
            if (r == null) return NotFound();
            return Json(new { correct = r.Value.Correct, retired = r.Value.Retired });
        }

        private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        private IQueryable<VocabularyEntry> Mine => _db.VocabularyEntries.Where(v => v.UserId == UserId);

        // GET /Vocabulary?filter=learning
        public async Task<IActionResult> Index(string? filter)
        {
            filter = filter is "learning" or "learned" ? filter : "all";
            var now = DateTime.UtcNow;

            var query = Mine;
            if (filter == "learning") query = query.Where(v => v.Box < VocabularyService.LearnedBox);
            if (filter == "learned") query = query.Where(v => v.Box >= VocabularyService.LearnedBox);

            // Sözlükten önceki eski kelimeler: anlamı yoksa sözlükteki genel anlamla doldurulur
            var missing = await Mine.Where(v => v.Meaning == null).Take(300).ToListAsync();
            foreach (var e in missing) e.Meaning = _glossary.GeneralMeaning(e.Term);
            if (missing.Any(e => e.Meaning != null)) await _db.SaveChangesAsync();

            var today = await _membership.VocabularyTodayAsync(UserId);
            var vm = new VocabularyIndexVm
            {
                Filter = filter,
                AddsToday = today?.Used,
                AddLimit = today?.Limit,
                Total = await Mine.CountAsync(),
                Learned = await Mine.CountAsync(v => v.Box >= VocabularyService.LearnedBox),
                Due = await Mine.CountAsync(v => v.Meaning != null && v.NextReviewAt <= now),
                MissingMeaning = await Mine.CountAsync(v => v.Meaning == null),
                Entries = await query
                    .OrderByDescending(v => v.CreatedAt)
                    .Select(v => new VocabularyEntryVm(v.Id, v.Term, v.Context, v.SourceTitle, v.SourceSkill,
                        v.Meaning, v.PartOfSpeech, v.Example, v.ExampleTr, v.Box, v.Meaning != null && v.NextReviewAt <= now, v.CreatedAt,
                        v.LastReviewedAt == null))
                    .ToListAsync()
            };
            return View(vm);
        }

        // POST /Vocabulary/Add  (Reading sınav ekranından, JSON döner)
        //   form: term, context (seçimin geçtiği cümle), attemptId, part (metin sırası), exact (öğrenci seçeneklerden birini seçti)
        // Anlam sözlükten gelir (GlossaryService), yapay zekâ kullanılmaz. Seçilen kelime bir öbeğin parçasıysa
        // önce seçenekler döner ("ask" / "ask for"); öğrencinin seçtiği seçenek exact=true ile tekrar gönderilir.
        // Öğrenci sınavda olduğu için yanıtta Türkçe anlam hiç gönderilmez; anlamı sonra kelime defterinde görür.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Add(string? term, string? context, int? attemptId, int? part, bool exact = false)
        {
            term = string.Join(' ', (term ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .Trim(' ', '.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '“', '”', '‘', '’');

            if (term.Length == 0 || !term.Any(char.IsLetter))
                return Json(new { ok = false, message = "Önce bir kelime seç." });
            if (term.Length > VocabularyService.MaxTermLength || term.Split(' ').Length > VocabularyService.MaxTermWords)
                return Json(new { ok = false, message = "Bir kelime seç." });

            // Kaynak test: sadece kullanıcının kendi denemesiyse
            var source = attemptId == null ? null : await _db.TestAttempts
                .Where(a => a.Id == attemptId && a.UserId == UserId)
                .Select(a => new { a.ExamTest.Title, a.ExamTest.Skill })
                .FirstOrDefaultAsync();
            if (source == null || source.Skill != ExamSkill.Reading)
                return Json(new { ok = false, message = "Deftere Reading metinlerinden kelime eklenebilir." });

            context = context?.Trim();
            if (context?.Length > 400) context = context[..400];

            var passage = GlossaryService.PassageKey(source.Title, part ?? 0);
            var options = _glossary.Lookup(term, context, passage, wordOnly: exact);
            if (options.Count == 0)
                return Json(new { ok = false, message = term.Contains(' ') ? "Bir kelime seç." : "Bu kelimenin sözlükte anlamı yok." });
            if (options.Count > 1)
                return Json(new { ok = false, choose = options.Select(o => new { term = o.Term }) });

            var chosen = options[0];
            var key = VocabularyService.KeyOf(chosen.Term);
            var existing = await Mine.FirstOrDefaultAsync(v => v.TermKey == key);
            if (existing != null)
            {
                if (existing.Meaning == null) { existing.Meaning = chosen.Meaning; await _db.SaveChangesAsync(); }
                return Json(new { ok = true, message = $"\"{chosen.Term}\" zaten defterinde." });
            }

            if (await Mine.CountAsync() >= MaxEntriesPerUser)
                return Json(new { ok = false, message = "Defterin dolu. Öğrendiğin kelimelerden bazılarını silebilirsin." });

            // Üyelik planının günlük hakkı (silinen kelime hakkı geri vermez)
            var denied = await _membership.UseVocabularyAddAsync(UserId);
            if (denied != null)
                return Json(new { ok = false, message = denied });

            _db.VocabularyEntries.Add(new VocabularyEntry
            {
                UserId = UserId,
                Term = chosen.Term,
                TermKey = key,
                Meaning = chosen.Meaning,
                Context = string.IsNullOrEmpty(context) ? null : context,
                SourceTitle = source.Title,
                SourceSkill = source.Skill,
                NextReviewAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            });

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Aynı anda iki kez eklenmeye çalışıldı (benzersiz indeks)
                return Json(new { ok = true, message = $"\"{chosen.Term}\" zaten defterinde." });
            }

            return Json(new { ok = true, message = $"\"{chosen.Term}\" deftere eklendi." });
        }

        // POST /Vocabulary/Edit  -> kullanıcı anlamı kendisi yazar/düzeltir
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(int id, string? meaning, string? filter)
        {
            var e = await Mine.FirstOrDefaultAsync(v => v.Id == id);
            if (e == null) return NotFound();

            meaning = meaning?.Trim();
            e.Meaning = string.IsNullOrEmpty(meaning) ? null : meaning.Length > 200 ? meaning[..200] : meaning;
            await _db.SaveChangesAsync();
            return RedirectToAction(nameof(Index), new { filter });
        }

        // POST /Vocabulary/Delete
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id, string? filter)
        {
            var e = await Mine.FirstOrDefaultAsync(v => v.Id == id);
            if (e != null)
            {
                _db.VocabularyEntries.Remove(e);
                await _db.SaveChangesAsync();
            }
            return RedirectToAction(nameof(Index), new { filter });
        }

        // GET /Vocabulary/Review  -> zamanı gelen kartlar (anlamı olanlar)
        public async Task<IActionResult> Review()
        {
            var now = DateTime.UtcNow;
            var vm = new VocabularyReviewVm
            {
                Total = await Mine.CountAsync(),
                MissingMeaning = await Mine.CountAsync(v => v.Meaning == null),
                Cards = await Mine
                    .Where(v => v.Meaning != null && v.NextReviewAt <= now)
                    .OrderBy(v => v.LastReviewedAt != null).ThenBy(v => v.Box).ThenBy(v => v.NextReviewAt)
                    .Take(CardsPerSession)
                    .Select(v => new VocabularyEntryVm(v.Id, v.Term, v.Context, v.SourceTitle, v.SourceSkill,
                        v.Meaning, v.PartOfSpeech, v.Example, v.ExampleTr, v.Box, true, v.CreatedAt, v.LastReviewedAt == null))
                    .ToListAsync()
            };
            return View(vm);
        }

        // POST /Vocabulary/Answer  (tekrar kartından, JSON)  form: id, result = learned | knew | forgot
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Answer(int id, string? result)
        {
            if (result is not ("learned" or "knew" or "forgot")) return BadRequest();

            var e = await Mine.FirstOrDefaultAsync(v => v.Id == id);
            if (e == null) return NotFound();

            VocabularyService.ApplyAnswer(e, result);
            await _db.SaveChangesAsync();
            return Json(new { box = e.Box, learned = e.Box >= VocabularyService.LearnedBox });
        }
    }
}
