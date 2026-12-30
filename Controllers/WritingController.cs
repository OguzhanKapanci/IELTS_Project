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
        private const int MaxTextLength = 10_000;

        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

        private readonly AppDbContext _db;
        private readonly GradingQueue _queue;
        private readonly MembershipService _membership;
        private readonly AiBudget _budget;

        public WritingController(AppDbContext db, GradingQueue queue, MembershipService membership, AiBudget budget)
        {
            _budget = budget;
            _db = db;
            _queue = queue;
            _membership = membership;
        }

        private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        // GET /Writing
        [AllowAnonymous]
        public async Task<IActionResult> Index()
        {
            var tests = await _db.ExamTests.ListedFor(_db, User.FindFirstValue(ClaimTypes.NameIdentifier))
                .Where(t => t.Skill == ExamSkill.Writing)
                .Select(t => new TestListItemVm
                {
                    TestId = t.Id,
                    Title = t.Title,
                    Hidden = t.HiddenAt != null,
                    Module = t.Module,
                    TotalMinutes = t.TotalMinutes,
                    TotalQuestions = t.TotalQuestions,
                    PartCount = t.Passages.Count
                })
                .ToListAsync();
            tests = tests.ByTestNumber(t => t.Title);

            if (User.Identity?.IsAuthenticated == true)
            {
                var testIds = tests.Select(t => t.TestId).ToList();
                var attempts = await _db.TestAttempts
                    // Tam denemede çözülen bölümler burada sayılmaz; onlar tam deneme sayfasında görünür
                    .Where(a => a.UserId == UserId && testIds.Contains(a.ExamTestId) && a.MockExamId == null)
                    .ToListAsync();

                foreach (var t in tests)
                {
                    var mine = attempts.Where(a => a.ExamTestId == t.TestId).ToList();
                    var done = mine.Where(a => a.SubmittedAt != null).ToList();

                    t.AttemptCount = done.Count;
                    t.BestBand = done.Where(a => a.Band != null).Select(a => a.Band).DefaultIfEmpty(null).Max();
                    t.LastAttemptId = done.OrderByDescending(a => a.SubmittedAt).FirstOrDefault()?.Id;
                    t.HasUnfinished = mine.Any(a => a.MockExamId == null && ExamClock.IsResumable(a, t.TotalMinutes, ExamSkill.Writing));
                }

                await _membership.DecorateAsync(UserId, tests);
                tests = tests.WithoutUnusedHidden();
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
            if (await _budget.IsFullAsync(AiUsageKind.WritingTask))
                ViewData["AiNotice"] = "Bugünkü yapay zekâ kapasitemiz doldu. Testi şimdi çözebilirsin; yazıların kaydedilir ve yarın kendiliğinden değerlendirilir.";
            return View("~/Views/Shared/Exam/Index.cshtml", vm);
        }

        // POST /Writing/Start/5  -> yarım kalanı açar; fresh=true ise yarım kalanı bırakıp yeni başlatır
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Start(int id, bool fresh = false)
        {
            var test = await _db.ExamTests.Include(t => t.Passages)
                .FirstOrDefaultAsync(t => t.Id == id && t.Skill == ExamSkill.Writing);
            if (test == null || test.Passages.Count == 0 || test.Passages.Any(p => !p.IsApproved))
                return NotFound();

            // Aynı kullanıcının iki başlatma isteği hakları aynı anda sayamasın
            using var userLock = await MembershipService.LockAsync(UserId);

            var unfinished = await _db.TestAttempts
                .Where(a => a.UserId == UserId && a.ExamTestId == id && a.SubmittedAt == null
                            && a.AbandonedAt == null && a.MockExamId == null)
                .OrderByDescending(a => a.StartedAt)
                .ToListAsync();

            // Yarım kalana devam etmek hak kullanmaz
            if (!fresh)
            {
                var resume = unfinished.FirstOrDefault(a => ExamClock.IsResumable(a, test.TotalMinutes, ExamSkill.Writing));
                if (resume != null) return RedirectToAction(nameof(Take), new { id = resume.Id });
            }

            // Yeni deneme (baştan başlamak dahil) planın hakkından düşer
            if (test.HiddenAt != null)
            {
                TempData["TestNotice"] = PublishedTests.HiddenText;
                return RedirectToAction(nameof(Index));
            }

            var access = await _membership.TestAccessAsync(UserId, test);
            if (!access.Allowed)
            {
                TempData["PlanError"] = access.Reason;
                return RedirectToAction(nameof(Index));
            }

            if (fresh)
            {
                foreach (var a in unfinished) a.AbandonedAt = DateTime.UtcNow;
            }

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
            if (attempt.AbandonedAt != null) return RedirectToAction(nameof(Index));

            // Süre sayfa açıkken işler: kapalı kaldığı süre sayılmasın
            ExamClock.PageOpened(attempt);
            await _db.SaveChangesAsync();

            var passages = await _db.ExamPassages.Where(p => p.ExamTestId == attempt.ExamTestId)
                .OrderBy(p => p.Order).AsNoTracking().ToListAsync();

            MockLink.SetStep(ViewData, attempt, ExamSkill.Writing);

            var vm = new WritingTakeVm
            {
                AttemptId = attempt.Id,
                Title = attempt.ExamTest.Title,
                RemainingSeconds = ExamClock.Remaining(attempt, attempt.ExamTest.TotalMinutes),
                DraftJson = attempt.DraftJson,
                Tasks = passages.Select(p => new WritingTaskVm { Order = p.Order, Def = ParseTask(p.ContentJson) }).ToList()
            };
            return View(vm);
        }

        // POST /Writing/Save/12  -> tarayıcı birkaç saniyede bir yazıların taslağını ve geçen süreyi gönderir
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(int id, string? draft, int elapsed)
        {
            var attempt = await _db.TestAttempts.Include(a => a.ExamTest)
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId && a.ExamTest.Skill == ExamSkill.Writing);
            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt != null || attempt.AbandonedAt != null) return Conflict();

            ExamClock.AddActiveTime(attempt, elapsed);
            if (draft != null && draft.Length <= ExamClock.MaxDraftLength) attempt.DraftJson = draft;
            await _db.SaveChangesAsync();

            return Json(new { remaining = ExamClock.Remaining(attempt, attempt.ExamTest.TotalMinutes) });
        }

        // POST /Writing/Submit/12   form alanları: texts[1], texts[2]  (görev sırası -> metin)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Submit(int id, Dictionary<int, string?> texts, int elapsed)
        {
            var attempt = await _db.TestAttempts.Include(a => a.ExamTest)
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId && a.ExamTest.Skill == ExamSkill.Writing);
            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt != null) return RedirectToAction(nameof(Result), new { id });
            if (attempt.AbandonedAt != null) return RedirectToAction(nameof(Index));

            ExamClock.AddActiveTime(attempt, elapsed);
            attempt.DraftJson = null;

            texts ??= new(); // hiç metin alanı gelmezse ASP.NET sözlüğü oluşturmaz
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
            attempt.WritingOverallStatus = GradingStatus.Pending;
            await _db.SaveChangesAsync();

            foreach (var s in attempt.WritingSubmissions) _queue.Enqueue(GradingJob.Writing(s.Id));

            // Tam denemenin parçasıysa değerlendirme arka planda sürerken sıradaki bölüme geçilir
            if (attempt.MockExamId != null)
                return RedirectToAction("Continue", "Mock", new { id = attempt.MockExamId });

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

            ViewData["MockExamId"] = attempt.MockExamId;

            var vm = new WritingResultVm
            {
                AttemptId = attempt.Id,
                TestId = attempt.ExamTestId,
                Title = attempt.ExamTest.Title,
                Band = attempt.Band,
                Duration = ExamClock.Duration(attempt),
                SubmittedAt = attempt.SubmittedAt.Value,
                OverallStatus = attempt.WritingOverallStatus,
                Overall = attempt.WritingOverallJson == null ? null : JsonSerializer.Deserialize<WritingOverallFeedback>(attempt.WritingOverallJson, JsonOptions),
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
            vm.TimeNote = WritingTime.Check(attempt.UsedSeconds, attempt.ExamTest.TotalMinutes, vm.Tasks
                .Select(t => new WritingOverallTask(t.Order, t.Def, t.Text, t.WordCount, t.Band, t.Feedback)).ToList()).StudentNote();

            // Çok kısa yazılar yapay zekâya gitmez, hemen sonuçlanır; "yarın" notu yalnızca yapay zekâ bekleyenler için
            ViewData["AiFull"] = vm.Tasks.Any(t => t.Status == GradingStatus.Pending && t.WordCount >= GradingWorker.MinWritingWords)
                                 && await _budget.IsFullAsync(AiUsageKind.WritingTask);
            ViewData["OverallFull"] = !vm.IsPending && vm.OverallStatus == GradingStatus.Pending && await _budget.IsFullAsync(AiUsageKind.WritingOverall);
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

            // Önce görevler, sonra ikisinin ortak değerlendirmesi biter. Bir görev puanlanamadıysa ortak değerlendirme beklenmez.
            // Sayfa ikisinde de yenilenir: puanlar hazır olunca, sonra genel değerlendirme gelince.
            var tasksDone = statuses.All(s => s != GradingStatus.Pending);
            var overallPending = tasksDone && statuses.All(s => s == GradingStatus.Graded)
                && await _db.TestAttempts.AnyAsync(a => a.Id == id && a.UserId == UserId && a.WritingOverallStatus == GradingStatus.Pending);
            return Json(new { done = tasksDone, overallDone = tasksDone && !overallPending });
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
            // Görevler puanlanmış, yalnızca genel değerlendirme hazırlanamamış olabilir
            var overall = failed.Count > 0 ? null : await _db.TestAttempts
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId && a.WritingOverallStatus == GradingStatus.Failed);
            if (overall != null) overall.WritingOverallStatus = GradingStatus.Pending;

            await _db.SaveChangesAsync();
            if (overall != null) _queue.Enqueue(GradingJob.WritingOverall(overall.Id));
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
