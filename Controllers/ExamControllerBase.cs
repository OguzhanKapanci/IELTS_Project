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

        private MembershipService Membership => HttpContext.RequestServices.GetRequiredService<MembershipService>();

        // GET /Reading, /Listening
        [AllowAnonymous] // Listeyi herkes görebilir
        public async Task<IActionResult> Index()
        {
            // Sadece tüm bölümleri onaylanmış testler
            var tests = await Db.ExamTests.ListedFor(Db, User.FindFirstValue(ClaimTypes.NameIdentifier))
                .Where(t => t.Skill == Skill)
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
                var attempts = await Db.TestAttempts
                    // Tam denemede çözülen bölümler burada sayılmaz; onlar tam deneme sayfasında görünür
                    .Where(a => a.UserId == UserId && testIds.Contains(a.ExamTestId) && a.MockExamId == null)
                    .ToListAsync();

                foreach (var t in tests)
                {
                    var mine = attempts.Where(a => a.ExamTestId == t.TestId).ToList();
                    var done = mine.Where(a => a.SubmittedAt != null).ToList();

                    t.AttemptCount = done.Count;
                    t.BestBand = done.Count == 0 ? null : done.Max(a => BandScoring.ToBand(Skill, a.Score ?? 0, a.TotalQuestions));
                    t.LastAttemptId = done.OrderByDescending(a => a.SubmittedAt).FirstOrDefault()?.Id;
                    t.HasUnfinished = mine.Any(a => a.MockExamId == null && ExamClock.IsResumable(a, t.TotalMinutes, Skill));
                }

                await Membership.DecorateAsync(UserId, tests);
                tests = tests.WithoutUnusedHidden();
            }

            var vm = new SkillIndexVm { Skill = Skill, Kicker = Kicker, Description = Description, Tests = tests };
            return View("~/Views/Shared/Exam/Index.cshtml", vm);
        }

        // POST /{beceri}/Start/5  -> yarım kalan varsa onu açar ("Kaldığın yerden devam et"),
        // fresh=true ise yarım kalanı bırakıp yeni deneme başlatır ("Baştan başla")
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Start(int id, bool fresh = false)
        {
            var test = await Db.ExamTests
                .Include(t => t.Passages)
                .FirstOrDefaultAsync(t => t.Id == id && t.Skill == Skill);

            if (test == null || test.Passages.Count == 0 || test.Passages.Any(p => !p.IsApproved))
                return NotFound();

            // Aynı kullanıcının iki başlatma isteği hakları aynı anda sayamasın
            using var userLock = await MembershipService.LockAsync(UserId);

            var unfinished = await Db.TestAttempts
                .Where(a => a.UserId == UserId && a.ExamTestId == id && a.SubmittedAt == null
                            && a.AbandonedAt == null && a.MockExamId == null)
                .OrderByDescending(a => a.StartedAt)
                .ToListAsync();

            // Yarım kalana devam etmek hak kullanmaz
            if (!fresh)
            {
                var resume = unfinished.FirstOrDefault(a => ExamClock.IsResumable(a, test.TotalMinutes, Skill));
                if (resume != null) return RedirectToAction(nameof(Take), new { id = resume.Id });
            }

            // Yeni deneme (baştan başlamak dahil) planın hakkından düşer
            if (test.HiddenAt != null)
            {
                TempData["TestNotice"] = PublishedTests.HiddenText;
                return RedirectToAction(nameof(Index));
            }

            var access = await Membership.TestAccessAsync(UserId, test);
            if (!access.Allowed)
            {
                TempData["PlanError"] = access.Reason;
                return RedirectToAction(nameof(Index));
            }

            if (fresh)
            {
                foreach (var a in unfinished) a.AbandonedAt = DateTime.UtcNow;
            }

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
            if (attempt.AbandonedAt != null) return RedirectToAction(nameof(Index));

            // Süre sayfa açıkken işler: kapalı kaldığı süre sayılmasın
            ExamClock.PageOpened(attempt);
            await Db.SaveChangesAsync();

            var passages = await Db.ExamPassages
                .Where(p => p.ExamTestId == attempt.ExamTestId)
                .Include(p => p.QuestionGroups).ThenInclude(g => g.Questions)
                .OrderBy(p => p.Order)
                .AsNoTracking()
                .ToListAsync();

            var remaining = ExamClock.Remaining(attempt, attempt.ExamTest.TotalMinutes);

            MockLink.SetStep(ViewData, attempt, Skill);

            var vm = new TakeVm
            {
                AttemptId = attempt.Id,
                Title = attempt.ExamTest.Title,
                RemainingSeconds = remaining,
                DraftJson = attempt.DraftJson,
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
                        Layout = Parse<GroupLayoutVm>(g.LayoutJson),
                        Questions = g.Questions.OrderBy(q => q.Number)
                            .Select(q => new QuestionVm(q.Id, q.Number, q.Text, Parse<List<OptionVm>>(q.OptionsJson)))
                            .ToList() // cevap anahtarı gönderilmiyor
                    }).ToList()
                }).ToList()
            };

            return View(vm);
        }

        // POST /{beceri}/Save/12  -> tarayıcı birkaç saniyede bir cevap taslağını ve geçen süreyi gönderir
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(int id, string? draft, int elapsed)
        {
            var attempt = await Db.TestAttempts
                .Include(a => a.ExamTest)
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId && a.ExamTest.Skill == Skill);

            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt != null || attempt.AbandonedAt != null) return Conflict();

            ExamClock.AddActiveTime(attempt, elapsed);
            if (draft != null && draft.Length <= ExamClock.MaxDraftLength) attempt.DraftJson = draft;
            await Db.SaveChangesAsync();

            return Json(new { remaining = ExamClock.Remaining(attempt, attempt.ExamTest.TotalMinutes) });
        }

        // POST /{beceri}/Submit/12  -> cevapları puanlar
        // Form alanları "answers[soruId]" adında gelir, ASP.NET bunları sözlüğe çevirir.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Submit(int id, Dictionary<int, string?> answers, int elapsed)
        {
            var attempt = await Db.TestAttempts
                .Include(a => a.ExamTest)
                .FirstOrDefaultAsync(a => a.Id == id && a.UserId == UserId && a.ExamTest.Skill == Skill);

            if (attempt == null) return NotFound();
            if (attempt.SubmittedAt != null) return RedirectToAction(nameof(Result), new { id });
            if (attempt.AbandonedAt != null) return RedirectToAction(nameof(Index));

            ExamClock.AddActiveTime(attempt, elapsed);
            attempt.DraftJson = null;
            answers ??= new(); // hiç cevap alanı gelmezse (ör. boş kâğıt) ASP.NET sözlüğü oluşturmaz

            var questions = await Db.Questions
                .Include(q => q.QuestionGroup)
                .Where(q => q.QuestionGroup.ExamPassage.ExamTestId == attempt.ExamTestId)
                .ToListAsync();

            var score = 0;
            foreach (var group in questions.GroupBy(q => q.QuestionGroupId))
            {
                var groupQuestions = group.OrderBy(q => q.Number).ToList();
                var givens = groupQuestions.Select(q =>
                {
                    var given = answers.GetValueOrDefault(q.Id)?.Trim();
                    if (given?.Length > 500) given = given[..500];
                    return string.IsNullOrEmpty(given) ? null : given;
                }).ToList();
                var marks = BandScoring.MarkGroup(groupQuestions[0].QuestionGroup.Type, groupQuestions, givens);

                for (var i = 0; i < groupQuestions.Count; i++)
                {
                    if (marks[i]) score++;
                    attempt.Answers.Add(new AttemptAnswer
                    {
                        QuestionId = groupQuestions[i].Id,
                        UserAnswer = givens[i],
                        IsCorrect = marks[i]
                    });
                }
            }

            attempt.Score = score;
            attempt.TotalQuestions = questions.Count;
            attempt.SubmittedAt = DateTime.UtcNow;
            await Db.SaveChangesAsync();

            // Tam denemenin parçasıysa puan gösterilmeden sıradaki bölüme geçilir
            if (attempt.MockExamId != null)
                return RedirectToAction("Continue", "Mock", new { id = attempt.MockExamId });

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
            ViewData["MockExamId"] = attempt.MockExamId;

            var vm = new ResultVm
            {
                Skill = Skill,
                AttemptId = attempt.Id,
                TestId = attempt.ExamTestId,
                Title = attempt.ExamTest.Title,
                Score = attempt.Score ?? 0,
                TotalQuestions = attempt.TotalQuestions,
                Band = BandScoring.ToBand(Skill, attempt.Score ?? 0, attempt.TotalQuestions),
                Duration = ExamClock.Duration(attempt),
                SubmittedAt = attempt.SubmittedAt.Value,
                Parts = passages.Select(p => new ResultPartVm
                {
                    Order = p.Order,
                    Title = p.Title,
                    Revised = p.QuestionsRevisedAt > attempt.SubmittedAt,
                    Transcript = Skill == ExamSkill.Listening ? Parse<List<TranscriptLineVm>>(p.ContentJson) ?? new() : new(),
                    Evidence = Skill == ExamSkill.Reading ? BuildEvidence(p.ContentJson) : new(),
                    Rows = p.QuestionGroups
                        .SelectMany(g => g.Questions.Select(q => (Group: g, Question: q)))
                        .OrderBy(x => x.Question.Number)
                        .Select(x =>
                        {
                            byQuestion.TryGetValue(x.Question.Id, out var a);
                            var correctText = x.Group.Type == QuestionType.ChooseMultiple
                                ? string.Join(", ", x.Group.Questions.Select(n => n.Answer).OrderBy(n => n)) + " (sıra önemsiz)"
                                : CorrectAnswerText(x.Question);
                            return new ResultRowVm(x.Question.Number, x.Question.Text, a?.UserAnswer, correctText, a?.IsCorrect ?? false,
                                // Cevap sonradan düzeltildi ama bu kişinin puanı düşürülmedi
                                KeptPoint: a?.IsCorrect == true && !(x.Group.Type == QuestionType.ChooseMultiple
                                    ? x.Group.Questions.Any(n => string.Equals(n.Answer, a.UserAnswer, StringComparison.OrdinalIgnoreCase))
                                    : BandScoring.IsCorrect(a.UserAnswer, x.Question.Answer, x.Question.AcceptedAnswersJson)));
                        })
                        .ToList()
                }).ToList()
            };

            return View("~/Views/Shared/Exam/Result.cshtml", vm);
        }

        // Metni, cevapların geçtiği cümlelerden böler. Hiç işaret yoksa boş liste (kutu gösterilmez).
        private static List<EvidenceParagraphVm> BuildEvidence(string contentJson)
        {
            var paragraphs = Parse<List<MarkedParagraphDto>>(contentJson) ?? new();
            if (!paragraphs.Any(p => p.Answers is { Count: > 0 })) return new();

            return paragraphs.Select(p =>
            {
                var marks = (p.Answers ?? new())
                    .Where(a => a.S != null)
                    .Select(a => (Start: p.Text.IndexOf(a.S!, StringComparison.Ordinal), Mark: a))
                    .Where(x => x.Start >= 0)
                    .OrderBy(x => x.Start);

                var pieces = new List<EvidencePieceVm>();
                var pos = 0;
                foreach (var (start, mark) in marks)
                {
                    if (start < pos) continue;
                    if (start > pos) pieces.Add(new(p.Text[pos..start], new()));
                    pieces.Add(new(mark.S!, mark.Q));
                    pos = start + mark.S!.Length;
                }
                if (pos < p.Text.Length) pieces.Add(new(p.Text[pos..], new()));

                var whole = (p.Answers ?? new()).Where(a => a.S == null).SelectMany(a => a.Q).ToList();
                return new EvidenceParagraphVm(p.Label ?? "", whole, pieces);
            }).ToList();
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
