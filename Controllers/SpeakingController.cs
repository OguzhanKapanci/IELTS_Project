using System.Security.Claims;
using System.Text.Json;
using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.Services;
using IELTS_Project.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Controllers
{
    // Speaking: tarayıcı OpenAI Realtime ile canlı konuşur (sınav görevlisi yapay zekâ).
    // Sunucu sadece kısa ömürlü bir geçici anahtar verir; asıl API anahtarı tarayıcıya hiç gitmez.
    // Sınav bitince konuşma dökümü buraya gönderilir ve arka planda puanlanır.
    [Authorize]
    public class SpeakingController : Controller
    {
        private static readonly TimeSpan GracePeriod = TimeSpan.FromMinutes(2);
        private const int MaxSessionsPerAttempt = 3;   // bağlantı koparsa birkaç kez yeniden bağlanabilsin, fazlası değil
        private const int MaxTestSeconds = 18 * 60;    // masraf güvenliği: oturum en fazla 18 dakika

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly AppDbContext _db;
        private readonly GradingQueue _queue;
        private readonly OpenAIClient _openAI;
        private readonly IConfiguration _config;
        private readonly ILogger<SpeakingController> _logger;
        private readonly IWebHostEnvironment _env;
        private readonly MembershipService _membership;
        private readonly AiBudget _budget;

        private const string BudgetFull = "Bugünkü yapay zekâ kapasitemiz doldu. Speaking sınavına yarın yeniden başlayabilirsin; hakkın azalmadı.";

        public SpeakingController(AppDbContext db, GradingQueue queue, OpenAIClient openAI, IConfiguration config, ILogger<SpeakingController> logger, IWebHostEnvironment env, MembershipService membership, AiBudget budget)
        {
            _budget = budget;
            _env = env;
            _membership = membership;
            _db = db;
            _queue = queue;
            _openAI = openAI;
            _config = config;
            _logger = logger;
        }

        private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        // GET /Speaking
        [AllowAnonymous]
        public async Task<IActionResult> Index()
        {
            var tests = await _db.ExamTests.ListedFor(_db, User.FindFirstValue(ClaimTypes.NameIdentifier))
                .Where(t => t.Skill == ExamSkill.Speaking)
                .Select(t => new TestListItemVm
                {
                    TestId = t.Id,
                    Title = t.Title,
                    Hidden = t.HiddenAt != null,
                    Module = t.Module,
                    TotalMinutes = 14,
                    TotalQuestions = 3,
                    PartCount = 3
                })
                .ToListAsync();
            tests = tests.ByTestNumber(t => t.Title);

            if (User.Identity?.IsAuthenticated == true)
            {
                var testIds = tests.Select(t => t.TestId).ToList();
                var attempts = await _db.TestAttempts
                    // Tam denemede çözülen bölümler burada sayılmaz; onlar tam deneme sayfasında görünür
                    .Where(a => a.UserId == UserId && testIds.Contains(a.ExamTestId) && a.MockExamId == null)
                    .Select(a => new { a.Id, a.ExamTestId, a.Band, a.SubmittedAt })
                    .ToListAsync();

                foreach (var t in tests)
                {
                    var done = attempts.Where(a => a.ExamTestId == t.TestId && a.SubmittedAt != null).ToList();
                    t.AttemptCount = done.Count;
                    t.BestBand = done.Where(a => a.Band != null).Select(a => a.Band).DefaultIfEmpty(null).Max();
                    t.LastAttemptId = done.OrderByDescending(a => a.SubmittedAt).FirstOrDefault()?.Id;
                    // Canlı sınav yarıda bırakılınca devam edilemez; her seferinde yeni sınav başlar
                    t.HasUnfinished = false;
                }

                await _membership.DecorateAsync(UserId, tests);
                tests = tests.WithoutUnusedHidden();
            }

            var vm = new SkillIndexVm
            {
                Skill = ExamSkill.Speaking,
                Kicker = "Bölüm IV",
                Description = "Yapay zekâ sınav görevlisiyle sesli, canlı bir sınav: üç bölüm, yaklaşık 11–14 dakika. " +
                              "Mikrofon ve kulaklık gerekir. Konuşman yazıya dökülür ve IELTS'in dört resmi kriterine göre değerlendirilir:",
                Criteria =
                {
                    ("Fluency and Coherence", "Akıcılık ve Tutarlılık"),
                    ("Lexical Resource", "Kelime Bilgisi"),
                    ("Grammatical Range and Accuracy", "Dil Bilgisi Çeşitliliği ve Doğruluğu"),
                    ("Pronunciation", "Telaffuz")
                },
                Tests = tests
            };
            if (await _budget.IsFullAsync(AiUsageKind.SpeakingSession)) ViewData["AiNotice"] = BudgetFull;
            return View("~/Views/Shared/Exam/Index.cshtml", vm);
        }

        // POST /Speaking/Start/5  -> her seferinde yeni deneme (canlı sınav yarıdan devam ettirilemez)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Start(int id)
        {
            var test = await _db.ExamTests.Include(t => t.Passages)
                .FirstOrDefaultAsync(t => t.Id == id && t.Skill == ExamSkill.Speaking);
            if (test == null || test.Passages.Count == 0 || test.Passages.Any(p => !p.IsApproved))
                return NotFound();

            // Günlük yapay zekâ sınırı doluysa sınav hiç açılmaz; liste sayfası nedenini yazar
            if (await _budget.IsFullAsync(AiUsageKind.SpeakingSession)) return RedirectToAction(nameof(Index));

            using var userLock = await MembershipService.LockAsync(UserId);

            // Görevliye hiç bağlanılmamış, süresi geçmemiş deneme varsa o açılır (sayfayı kapatıp yeniden basmak yeni deneme açmasın)
            var since = DateTime.UtcNow.AddMinutes(-test.TotalMinutes);
            var unused = await _db.TestAttempts
                .Where(a => a.UserId == UserId && a.ExamTestId == id && a.MockExamId == null && a.SubmittedAt == null
                            && a.AbandonedAt == null && a.RealtimeSessions == 0 && a.StartedAt > since)
                .OrderByDescending(a => a.StartedAt)
                .FirstOrDefaultAsync();
            if (unused != null) return RedirectToAction(nameof(Take), new { id = unused.Id });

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

            var attempt = new TestAttempt { UserId = UserId, ExamTestId = id, StartedAt = DateTime.UtcNow, TotalQuestions = 3 };
            _db.TestAttempts.Add(attempt);
            await _db.SaveChangesAsync();

            return RedirectToAction(nameof(Take), new { id = attempt.Id });
        }

        // GET /Speaking/Take/12
        public async Task<IActionResult> Take(int id)
        {
            var attempt = await LoadOpenAttemptAsync(id);
            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt != null) return RedirectToAction(nameof(Result), new { id });

            var passage = await _db.ExamPassages.AsNoTracking().FirstAsync(p => p.ExamTestId == attempt.ExamTestId);

            var def = SpeakingSessionBuilder.ForAttempt(ParseTask(passage.ContentJson), attempt.Id, attempt.ExamTest.Title);
            var script = SpeakingSessionBuilder.Script(def);
            script = script with { Clips = SpeakingClips.Existing(script, SpeakingSessionBuilder.ExaminerFor(attempt.Id, attempt.ExamTest.Title).Kokoro, _env.WebRootPath) };
            MockLink.SetStep(ViewData, attempt, ExamSkill.Speaking);
            return View(new SpeakingTakeVm
            {
                AttemptId = attempt.Id,
                Title = attempt.ExamTest.Title,
                Def = def,
                Script = script,
                MaxSeconds = MaxTestSeconds
            });
        }

        // POST /Speaking/Session/12  -> canlı oturum için kısa ömürlü anahtar (JSON)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Session(int id, CancellationToken ct)
        {
            // Kilit önce: bağlantı sayısı ve haklar aynı anda gelen iki istekte de doğru sayılsın
            using var userLock = await MembershipService.LockAsync(UserId);

            var attempt = await LoadOpenAttemptAsync(id);
            if (attempt == null || attempt.SubmittedAt != null) return NotFound();

            if (attempt.StartedAt.AddMinutes(attempt.ExamTest.TotalMinutes) + GracePeriod < DateTime.UtcNow)
                return BadRequest(new { error = "Bu sınavın süresi doldu. Yeni bir sınav başlat." });

            if (attempt.RealtimeSessions >= MaxSessionsPerAttempt)
                return BadRequest(new { error = "Bu sınav için bağlantı hakkın doldu. Yeni bir sınav başlat." });

            // İlk bağlantıda deneme hak saymaya başlar: hak hâlâ var mı, yeniden kontrol et
            // (aynı anda açılmış ikinci bir deneme ya da süresi dolan plan hakkı aşmasın)
            if (attempt.RealtimeSessions == 0)
            {
                var plan = await _membership.GetAsync(UserId);
                if (attempt.MockExamId == null || plan.Rules.MockCountsPerTest)
                {
                    var access = await _membership.TestAccessAsync(UserId, attempt.ExamTest);
                    if (!access.Allowed)
                        return BadRequest(new { error = access.Reason });
                }
            }

            var passage = await _db.ExamPassages.AsNoTracking().FirstAsync(p => p.ExamTestId == attempt.ExamTestId, ct);
            var session = SpeakingSessionBuilder.Build(ParseTask(passage.ContentJson), _config, attempt.Id, attempt.ExamTest.Title);

            try
            {
                // Anahtar sadece bağlantıyı kurmak için gerekli; 2 dakika yeter
                var secret = await _openAI.CreateRealtimeSecretAsync(session, 120, reconnect: attempt.RealtimeSessions > 0, ct);
                attempt.RealtimeSessions++;
                await _db.SaveChangesAsync(ct);
                return Json(new { value = secret.Value, expiresAt = secret.ExpiresAt });
            }
            catch (AiBudgetException)
            {
                return StatusCode(503, new { error = BudgetFull });
            }
            catch (GradingException ex)
            {
                _logger.LogWarning("Realtime oturumu açılamadı: {Message}", ex.Message);
                return StatusCode(502, new { error = "Sınav görevlisine bağlanılamadı: " + ex.Message });
            }
        }

        // POST /Speaking/Submit/12   form alanları: transcriptJson, durationSeconds, timingJson
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Submit(int id, string? transcriptJson, int durationSeconds, string? timingJson)
        {
            var attempt = await LoadOpenAttemptAsync(id);
            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt != null) return RedirectToAction(nameof(Result), new { id });

            var transcript = CleanTranscript(transcriptJson);
            var timing = CleanTiming(timingJson);

            var sub = new SpeakingSubmission
            {
                TestAttemptId = attempt.Id,
                TranscriptJson = JsonSerializer.Serialize(transcript, JsonOptions),
                TimingJson = timing == null ? null : JsonSerializer.Serialize(timing, JsonOptions),
                DurationSeconds = Math.Clamp(durationSeconds, 0, MaxTestSeconds + 120),
                CandidateWordCount = transcript.Where(e => e.Role == "candidate").Sum(e => WritingController.CountWords(e.Text)),
                Status = GradingStatus.Pending
            };
            _db.SpeakingSubmissions.Add(sub);
            attempt.SubmittedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            _queue.Enqueue(GradingJob.Speaking(sub.Id));

            // Tam denemenin son bölümü: genel sonuç sayfasına geçilir
            if (attempt.MockExamId != null)
                return RedirectToAction("Continue", "Mock", new { id = attempt.MockExamId });

            return RedirectToAction(nameof(Result), new { id });
        }

        // GET /Speaking/Result/12
        public async Task<IActionResult> Result(int id)
        {
            var attempt = await _db.TestAttempts
                .Include(a => a.ExamTest)
                .Include(a => a.SpeakingSubmission)
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId && a.ExamTest.Skill == ExamSkill.Speaking);
            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt == null || attempt.SpeakingSubmission == null) return RedirectToAction(nameof(Take), new { id });

            var s = attempt.SpeakingSubmission;
            ViewData["MockExamId"] = attempt.MockExamId;
            ViewData["AiFull"] = s.Status == GradingStatus.Pending && s.CandidateWordCount >= GradingWorker.MinSpeakingWords
                                 && await _budget.IsFullAsync(AiUsageKind.SpeakingGrading);
            return View(new SpeakingResultVm
            {
                AttemptId = attempt.Id,
                TestId = attempt.ExamTestId,
                Title = attempt.ExamTest.Title,
                SubmittedAt = attempt.SubmittedAt.Value,
                DurationSeconds = s.DurationSeconds,
                CandidateWordCount = s.CandidateWordCount,
                Status = s.Status,
                Band = s.Band,
                Feedback = s.FeedbackJson == null ? null : JsonSerializer.Deserialize<SpeakingFeedback>(s.FeedbackJson, JsonOptions),
                Transcript = JsonSerializer.Deserialize<List<TranscriptEntry>>(s.TranscriptJson, JsonOptions) ?? new(),
                Error = s.Error,
                Timing = s.TimingJson == null ? null : JsonSerializer.Deserialize<SpeakingTiming>(s.TimingJson, JsonOptions)
            });
        }

        // GET /Speaking/Status/12
        [HttpGet]
        public async Task<IActionResult> Status(int id)
        {
            var status = await _db.SpeakingSubmissions
                .Where(s => s.TestAttemptId == id && s.TestAttempt.UserId == UserId)
                .Select(s => (GradingStatus?)s.Status)
                .FirstOrDefaultAsync();
            if (status == null) return NotFound();
            return Json(new { done = status != GradingStatus.Pending });
        }

        // POST /Speaking/Retry/12
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Retry(int id)
        {
            var sub = await _db.SpeakingSubmissions
                .FirstOrDefaultAsync(s => s.TestAttemptId == id && s.TestAttempt.UserId == UserId && s.Status == GradingStatus.Failed);
            if (sub != null)
            {
                sub.Status = GradingStatus.Pending;
                sub.GradingTries = 0;
                sub.Error = null;
                await _db.SaveChangesAsync();
                _queue.Enqueue(GradingJob.Speaking(sub.Id));
            }
            return RedirectToAction(nameof(Result), new { id });
        }

        // GET /Speaking/ClipTexts  (yalnızca geliştirmede) -> seslendirilecek bütün görevli cümleleri.
        // tools/tts/generate_speaking.py bunu okuyup eksik ses dosyalarını üretir.
        [AllowAnonymous]
        [HttpGet]
        public async Task<IActionResult> ClipTexts()
        {
            if (!_env.IsDevelopment()) return NotFound();
            var passages = await _db.ExamPassages.AsNoTracking()
                .Where(p => p.ExamTest.Skill == ExamSkill.Speaking)
                .Select(p => new { p.ExamTest.Title, p.ContentJson })
                .ToListAsync();

            var clips = new List<object>();
            var seen = new HashSet<string>();
            foreach (var p in passages)
            {
                var task = ParseTask(p.ContentJson);
                foreach (var ex in SpeakingSessionBuilder.ExaminersFor(p.Title))
                {
                    var script = SpeakingSessionBuilder.Script(task with { ExaminerName = ex.Name });
                    foreach (var text in SpeakingSessionBuilder.Segments(script).Select(t => t.Trim()))
                    {
                        var path = SpeakingClips.RelativePath(ex.Kokoro, text);
                        if (seen.Add(path)) clips.Add(new { test = p.Title, voice = ex.Kokoro, lang = ex.Lang, text, path });
                    }
                }
            }
            return Json(clips);
        }

        private Task<TestAttempt?> LoadOpenAttemptAsync(int id) =>
            _db.TestAttempts.Include(a => a.ExamTest)
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId && a.ExamTest.Skill == ExamSkill.Speaking);

        private static SpeakingTaskDef ParseTask(string json)
            => JsonSerializer.Deserialize<SpeakingTaskDef>(json, JsonOptions)
               ?? throw new InvalidDataException("Speaking testi okunamadı.");

        // Tarayıcıdan gelen cevap sürelerini doğrula ve sınırla
        private static SpeakingTiming? CleanTiming(string? json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 20_000) return null;
            try
            {
                var t = JsonSerializer.Deserialize<SpeakingTiming>(json, JsonOptions);
                if (t == null) return null;
                return new SpeakingTiming(
                    (t.Answers ?? new()).Where(a => a.Part is 1 or 3).Take(30)
                        .Select(a => a with { Seconds = Math.Clamp(a.Seconds, 0, SpeakingSessionBuilder.Part3AnswerCap), Pauses = Math.Clamp(a.Pauses, 0, 30) }).ToList(),
                    t.Part2TalkSeconds is int talk ? Math.Clamp(talk, 0, 120) : null,
                    t.Part2FollowUp,
                    t.Part2FollowUpSeconds is int f ? Math.Clamp(f, 0, 130) : null,
                    Math.Clamp(t.Part2Pauses, 0, 60),
                    t.Usage);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // Tarayıcıdan gelen dökümü doğrula ve sınırla (bozuk veya aşırı büyük veri kaydedilmesin)
        private static List<TranscriptEntry> CleanTranscript(string? json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 200_000) return new();
            try
            {
                var items = JsonSerializer.Deserialize<List<TranscriptEntry>>(json, JsonOptions) ?? new();
                return SpeakingLength.DropTrailingFragments(items
                    .Where(e => (e.Role == "examiner" || e.Role == "candidate") && !string.IsNullOrWhiteSpace(e.Text))
                    .Take(400)
                    .Select(e => new TranscriptEntry(e.Role, Math.Clamp(e.Part, 1, 3), e.Text.Trim().Length > 4000 ? e.Text.Trim()[..4000] : e.Text.Trim()))
                    .ToList());
            }
            catch (JsonException)
            {
                return new();
            }
        }
    }
}
