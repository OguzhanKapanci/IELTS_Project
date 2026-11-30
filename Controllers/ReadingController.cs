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
    [Authorize] // Test çözmek için giriş gerekli
    public class ReadingController : Controller
    {
        // Süre bittikten sonra cevapların gönderilmesi için tanınan ek süre (sayfa yavaşsa vs.)
        private static readonly TimeSpan GracePeriod = TimeSpan.FromMinutes(2);

        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

        private readonly AppDbContext _db;

        public ReadingController(AppDbContext db)
        {
            _db = db;
        }

        private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        // GET /Reading
        [AllowAnonymous] // Listeyi herkes görebilir
        public async Task<IActionResult> Index()
        {
            // Sadece tüm passage'ları onaylanmış Reading testleri
            var tests = await _db.ExamTests
                .Where(t => t.Skill == ExamSkill.Reading
                            && t.Passages.Any()
                            && t.Passages.All(p => p.IsApproved))
                .OrderBy(t => t.Title)
                .Select(t => new ReadingListItemVm
                {
                    TestId = t.Id,
                    Title = t.Title,
                    Module = t.Module,
                    TotalMinutes = t.TotalMinutes,
                    TotalQuestions = t.TotalQuestions,
                    PassageCount = t.Passages.Count
                })
                .ToListAsync();

            if (User.Identity?.IsAuthenticated == true)
            {
                var testIds = tests.Select(t => t.TestId).ToList();
                var attempts = await _db.TestAttempts
                    .Where(a => a.UserId == UserId && testIds.Contains(a.ExamTestId))
                    .Select(a => new { a.Id, a.ExamTestId, a.Score, a.TotalQuestions, a.SubmittedAt, a.StartedAt })
                    .ToListAsync();

                foreach (var t in tests)
                {
                    var mine = attempts.Where(a => a.ExamTestId == t.TestId).ToList();
                    var done = mine.Where(a => a.SubmittedAt != null).ToList();

                    t.AttemptCount = done.Count;
                    t.BestBand = done.Count == 0 ? null : done.Max(a => ReadingScoring.ToBand(a.Score ?? 0, a.TotalQuestions));
                    t.LastAttemptId = done.OrderByDescending(a => a.SubmittedAt).FirstOrDefault()?.Id;
                    t.HasUnfinished = mine.Any(a => a.SubmittedAt == null
                        && a.StartedAt.AddMinutes(t.TotalMinutes) + GracePeriod > DateTime.UtcNow);
                }
            }

            return View(tests);
        }

        // POST /Reading/Start/5  -> yeni deneme başlatır (yarım kalan varsa onu açar)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Start(int id)
        {
            var test = await _db.ExamTests
                .Include(t => t.Passages)
                .FirstOrDefaultAsync(t => t.Id == id && t.Skill == ExamSkill.Reading);

            if (test == null || test.Passages.Count == 0 || test.Passages.Any(p => !p.IsApproved))
                return NotFound();

            var unfinished = await _db.TestAttempts
                .Where(a => a.UserId == UserId && a.ExamTestId == id && a.SubmittedAt == null)
                .OrderByDescending(a => a.StartedAt)
                .FirstOrDefaultAsync();

            if (unfinished != null && unfinished.StartedAt.AddMinutes(test.TotalMinutes) + GracePeriod > DateTime.UtcNow)
                return RedirectToAction(nameof(Take), new { id = unfinished.Id });

            var questionCount = await _db.Questions.CountAsync(q => q.QuestionGroup.ExamPassage.ExamTestId == id);

            var attempt = new TestAttempt
            {
                UserId = UserId,
                ExamTestId = id,
                StartedAt = DateTime.UtcNow,
                TotalQuestions = questionCount
            };
            _db.TestAttempts.Add(attempt);
            await _db.SaveChangesAsync();

            return RedirectToAction(nameof(Take), new { id = attempt.Id });
        }

        // GET /Reading/Take/12  -> çözme ekranı
        public async Task<IActionResult> Take(int id)
        {
            var attempt = await _db.TestAttempts
                .Include(a => a.ExamTest)
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId);

            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt != null) return RedirectToAction(nameof(Result), new { id });

            var passages = await _db.ExamPassages
                .Where(p => p.ExamTestId == attempt.ExamTestId)
                .Include(p => p.QuestionGroups).ThenInclude(g => g.Questions)
                .OrderBy(p => p.Order)
                .AsNoTracking()
                .ToListAsync();

            var endsAt = attempt.StartedAt.AddMinutes(attempt.ExamTest.TotalMinutes);
            var remaining = (int)Math.Max(0, (endsAt - DateTime.UtcNow).TotalSeconds);

            var vm = new ReadingTakeVm
            {
                AttemptId = attempt.Id,
                Title = attempt.ExamTest.Title,
                RemainingSeconds = remaining,
                TotalQuestions = attempt.TotalQuestions,
                Passages = passages.Select(p => new PassageVm
                {
                    Order = p.Order,
                    Title = p.Title,
                    Paragraphs = ParseParagraphs(p.ContentJson),
                    Groups = p.QuestionGroups.OrderBy(g => g.Order).Select(g => new GroupVm
                    {
                        Type = g.Type,
                        StartNumber = g.StartNumber,
                        EndNumber = g.EndNumber,
                        Instructions = g.Instructions,
                        WordLimit = g.WordLimit,
                        Options = string.IsNullOrEmpty(g.OptionsJson)
                            ? new List<string>()
                            : JsonSerializer.Deserialize<List<string>>(g.OptionsJson) ?? new List<string>(),
                        Questions = g.Questions.OrderBy(q => q.Number)
                            .Select(q => new QuestionVm(q.Id, q.Number, q.Text)) // cevap anahtarı gönderilmiyor
                            .ToList()
                    }).ToList()
                }).ToList()
            };

            return View(vm);
        }

        // POST /Reading/Submit/12  -> cevapları puanlar
        // Form alanları "answers[soruId]" adında gelir, ASP.NET bunları sözlüğe çevirir.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Submit(int id, Dictionary<int, string?> answers)
        {
            var attempt = await _db.TestAttempts
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId);

            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt != null) return RedirectToAction(nameof(Result), new { id });

            var questions = await _db.Questions
                .Where(q => q.QuestionGroup.ExamPassage.ExamTestId == attempt.ExamTestId)
                .ToListAsync();

            var score = 0;
            foreach (var q in questions)
            {
                answers.TryGetValue(q.Id, out var given);
                given = given?.Trim();
                if (given?.Length > 500) given = given[..500];

                var correct = ReadingScoring.IsCorrect(given, q.Answer, q.AcceptedAnswersJson);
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
            await _db.SaveChangesAsync();

            return RedirectToAction(nameof(Result), new { id });
        }

        // GET /Reading/Result/12
        public async Task<IActionResult> Result(int id)
        {
            var attempt = await _db.TestAttempts
                .Include(a => a.ExamTest)
                .Include(a => a.Answers)
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId);

            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt == null) return RedirectToAction(nameof(Take), new { id });

            var passages = await _db.ExamPassages
                .Where(p => p.ExamTestId == attempt.ExamTestId)
                .Include(p => p.QuestionGroups).ThenInclude(g => g.Questions)
                .OrderBy(p => p.Order)
                .AsNoTracking()
                .ToListAsync();

            var byQuestion = attempt.Answers.ToDictionary(a => a.QuestionId);

            var vm = new ReadingResultVm
            {
                AttemptId = attempt.Id,
                TestId = attempt.ExamTestId,
                Title = attempt.ExamTest.Title,
                Score = attempt.Score ?? 0,
                TotalQuestions = attempt.TotalQuestions,
                Band = ReadingScoring.ToBand(attempt.Score ?? 0, attempt.TotalQuestions),
                Duration = attempt.SubmittedAt - attempt.StartedAt,
                SubmittedAt = attempt.SubmittedAt.Value,
                Parts = passages.Select(p => new ResultPartVm
                {
                    Order = p.Order,
                    Title = p.Title,
                    Rows = p.QuestionGroups
                        .SelectMany(g => g.Questions)
                        .OrderBy(q => q.Number)
                        .Select(q =>
                        {
                            byQuestion.TryGetValue(q.Id, out var a);
                            return new ResultRowVm(q.Number, q.Text, a?.UserAnswer, q.Answer, a?.IsCorrect ?? false);
                        })
                        .ToList()
                }).ToList()
            };

            return View(vm);
        }

        private static List<ParagraphVm> ParseParagraphs(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<List<ParagraphVm>>(json, JsonOptions) ?? new();
            }
            catch (JsonException)
            {
                return new();
            }
        }
    }
}
