using System.Collections.Concurrent;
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

        // Aynı kullanıcı "Anlamlarını getir"e iki kez basarsa iki istek (iki ücret) olmasın
        private static readonly ConcurrentDictionary<string, byte> Filling = new();

        private readonly AppDbContext _db;
        private readonly VocabularyService _vocab;
        private readonly ILogger<VocabularyController> _logger;

        public VocabularyController(AppDbContext db, VocabularyService vocab, ILogger<VocabularyController> logger)
        {
            _db = db;
            _vocab = vocab;
            _logger = logger;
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

            var vm = new VocabularyIndexVm
            {
                Filter = filter,
                Total = await Mine.CountAsync(),
                Learned = await Mine.CountAsync(v => v.Box >= VocabularyService.LearnedBox),
                Due = await Mine.CountAsync(v => v.Meaning != null && v.NextReviewAt <= now),
                // Anlamı olmayan ya da örnek cümlesinin Türkçesi henüz olmayan kelimeler
                MissingMeaning = await Mine.CountAsync(v => v.Meaning == null || (v.Example != null && v.ExampleTr == null)),
                Entries = await query
                    .OrderByDescending(v => v.CreatedAt)
                    .Select(v => new VocabularyEntryVm(v.Id, v.Term, v.Context, v.SourceTitle, v.SourceSkill,
                        v.Meaning, v.PartOfSpeech, v.Example, v.ExampleTr, v.Box, v.Meaning != null && v.NextReviewAt <= now, v.CreatedAt,
                        v.LastReviewedAt == null))
                    .ToListAsync()
            };
            return View(vm);
        }

        // POST /Vocabulary/Add  (sınav ekranından, JSON döner)  form: term, context, attemptId
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Add(string? term, string? context, int? attemptId)
        {
            term = string.Join(' ', (term ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .Trim(' ', '.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '“', '”', '‘', '’');

            if (term.Length == 0 || !term.Any(char.IsLetter))
                return Json(new { ok = false, message = "Önce bir kelime seç." });
            if (term.Length > VocabularyService.MaxTermLength || term.Split(' ').Length > VocabularyService.MaxTermWords)
                return Json(new { ok = false, message = $"Deftere en fazla {VocabularyService.MaxTermWords} kelimelik bir ifade ekleyebilirsin." });

            var key = VocabularyService.KeyOf(term);
            if (await Mine.AnyAsync(v => v.TermKey == key))
                return Json(new { ok = true, message = $"\"{term}\" zaten defterinde." });

            if (await Mine.CountAsync() >= MaxEntriesPerUser)
                return Json(new { ok = false, message = "Defterin dolu. Öğrendiğin kelimelerden bazılarını silebilirsin." });

            // Kaynak test: sadece kullanıcının kendi denemesiyse
            var source = attemptId == null ? null : await _db.TestAttempts
                .Where(a => a.Id == attemptId && a.UserId == UserId)
                .Select(a => new { a.ExamTest.Title, a.ExamTest.Skill })
                .FirstOrDefaultAsync();

            context = context?.Trim();
            if (context?.Length > 400) context = context[..400];

            _db.VocabularyEntries.Add(new VocabularyEntry
            {
                UserId = UserId,
                Term = term,
                TermKey = key,
                Context = string.IsNullOrEmpty(context) ? null : context,
                SourceTitle = source?.Title,
                SourceSkill = source?.Skill,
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
                return Json(new { ok = true, message = $"\"{term}\" zaten defterinde." });
            }

            return Json(new { ok = true, message = $"\"{term}\" deftere eklendi." });
        }

        // POST /Vocabulary/Meanings  -> anlamı olmayan kelimeleri tek istekte yapay zekâyla doldurur (sadece kullanıcı basınca)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Meanings(CancellationToken ct)
        {
            var userId = UserId;
            if (!Filling.TryAdd(userId, 0)) return RedirectToAction(nameof(Index));

            try
            {
                var entries = await Mine.Where(v => v.Meaning == null)
                    .OrderBy(v => v.CreatedAt)
                    .Take(VocabularyService.MaxMeaningsPerRequest)
                    .ToListAsync(ct);

                var filled = 0;
                if (entries.Count > 0)
                {
                    filled = await _vocab.FillMeaningsAsync(entries, ct);
                    await _db.SaveChangesAsync(ct);
                }

                // Eski kelimeler: örnek cümlesi var ama Türkçesi yok -> sadece cümleyi çevir
                var untranslated = await Mine.Where(v => v.Meaning != null && v.Example != null && v.ExampleTr == null)
                    .OrderBy(v => v.CreatedAt)
                    .Take(VocabularyService.MaxMeaningsPerRequest)
                    .ToListAsync(ct);
                var translated = 0;
                if (untranslated.Count > 0)
                {
                    translated = await _vocab.TranslateExamplesAsync(untranslated, ct);
                    await _db.SaveChangesAsync(ct);
                }

                var parts = new List<string>();
                if (filled > 0) parts.Add($"{filled} kelimenin anlamı eklendi");
                if (translated > 0) parts.Add($"{translated} örnek cümlenin Türkçesi eklendi");
                if (parts.Count > 0) TempData["VocabMessage"] = string.Join(", ", parts) + ".";
            }
            catch (GradingException ex)
            {
                _logger.LogWarning("Kelime anlamları getirilemedi: {Message}", ex.Message);
                TempData["VocabError"] = "Anlamlar şu an getirilemedi. Birkaç dakika sonra tekrar dene.";
            }
            finally
            {
                Filling.TryRemove(userId, out _);
            }

            return RedirectToAction(nameof(Index));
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
