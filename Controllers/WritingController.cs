using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.Services;
using IELTS_Project.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Controllers
{
    // Writing'in akışı Reading/Listening'e benzer ama sorular yerine iki uzun yazı var
    // ve puanı yapay zekâ arka planda verir.
    [Authorize]
    public class WritingController : Controller
    {
        private static readonly TimeSpan GracePeriod = TimeSpan.FromMinutes(2);
        private const int MaxTextLength = 10_000;

        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

        private readonly AppDbContext _db;
        private readonly GradingQueue _queue;

        public WritingController(AppDbContext db, GradingQueue queue)
        {
            _db = db;
            _queue = queue;
        }

        private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        // GET /Writing
        [AllowAnonymous]
        public async Task<IActionResult> Index()
        {
            var tests = await _db.ExamTests
                .Where(t => t.Skill == ExamSkill.Writing && t.Passages.Any() && t.Passages.All(p => p.IsApproved))
                .OrderBy(t => t.Title)
                .Select(t => new TestListItemVm
                {
                    TestId = t.Id,
                    Title = t.Title,
                    Module = t.Module,
                    TotalMinutes = t.TotalMinutes,
                    TotalQuestions = t.TotalQuestions,
                    PartCount = t.Passages.Count
                })
                .ToListAsync();

            if (User.Identity?.IsAuthenticated == true)
            {
                var testIds = tests.Select(t => t.TestId).ToList();
                var attempts = await _db.TestAttempts
                    .Where(a => a.UserId == UserId && testIds.Contains(a.ExamTestId))
                    .Select(a => new { a.Id, a.ExamTestId, a.Band, a.SubmittedAt, a.StartedAt })
                    .ToListAsync();

                foreach (var t in tests)
                {
                    var mine = attempts.Where(a => a.ExamTestId == t.TestId).ToList();
                    var done = mine.Where(a => a.SubmittedAt != null).ToList();

                    t.AttemptCount = done.Count;
                    t.BestBand = done.Where(a => a.Band != null).Select(a => a.Band).DefaultIfEmpty(null).Max();
                    t.LastAttemptId = done.OrderByDescending(a => a.SubmittedAt).FirstOrDefault()?.Id;
                    t.HasUnfinished = mine.Any(a => a.SubmittedAt == null
                        && a.StartedAt.AddMinutes(t.TotalMinutes) + GracePeriod > DateTime.UtcNow);
                }
            }

            var vm = new SkillIndexVm
            {
                Skill = ExamSkill.Writing,
                Kicker = "Bölüm III",
                Description = "Her test iki görevden oluşur: Task 1'de bir grafiği anlatırsın (en az 150 kelime), Task 2'de bir deneme yazarsın (en az 250 kelime). " +
                              "Toplam süre 60 dakikadır. Yazıların IELTS'in dört resmi kriterine göre yapay zekâ ile değerlendirilir:",
                Criteria =
                {
                    ("Task Achievement / Task Response", "Görevin Yerine Getirilmesi"),
                    ("Coherence and Cohesion", "Tutarlılık ve Bağdaşıklık"),
                    ("Lexical Resource", "Kelime Bilgisi"),
                    ("Grammatical Range and Accuracy", "Dil Bilgisi Çeşitliliği ve Doğruluğu")
                },
                Tests = tests
            };
            return View("~/Views/Shared/Exam/Index.cshtml", vm);
        }

        // POST /Writing/Start/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Start(int id)
        {
            var test = await _db.ExamTests.Include(t => t.Passages)
                .FirstOrDefaultAsync(t => t.Id == id && t.Skill == ExamSkill.Writing);
            if (test == null || test.Passages.Count == 0 || test.Passages.Any(p => !p.IsApproved))
                return NotFound();

            var unfinished = await _db.TestAttempts
                .Where(a => a.UserId == UserId && a.ExamTestId == id && a.SubmittedAt == null)
                .OrderByDescending(a => a.StartedAt)
                .FirstOrDefaultAsync();

            if (unfinished != null && unfinished.StartedAt.AddMinutes(test.TotalMinutes) + GracePeriod > DateTime.UtcNow)
                return RedirectToAction(nameof(Take), new { id = unfinished.Id });

            var attempt = new TestAttempt
            {
                UserId = UserId,
                ExamTestId = id,
                StartedAt = DateTime.UtcNow,
                TotalQuestions = test.Passages.Count
            };
            _db.TestAttempts.Add(attempt);
            await _db.SaveChangesAsync();

            return RedirectToAction(nameof(Take), new { id = attempt.Id });
        }

        // GET /Writing/Take/12
        public async Task<IActionResult> Take(int id)
        {
            var attempt = await _db.TestAttempts.Include(a => a.ExamTest)
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId && a.ExamTest.Skill == ExamSkill.Writing);
            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt != null) return RedirectToAction(nameof(Result), new { id });

            var passages = await _db.ExamPassages.Where(p => p.ExamTestId == attempt.ExamTestId)
                .OrderBy(p => p.Order).AsNoTracking().ToListAsync();

            var endsAt = attempt.StartedAt.AddMinutes(attempt.ExamTest.TotalMinutes);

            var vm = new WritingTakeVm
            {
                AttemptId = attempt.Id,
                Title = attempt.ExamTest.Title,
                RemainingSeconds = (int)Math.Max(0, (endsAt - DateTime.UtcNow).TotalSeconds),
                Tasks = passages.Select(p => new WritingTaskVm { Order = p.Order, Def = ParseTask(p.ContentJson) }).ToList()
            };
            return View(vm);
        }

        // POST /Writing/Submit/12   form alanları: texts[1], texts[2]  (görev sırası -> metin)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Submit(int id, Dictionary<int, string?> texts)
        {
            var attempt = await _db.TestAttempts.Include(a => a.ExamTest)
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId && a.ExamTest.Skill == ExamSkill.Writing);
            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt != null) return RedirectToAction(nameof(Result), new { id });

            var passages = await _db.ExamPassages.Where(p => p.ExamTestId == attempt.ExamTestId).ToListAsync();

            foreach (var p in passages)
            {
                texts.TryGetValue(p.Order, out var text);
                text = (text ?? string.Empty).Trim();
                if (text.Length > MaxTextLength) text = text[..MaxTextLength];

                attempt.WritingSubmissions.Add(new WritingSubmission
                {
                    ExamPassageId = p.Id,
                    Text = text,
                    WordCount = CountWords(text),
                    Status = GradingStatus.Pending
                });
            }

            attempt.SubmittedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            foreach (var s in attempt.WritingSubmissions) _queue.Enqueue(GradingJob.Writing(s.Id));

            return RedirectToAction(nameof(Result), new { id });
        }

        // GET /Writing/Result/12
        public async Task<IActionResult> Result(int id)
        {
            var attempt = await _db.TestAttempts
                .Include(a => a.ExamTest)
                .Include(a => a.WritingSubmissions).ThenInclude(w => w.ExamPassage)
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId && a.ExamTest.Skill == ExamSkill.Writing);
            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt == null) return RedirectToAction(nameof(Take), new { id });

            var vm = new WritingResultVm
            {
                AttemptId = attempt.Id,
                TestId = attempt.ExamTestId,
                Title = attempt.ExamTest.Title,
                Band = attempt.Band,
                Duration = attempt.SubmittedAt - attempt.StartedAt,
                SubmittedAt = attempt.SubmittedAt.Value,
                Tasks = attempt.WritingSubmissions
                    .OrderBy(w => w.ExamPassage.Order)
                    .Select(w => new WritingResultTaskVm
                    {
                        Order = w.ExamPassage.Order,
                        Def = ParseTask(w.ExamPassage.ContentJson),
                        Text = w.Text,
                        WordCount = w.WordCount,
                        Status = w.Status,
                        Band = w.Band,
                        Feedback = w.FeedbackJson == null ? null : JsonSerializer.Deserialize<WritingFeedback>(w.FeedbackJson, JsonOptions),
                        Error = w.Error
                    }).ToList()
            };
            return View(vm);
        }

        // GET /Writing/Status/12  -> sonuç sayfası değerlendirme bitti mi diye bunu sorar
        [HttpGet]
        public async Task<IActionResult> Status(int id)
        {
            var statuses = await _db.WritingSubmissions
                .Where(w => w.TestAttemptId == id && w.TestAttempt.UserId == UserId)
                .Select(w => w.Status)
                .ToListAsync();
            if (statuses.Count == 0) return NotFound();

            return Json(new { done = statuses.All(s => s != GradingStatus.Pending) });
        }

        // POST /Writing/Retry/12  -> başarısız olan değerlendirmeleri yeniden sıraya al
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Retry(int id)
        {
            var failed = await _db.WritingSubmissions
                .Where(w => w.TestAttemptId == id && w.TestAttempt.UserId == UserId && w.Status == GradingStatus.Failed)
                .ToListAsync();

            foreach (var w in failed)
            {
                w.Status = GradingStatus.Pending;
                w.GradingTries = 0;
                w.Error = null;
            }
            await _db.SaveChangesAsync();
            failed.ForEach(w => _queue.Enqueue(GradingJob.Writing(w.Id)));

            return RedirectToAction(nameof(Result), new { id });
        }

        private static WritingTaskDef ParseTask(string json)
            => JsonSerializer.Deserialize<WritingTaskDef>(json, JsonOptions)
               ?? throw new InvalidDataException("Writing görevi okunamadı.");

        // Kelime sayısı: boşluklarla ayrılmış, en az bir harf/rakam içeren parçalar (tarayıcıdaki sayaçla aynı kural)
        public static int CountWords(string text)
            => Regex.Matches(text, @"\S+").Count(m => m.Value.Any(char.IsLetterOrDigit));
    }
}
