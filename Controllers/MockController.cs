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
    // Tam deneme sınavı: dört bölüm sınav günündeki sırayla çözülür.
    // Her bölüm kendi denetleyicisinde (ListeningController, ReadingController...) çözülür;
    // bölüm gönderilince o denetleyici kullanıcıyı buraya (Continue) geri yollar.
    // Bölüm puanları sınav bitene kadar gösterilmez, en sonda hepsi birlikte açıklanır.
    [Authorize]
    public class MockController : Controller
    {
        private readonly AppDbContext _db;
        private readonly MembershipService _membership;
        private readonly AiBudget _budget;

        public MockController(AppDbContext db, MembershipService membership, AiBudget budget)
        {
            _budget = budget;
            _db = db;
            _membership = membership;
        }

        private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        // GET /Mock
        [AllowAnonymous]
        public async Task<IActionResult> Index()
        {
            var vm = new MockIndexVm();
            if (User.Identity?.IsAuthenticated != true) return View(vm);

            var mocks = await _db.MockExams
                .Where(m => m.UserId == UserId)
                .Include(m => m.Attempts).ThenInclude(a => a.ExamTest)
                .OrderByDescending(m => m.StartedAt)
                .AsNoTracking()
                .ToListAsync();

            var open = mocks.FirstOrDefault(m => m.CompletedAt == null);
            if (open != null)
            {
                vm.InProgressId = open.Id;
                vm.InProgressSkill = CurrentStep(open);
            }
            vm.BlockedReason = await _membership.MockBlockedReasonAsync(UserId);

            foreach (var m in mocks.Where(m => m.CompletedAt != null).OrderByDescending(m => m.CompletedAt))
            {
                vm.History.Add(new MockHistoryItemVm
                {
                    Id = m.Id,
                    CompletedAt = m.CompletedAt!.Value,
                    Sections = await SectionsAsync(m)
                });
            }

            return View(vm);
        }

        // POST /Mock/Start  -> yeni tam deneme açar ve doğrudan Listening'i başlatır.
        // Yarım kalan deneme varsa ona devam edilir; fresh=true ise ("Baştan yeni deneme") yenisi açılır (bir deneme hakkı kullanır).
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Start(bool fresh = false)
        {
            using var userLock = await MembershipService.LockAsync(UserId);

            // Yarım kalan tam deneme varsa yenisi açılmaz, ona devam edilir
            var openId = await _db.MockExams
                .Where(m => m.UserId == UserId && m.CompletedAt == null)
                .OrderByDescending(m => m.StartedAt)
                .Select(m => (int?)m.Id)
                .FirstOrDefaultAsync();
            if (openId != null && !fresh) return RedirectToAction(nameof(Continue), new { id = openId });

            var blocked = await _membership.MockBlockedReasonAsync(UserId);
            if (blocked != null)
            {
                TempData["PlanError"] = blocked;
                return RedirectToAction(nameof(Index));
            }

            var mock = new MockExam { UserId = UserId, StartedAt = DateTime.UtcNow };
            _db.MockExams.Add(mock);
            await _db.SaveChangesAsync();

            return await StartStepAsync(mock);
        }

        // GET /Mock/Continue/5  -> sıradaki bölümü gösterir (bölüm arası sayfa) ya da sonuca yollar
        public async Task<IActionResult> Continue(int id)
        {
            var mock = await LoadAsync(id);
            if (mock == null) return NotFound();

            var next = CurrentStep(mock);
            if (next == null)
            {
                if (mock.CompletedAt == null)
                {
                    mock.CompletedAt = DateTime.UtcNow;
                    await _db.SaveChangesAsync();
                }
                return RedirectToAction(nameof(Result), new { id });
            }

            // Yarım kalan bölüm varsa kullanıcı seçer: kaldığı yerden devam ya da bölümü baştan başlatma
            // (Speaking hariç: canlı görüşme yarıdan devam ettirilemez)
            var open = OpenAttempt(mock, next.Value);

            var finished = MockSteps.Order.LastOrDefault(s => mock.Attempts.Any(a => a.ExamTest.Skill == s && a.SubmittedAt != null));
            var (hasTest, blocked) = open != null || UnusedSpeaking(mock, next.Value) != null
                ? (true, null)
                : await StepAvailabilityAsync(mock, next.Value);
            // Speaking canlı yapay zekâ ister; diğer bölümler sınır dolsa da çözülebilir
            ViewData["AiFull"] = next == ExamSkill.Speaking && await _budget.IsFullAsync(AiUsageKind.SpeakingSession);
            return View("Break", new MockBreakVm
            {
                MockId = mock.Id,
                Next = next.Value,
                Finished = MockSteps.StepOf(next.Value) > 1 ? finished : null,
                HasTest = hasTest,
                BlockedReason = blocked,
                CanRestart = StepAttempts(mock, next.Value) < MembershipService.MaxAttemptsPerMockStep,
                ResumeAttemptId = open?.Id,
                ResumeRemainingSeconds = open == null ? 0 : ExamClock.Remaining(open, open.ExamTest.TotalMinutes)
            });
        }

        // POST /Mock/Next/5  -> bölüm arası sayfadaki "Başla" / "Kaldığın yerden devam et" düğmesi.
        // fresh=true: yarım kalan bölümü bırakıp o bölümü baştan başlatır.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Next(int id, bool fresh = false)
        {
            using var userLock = await MembershipService.LockAsync(UserId);

            var mock = await LoadAsync(id);
            if (mock == null) return NotFound();
            var step = CurrentStep(mock);
            if (step == null) return RedirectToAction(nameof(Continue), new { id });

            // Baştan başlatma yeni deneme açar: bölüm başına sınır ve plan hakkı aşılmasın
            if (fresh && StepAttempts(mock, step.Value) >= MembershipService.MaxAttemptsPerMockStep)
                return RedirectToAction(nameof(Continue), new { id });

            // Yerine açılacak test yoksa (ör. test gizlendi) yarım kalan bölüm bırakılmaz
            if (fresh && await PickTestAsync(step.Value) == null)
                return RedirectToAction(nameof(Continue), new { id });

            if (fresh)
            {
                var open = OpenAttempt(mock, step.Value);
                if (open != null) open.AbandonedAt = DateTime.UtcNow;
            }

            return await StartStepAsync(mock);
        }

        // GET /Mock/Result/5
        public async Task<IActionResult> Result(int id)
        {
            var mock = await LoadAsync(id);
            if (mock == null) return NotFound();
            if (mock.CompletedAt == null) return RedirectToAction(nameof(Continue), new { id });

            // Yapay zekâ bekleyen bölüm var mı (çok kısa cevaplar yapay zekâya gitmez, hemen sonuçlanır)
            var ids = mock.Attempts.Select(a => a.Id).ToList();
            var waitsForAi = await _db.WritingSubmissions.AnyAsync(w => ids.Contains(w.TestAttemptId) && w.Status == GradingStatus.Pending && w.WordCount >= GradingWorker.MinWritingWords)
                          || await _db.SpeakingSubmissions.AnyAsync(s => ids.Contains(s.TestAttemptId) && s.Status == GradingStatus.Pending && s.CandidateWordCount >= GradingWorker.MinSpeakingWords);
            ViewData["AiFull"] = waitsForAi && await _budget.IsFullAsync(AiUsageKind.SpeakingGrading);
            return View(new MockResultVm
            {
                MockId = mock.Id,
                StartedAt = mock.StartedAt,
                CompletedAt = mock.CompletedAt.Value,
                Sections = await SectionsAsync(mock)
            });
        }

        // GET /Mock/Status/5  -> sonuç sayfası Writing/Speaking puanı geldi mi diye bunu sorar
        [HttpGet]
        public async Task<IActionResult> Status(int id)
        {
            var mock = await LoadAsync(id);
            if (mock == null) return NotFound();

            var sections = await SectionsAsync(mock);
            return Json(new { done = sections.All(s => s.Status != GradingStatus.Pending) });
        }

        // ---------------------------------------------------------------

        private Task<MockExam?> LoadAsync(int id) =>
            _db.MockExams
                .Include(m => m.Attempts).ThenInclude(a => a.ExamTest)
                .FirstOrDefaultAsync(m => m.Id == id && m.UserId == UserId);

        // Henüz gönderilmemiş ilk bölüm; hepsi gönderildiyse null
        private static ExamSkill? CurrentStep(MockExam mock)
        {
            foreach (var skill in MockSteps.Order)
                if (!mock.Attempts.Any(a => a.ExamTest.Skill == skill && a.SubmittedAt != null))
                    return skill;
            return null;
        }

        private static TestAttempt? OpenAttempt(MockExam mock, ExamSkill skill)
        {
            if (skill == ExamSkill.Speaking) return null;
            // Süresi dolmuş ama gönderilememiş deneme de açılır: sayfa, saklanan cevapları hemen gönderir
            return mock.Attempts
                .Where(a => a.ExamTest.Skill == skill && a.SubmittedAt == null && a.AbandonedAt == null)
                .OrderByDescending(a => a.StartedAt)
                .FirstOrDefault();
        }

        // Bu tam denemede bu bölüm kaç kez başlatıldı (Speaking'de görevliye bağlanılmamış deneme sayılmaz)
        private static int StepAttempts(MockExam mock, ExamSkill skill) =>
            mock.Attempts.Count(a => a.ExamTest.Skill == skill
                                     && !(skill == ExamSkill.Speaking && a.SubmittedAt == null && a.RealtimeSessions == 0));

        // Speaking: görevliye hiç bağlanılmamış, süresi geçmemiş deneme yeniden açılır (yeni deneme oluşturulmaz)
        private static TestAttempt? UnusedSpeaking(MockExam mock, ExamSkill skill)
        {
            if (skill != ExamSkill.Speaking) return null;
            return mock.Attempts
                .Where(a => a.ExamTest.Skill == skill && a.SubmittedAt == null && a.AbandonedAt == null
                            && a.RealtimeSessions == 0 && a.StartedAt.AddMinutes(a.ExamTest.TotalMinutes) > DateTime.UtcNow)
                .OrderByDescending(a => a.StartedAt)
                .FirstOrDefault();
        }

        // Bölüm başlatılabilir mi; başlatılamıyorsa nedeni
        private async Task<(bool HasTest, string? Blocked)> StepAvailabilityAsync(MockExam mock, ExamSkill skill)
        {
            if (StepAttempts(mock, skill) >= MembershipService.MaxAttemptsPerMockStep)
                return (true, $"Bu bölümü bu denemede {MembershipService.MaxAttemptsPerMockStep} kez başlattın; tekrar başlatılamıyor. Yeni bir tam deneme açabilirsin.");

            if (await PickTestAsync(skill) != null) return (true, null);

            var published = await _db.ExamTests.Published().Where(t => t.Skill == skill).ToListAsync();
            if (published.Count > 0 && !await _membership.PlanOpensAnyAsync(UserId, published))
                return (true, MembershipService.FixingText(skill)); // planın açtığı test yönetici tarafından gizlenmiş
            return published.Count > 0
                ? (true, $"{skill} bölümündeki bütün testlerde çözme hakkın bitti (tam denemede çözdüklerin de hakka sayılır), bu yüzden deneme devam edemiyor.")
                : (false, null);
        }

        // Sıradaki bölümün denemesini oluşturur ve çözme ekranına yollar
        private async Task<IActionResult> StartStepAsync(MockExam mock)
        {
            var skill = CurrentStep(mock)!.Value;

            var open = OpenAttempt(mock, skill) ?? UnusedSpeaking(mock, skill);
            if (open != null) return RedirectToAction("Take", skill.ToString(), new { id = open.Id });

            // Hak kontrolü sunucuda: bölüm başına sınır ve planın test hakları
            if (StepAttempts(mock, skill) >= MembershipService.MaxAttemptsPerMockStep)
                return RedirectToAction(nameof(Continue), new { id = mock.Id });

            var test = await PickTestAsync(skill);
            if (test == null) return RedirectToAction(nameof(Continue), new { id = mock.Id });

            var total = skill switch
            {
                ExamSkill.Listening or ExamSkill.Reading =>
                    await _db.Questions.CountAsync(q => q.QuestionGroup.ExamPassage.ExamTestId == test.Id),
                ExamSkill.Writing => await _db.ExamPassages.CountAsync(p => p.ExamTestId == test.Id),
                _ => 3
            };

            var attempt = new TestAttempt
            {
                UserId = UserId,
                ExamTestId = test.Id,
                MockExamId = mock.Id,
                StartedAt = DateTime.UtcNow,
                TotalQuestions = total
            };
            _db.TestAttempts.Add(attempt);
            await _db.SaveChangesAsync();

            return RedirectToAction("Take", skill.ToString(), new { id = attempt.Id });
        }

        // Bu bölümde hangi test gelecek:
        //   1) Hiç çözülmemiş test varsa, numarası en küçük olanı.
        //   2) Hepsi çözülmüşse, en düşük band alınan test (puanı son gönderilen denemeye göre; eşitlikte küçük numara).
        // Yarıda bırakılan denemeler "çözülmüş" sayılmaz. Writing/Speaking'de puanı henüz gelmemiş deneme yok sayılır.
        private async Task<ExamTest?> PickTestAsync(ExamSkill skill)
        {
            var userId = UserId;

            var tests = await _db.ExamTests.Published()
                .Where(t => t.Skill == skill)
                .ToListAsync();
            // Sadece planın açtığı ve hakkı kalan testler
            tests = await _membership.MockEligibleAsync(userId, tests);
            if (tests.Count == 0) return null;

            var attempts = await _db.TestAttempts
                .Where(a => a.UserId == userId && a.SubmittedAt != null && a.ExamTest.Skill == skill)
                .Select(a => new { a.ExamTestId, a.SubmittedAt, a.Score, a.TotalQuestions, a.Band })
                .ToListAsync();

            // Bir testteki son puanın; hiç (puanlanmış) çözülmediyse null
            double? LatestBand(int testId) => attempts
                .Where(a => a.ExamTestId == testId)
                .OrderByDescending(a => a.SubmittedAt)
                .Select(a => skill is ExamSkill.Listening or ExamSkill.Reading
                    ? BandScoring.ToBand(skill, a.Score ?? 0, a.TotalQuestions)
                    : a.Band)
                .FirstOrDefault(b => b != null);

            return tests
                .Select(t => new { Test = t, Band = LatestBand(t.Id) })
                .OrderBy(x => x.Band != null)                    // önce çözülmemişler
                .ThenBy(x => x.Band ?? 0)                        // sonra en düşük puan
                .ThenBy(x => TestNumber(x.Test.Title))           // eşitlikte küçük numara
                .ThenBy(x => x.Test.Title)
                .First().Test;
        }

        // "Academic Reading Practice Test 12" -> 12. Alfabetik sıralamada "Test 10" "Test 2"den önce gelirdi.
        private static int TestNumber(string title)
        {
            var m = System.Text.RegularExpressions.Regex.Match(title, @"(\d+)\s*$");
            return m.Success && int.TryParse(m.Groups[1].Value, out var n) ? n : int.MaxValue;
        }

        // Her bölümün son gönderilen denemesi, bandı ve değerlendirme durumu
        private async Task<List<MockSectionVm>> SectionsAsync(MockExam mock)
        {
            var result = new List<MockSectionVm>();

            foreach (var skill in MockSteps.Order)
            {
                var a = mock.Attempts
                    .Where(x => x.ExamTest.Skill == skill && x.SubmittedAt != null)
                    .OrderByDescending(x => x.SubmittedAt)
                    .FirstOrDefault();
                if (a == null) continue;

                var section = new MockSectionVm { Skill = skill, AttemptId = a.Id, TestTitle = a.ExamTest.Title };

                switch (skill)
                {
                    case ExamSkill.Listening:
                    case ExamSkill.Reading:
                        section.Band = BandScoring.ToBand(skill, a.Score ?? 0, a.TotalQuestions);
                        section.Status = GradingStatus.Graded;
                        section.Detail = $"{a.Score ?? 0} / {a.TotalQuestions} doğru";
                        break;

                    case ExamSkill.Writing:
                        var ws = await _db.WritingSubmissions
                            .Where(w => w.TestAttemptId == a.Id).Select(w => w.Status).ToListAsync();
                        section.Status = ws.Any(s => s == GradingStatus.Failed) ? GradingStatus.Failed
                            : ws.Any(s => s == GradingStatus.Pending) ? GradingStatus.Pending
                            : GradingStatus.Graded;
                        section.Band = section.Status == GradingStatus.Graded ? a.Band : null;
                        section.Detail = "Task 1 ve Task 2";
                        break;

                    case ExamSkill.Speaking:
                        var ss = await _db.SpeakingSubmissions
                            .Where(s => s.TestAttemptId == a.Id).Select(s => (GradingStatus?)s.Status).FirstOrDefaultAsync();
                        section.Status = ss ?? GradingStatus.Failed;
                        section.Band = section.Status == GradingStatus.Graded ? a.Band : null;
                        section.Detail = "Part 1, 2 ve 3";
                        break;
                }

                result.Add(section);
            }

            return result;
        }
    }
}
