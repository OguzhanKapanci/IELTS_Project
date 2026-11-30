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
    // Reading ve Listening'in ortak akışı: liste -> başlat -> çöz -> gönder -> sonuç.
    // Alt sınıflar sadece hangi beceri olduğunu ve sayfa metinlerini söyler.
    // Çözme ekranı (Take) her beceri için farklıdır: Views/Reading/Take.cshtml, Views/Listening/Take.cshtml
    [Authorize] // Test çözmek için giriş gerekli
    public abstract class ExamControllerBase : Controller
    {
        // Süre bittikten sonra cevapların gönderilmesi için tanınan ek süre (sayfa yavaşsa vs.)
        private static readonly TimeSpan GracePeriod = TimeSpan.FromMinutes(2);

        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

        protected readonly AppDbContext Db;

        protected ExamControllerBase(AppDbContext db)
        {
            Db = db;
        }

        protected abstract ExamSkill Skill { get; }
        protected abstract string Kicker { get; }
        protected abstract string Description { get; }

        private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        // GET /Reading, /Listening
        [AllowAnonymous] // Listeyi herkes görebilir
        public async Task<IActionResult> Index()
        {
            // Sadece tüm bölümleri onaylanmış testler
            var tests = await Db.ExamTests
                .Where(t => t.Skill == Skill
                            && t.Passages.Any()
                            && t.Passages.All(p => p.IsApproved))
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
                var attempts = await Db.TestAttempts
                    .Where(a => a.UserId == UserId && testIds.Contains(a.ExamTestId))
                    .Select(a => new { a.Id, a.ExamTestId, a.Score, a.TotalQuestions, a.SubmittedAt, a.StartedAt })
                    .ToListAsync();

                foreach (var t in tests)
                {
                    var mine = attempts.Where(a => a.ExamTestId == t.TestId).ToList();
                    var done = mine.Where(a => a.SubmittedAt != null).ToList();

                    t.AttemptCount = done.Count;
                    t.BestBand = done.Count == 0 ? null : done.Max(a => BandScoring.ToBand(Skill, a.Score ?? 0, a.TotalQuestions));
                    t.LastAttemptId = done.OrderByDescending(a => a.SubmittedAt).FirstOrDefault()?.Id;
                    t.HasUnfinished = mine.Any(a => a.SubmittedAt == null
                        && a.StartedAt.AddMinutes(t.TotalMinutes) + GracePeriod > DateTime.UtcNow);
                }
            }

            var vm = new SkillIndexVm { Skill = Skill, Kicker = Kicker, Description = Description, Tests = tests };
            return View("~/Views/Shared/Exam/Index.cshtml", vm);
        }

        // POST /{beceri}/Start/5  -> yeni deneme başlatır (yarım kalan varsa onu açar)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Start(int id)
        {
            var test = await Db.ExamTests
                .Include(t => t.Passages)
                .FirstOrDefaultAsync(t => t.Id == id && t.Skill == Skill);

            if (test == null || test.Passages.Count == 0 || test.Passages.Any(p => !p.IsApproved))
                return NotFound();

            var unfinished = await Db.TestAttempts
                .Where(a => a.UserId == UserId && a.ExamTestId == id && a.SubmittedAt == null)
                .OrderByDescending(a => a.StartedAt)
                .FirstOrDefaultAsync();

            if (unfinished != null && unfinished.StartedAt.AddMinutes(test.TotalMinutes) + GracePeriod > DateTime.UtcNow)
                return RedirectToAction(nameof(Take), new { id = unfinished.Id });

            var questionCount = await Db.Questions.CountAsync(q => q.QuestionGroup.ExamPassage.ExamTestId == id);

            var attempt = new TestAttempt
            {
                UserId = UserId,
                ExamTestId = id,
                StartedAt = DateTime.UtcNow,
                TotalQuestions = questionCount
            };
            Db.TestAttempts.Add(attempt);
            await Db.SaveChangesAsync();

            return RedirectToAction(nameof(Take), new { id = attempt.Id });
        }

        // GET /{beceri}/Take/12  -> çözme ekranı
        public async Task<IActionResult> Take(int id)
        {
            var attempt = await Db.TestAttempts
                .Include(a => a.ExamTest)
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId && a.ExamTest.Skill == Skill);

            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt != null) return RedirectToAction(nameof(Result), new { id });

            var passages = await Db.ExamPassages
                .Where(p => p.ExamTestId == attempt.ExamTestId)
                .Include(p => p.QuestionGroups).ThenInclude(g => g.Questions)
                .OrderBy(p => p.Order)
                .AsNoTracking()
                .ToListAsync();

            var endsAt = attempt.StartedAt.AddMinutes(attempt.ExamTest.TotalMinutes);
            var remaining = (int)Math.Max(0, (endsAt - DateTime.UtcNow).TotalSeconds);

            var vm = new TakeVm
            {
                AttemptId = attempt.Id,
                Title = attempt.ExamTest.Title,
                RemainingSeconds = remaining,
                TotalQuestions = attempt.TotalQuestions,
                Passages = passages.Select(p => new PassageVm
                {
                    Order = p.Order,
                    Title = p.Title,
                    AudioPath = p.AudioPath,
                    // Listening'de ContentJson transcript'tir; çözme ekranına asla gönderilmez
                    Paragraphs = Skill == ExamSkill.Reading ? Parse<List<ParagraphVm>>(p.ContentJson) ?? new() : new(),
                    Groups = p.QuestionGroups.OrderBy(g => g.Order).Select(g => new GroupVm
                    {
                        Type = g.Type,
                        StartNumber = g.StartNumber,
                        EndNumber = g.EndNumber,
                        Instructions = g.Instructions,
                        WordLimit = g.WordLimit,
                        Options = Parse<List<string>>(g.OptionsJson) ?? new(),
                        OptionList = Parse<List<OptionVm>>(g.OptionListJson) ?? new(),
                        Questions = g.Questions.OrderBy(q => q.Number)
                            .Select(q => new QuestionVm(q.Id, q.Number, q.Text, Parse<List<OptionVm>>(q.OptionsJson)))
                            .ToList() // cevap anahtarı gönderilmiyor
                    }).ToList()
                }).ToList()
            };

            return View(vm);
        }

        // POST /{beceri}/Submit/12  -> cevapları puanlar
        // Form alanları "answers[soruId]" adında gelir, ASP.NET bunları sözlüğe çevirir.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Submit(int id, Dictionary<int, string?> answers)
        {
            var attempt = await Db.TestAttempts
                .Include(a => a.ExamTest)
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId && a.ExamTest.Skill == Skill);

            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt != null) return RedirectToAction(nameof(Result), new { id });

            var questions = await Db.Questions
                .Where(q => q.QuestionGroup.ExamPassage.ExamTestId == attempt.ExamTestId)
                .ToListAsync();

            var score = 0;
            foreach (var q in questions)
            {
                answers.TryGetValue(q.Id, out var given);
                given = given?.Trim();
                if (given?.Length > 500) given = given[..500];

                var correct = BandScoring.IsCorrect(given, q.Answer, q.AcceptedAnswersJson);
                if (correct) score++;

                attempt.Answers.Add(new AttemptAnswer
                {
                    QuestionId = q.Id,
                    UserAnswer = string.IsNullOrEmpty(given) ? null : given,
                    IsCorrect = correct
                });
            }

            attempt.Score = score;
            attempt.TotalQuestions = questions.Count;
            attempt.SubmittedAt = DateTime.UtcNow;
            await Db.SaveChangesAsync();

            return RedirectToAction(nameof(Result), new { id });
        }

        // GET /{beceri}/Result/12
        public async Task<IActionResult> Result(int id)
        {
            var attempt = await Db.TestAttempts
                .Include(a => a.ExamTest)
                .Include(a => a.Answers)
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId && a.ExamTest.Skill == Skill);

            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt == null) return RedirectToAction(nameof(Take), new { id });

            var passages = await Db.ExamPassages
                .Where(p => p.ExamTestId == attempt.ExamTestId)
                .Include(p => p.QuestionGroups).ThenInclude(g => g.Questions)
                .OrderBy(p => p.Order)
                .AsNoTracking()
                .ToListAsync();

            var byQuestion = attempt.Answers.ToDictionary(a => a.QuestionId);

            var vm = new ResultVm
            {
                Skill = Skill,
                AttemptId = attempt.Id,
                TestId = attempt.ExamTestId,
                Title = attempt.ExamTest.Title,
                Score = attempt.Score ?? 0,
                TotalQuestions = attempt.TotalQuestions,
                Band = BandScoring.ToBand(Skill, attempt.Score ?? 0, attempt.TotalQuestions),
                Duration = attempt.SubmittedAt - attempt.StartedAt,
                SubmittedAt = attempt.SubmittedAt.Value,
                Parts = passages.Select(p => new ResultPartVm
                {
                    Order = p.Order,
                    Title = p.Title,
                    Transcript = Skill == ExamSkill.Listening ? Parse<List<TranscriptLineVm>>(p.ContentJson) ?? new() : new(),
                    Rows = p.QuestionGroups
                        .SelectMany(g => g.Questions)
                        .OrderBy(q => q.Number)
                        .Select(q =>
                        {
                            byQuestion.TryGetValue(q.Id, out var a);
                            return new ResultRowVm(q.Number, q.Text, a?.UserAnswer, CorrectAnswerText(q), a?.IsCorrect ?? false);
                        })
                        .ToList()
                }).ToList()
            };

            return View("~/Views/Shared/Exam/Result.cshtml", vm);
        }

        // Çoktan seçmeli soruda "B" yerine "B — a railway yard." göster
        private static string CorrectAnswerText(Question q)
        {
            var options = Parse<List<OptionVm>>(q.OptionsJson);
            var match = options?.FirstOrDefault(o => string.Equals(o.Key, q.Answer, StringComparison.OrdinalIgnoreCase));
            return match == null ? q.Answer : $"{match.Key} — {match.Text}";
        }

        private static T? Parse<T>(string? json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JsonSerializer.Deserialize<T>(json, JsonOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
