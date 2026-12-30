using System.Globalization;
using System.Text;
using System.Text.Json;
using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // İlerleme panelinin verisi: bölüm bandları, soru türü başarıları, kriter ortalamaları, son denemeler.
    // Aynı veri yapay zekâ çalışma planına da özet olarak verilir (PlanInput).
    public class ProgressService
    {
        // Çalışma planı kuralları (yapay zekâ masrafı kontrol altında kalsın):
        //  - üyelik planının hakkı: ücretsizde yok, 10'lu pakette haftada 1, 20'lide 2, 30'luda 3
        //  - ilk plan: dört bölümün her birinden en az bir test
        //  - sonraki planlar: son plandan bu yana en az bir yeni test

        // Soru türü yüzdeleri her bölümün kendi son 5 testinden (eski sonuçlar gelişimi gizlemesin).
        // Nadir türlerde (harita, akış şeması…) bu testlerde 10'dan az soru varsa, o türün çıktığı testlerde
        // 10 soru dolana kadar geriye gidilir; böylece seyrek çıkan tür panelden kaybolmaz.
        private const int RecentAttemptsPerSkill = 5;
        private const int EnoughQuestionsPerType = 10;
        private const int RecentGraded = 6;             // kriter ortalamaları son değerlendirmelerden

        private static readonly ExamSkill[] Skills = { ExamSkill.Listening, ExamSkill.Reading, ExamSkill.Writing, ExamSkill.Speaking };
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string SerializePlan(StudyPlanContent plan) => JsonSerializer.Serialize(plan, JsonOptions);

        private readonly AppDbContext _db;
        private readonly MembershipService _membership;

        public ProgressService(AppDbContext db, MembershipService membership)
        {
            _db = db;
            _membership = membership;
        }

        public async Task<ProgressVm> BuildAsync(string userId)
        {
            var user = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == userId);

            var attempts = await _db.TestAttempts
                .Where(a => a.UserId == userId && a.SubmittedAt != null)
                .OrderBy(a => a.SubmittedAt)
                .Select(a => new
                {
                    a.Id, a.SubmittedAt, a.Score, a.TotalQuestions, a.Band, a.MockExamId,
                    a.ExamTest.Skill, a.ExamTest.Title,
                    WritingPending = a.WritingSubmissions.Any(w => w.Status == GradingStatus.Pending),
                    SpeakingPending = a.SpeakingSubmission != null && a.SpeakingSubmission.Status == GradingStatus.Pending
                })
                .AsNoTracking()
                .ToListAsync();

            var vm = new ProgressVm { TargetBand = user.TargetBand, SubmittedCount = attempts.Count };

            // Her denemenin bandı: Reading/Listening doğru sayısından, Writing/Speaking yapay zekâ puanından
            foreach (var skill in Skills)
            {
                var points = attempts.Where(a => a.Skill == skill)
                    .Select(a => (Attempt: a, Band: a.Skill is ExamSkill.Listening or ExamSkill.Reading
                        ? BandScoring.ToBand(skill, a.Score ?? 0, a.TotalQuestions)
                        : a.Band))
                    .Where(x => x.Band != null)
                    .Select(x => new SkillPointVm(x.Band!.Value, x.Attempt.Title, x.Attempt.SubmittedAt!.Value, x.Attempt.Id))
                    .ToList();
                var bands = points.Select(p => p.Band).ToList();

                vm.Skills.Add(new SkillProgressVm
                {
                    Skill = skill,
                    Count = attempts.Count(a => a.Skill == skill),
                    Latest = bands.Count > 0 ? bands[^1] : null,
                    Best = bands.Count > 0 ? bands.Max() : null,
                    History = bands.TakeLast(10).ToList(),
                    Points = points.TakeLast(5).ToList()
                });
            }

            if (vm.Skills.All(s => s.Latest != null))
                vm.EstimatedOverall = BandScoring.RoundHalf(vm.Skills.Average(s => s.Latest!.Value));

            // ---- Reading / Listening: soru türlerine göre başarı (son denemelerden) ----
            var examAttempts = attempts
                .Where(a => a.Skill is ExamSkill.Listening or ExamSkill.Reading)
                .GroupBy(a => a.Skill)
                .ToList();
            // Denemenin kendi bölümündeki sırası: 0 = en son çözülen
            var age = examAttempts.SelectMany(g => g.Reverse().Select((a, i) => (a.Id, Age: i))).ToDictionary(x => x.Id, x => x.Age);
            var examIds = age.Keys.ToList();

            var answers = await _db.AttemptAnswers
                .Where(x => examIds.Contains(x.TestAttemptId))
                // Sonradan yeniden yazılan bölümlerin eski cevapları yeni soru türleriyle karışmasın
                .Where(x => x.Question.QuestionGroup.ExamPassage.QuestionsRevisedAt == null
                            || x.Question.QuestionGroup.ExamPassage.QuestionsRevisedAt < x.TestAttempt.SubmittedAt)
                .Select(x => new { x.TestAttemptId, x.TestAttempt.ExamTest.Skill, GroupId = x.Question.QuestionGroupId, x.IsCorrect })
                .ToListAsync();

            var groupIds = answers.Select(x => x.GroupId).Distinct().ToList();
            var typeNames = (await _db.QuestionGroups
                    .Where(g => groupIds.Contains(g.Id))
                    .Select(g => new { g.Id, g.Type, g.Instructions, g.LayoutJson })
                    .ToListAsync())
                .ToDictionary(g => g.Id, g => QuestionTypeNames.Turkish(g.Type, g.Instructions, g.LayoutJson));

            vm.QuestionTypes = answers
                .GroupBy(x => (x.Skill, Name: typeNames[x.GroupId]))
                .Select(g =>
                {
                    int correct = 0, total = 0;
                    foreach (var attempt in g.GroupBy(x => age[x.TestAttemptId]).OrderBy(a => a.Key))
                    {
                        if (attempt.Key >= RecentAttemptsPerSkill && total >= EnoughQuestionsPerType) break;
                        correct += attempt.Count(x => x.IsCorrect);
                        total += attempt.Count();
                    }
                    return new TypeStatVm(g.Key.Skill, g.Key.Name, correct, total);
                })
                .Where(s => s.Total >= 3)
                .OrderBy(s => s.Percent)
                .ToList();

            // ---- Writing / Speaking: kriter ortalamaları (son değerlendirmelerden) ----
            var writing = await _db.WritingSubmissions
                .Where(w => w.TestAttempt.UserId == userId && w.Status == GradingStatus.Graded)
                .OrderByDescending(w => w.GradedAt)
                .Take(RecentGraded)
                .Select(w => new { w.TaskBand, w.CoherenceBand, w.LexicalBand, w.GrammarBand })
                .ToListAsync();

            if (writing.Count > 0)
            {
                vm.WritingCriteria = new()
                {
                    new("Task Achievement / Response", "Görevin yerine getirilmesi", Avg(writing.Select(w => w.TaskBand)), writing.Count),
                    new("Coherence and Cohesion", "Tutarlılık ve bağdaşıklık", Avg(writing.Select(w => w.CoherenceBand)), writing.Count),
                    new("Lexical Resource", "Kelime bilgisi", Avg(writing.Select(w => w.LexicalBand)), writing.Count),
                    new("Grammatical Range and Accuracy", "Dil bilgisi", Avg(writing.Select(w => w.GrammarBand)), writing.Count)
                };
            }

            var speaking = await _db.SpeakingSubmissions
                .Where(s => s.TestAttempt.UserId == userId && s.Status == GradingStatus.Graded && s.Band > 0)
                .OrderByDescending(s => s.GradedAt)
                .Take(RecentGraded)
                .Select(s => new { s.FluencyBand, s.LexicalBand, s.GrammarBand, s.PronunciationBand })
                .ToListAsync();

            if (speaking.Count > 0)
            {
                vm.SpeakingCriteria = new()
                {
                    new("Fluency and Coherence", "Akıcılık ve tutarlılık", Avg(speaking.Select(s => s.FluencyBand)), speaking.Count),
                    new("Lexical Resource", "Kelime bilgisi", Avg(speaking.Select(s => s.LexicalBand)), speaking.Count),
                    new("Grammatical Range and Accuracy", "Dil bilgisi", Avg(speaking.Select(s => s.GrammarBand)), speaking.Count),
                    new("Pronunciation (tahmini)", "Telaffuz", Avg(speaking.Select(s => s.PronunciationBand)), speaking.Count)
                };
            }

            // ---- Çalışma planı ve kuralı ----
            var last = await _db.StudyPlans.AsNoTracking()
                .Where(p => p.UserId == userId)
                .OrderByDescending(p => p.CreatedAt)
                .FirstOrDefaultAsync();
            if (last != null)
            {
                var saved = JsonSerializer.Deserialize<StudyPlanContent>(last.ContentJson, JsonOptions);
                // Eski planlarda deneme gününe test adı yazılmış olabilir; gösterirken de düzeltilir
                vm.Plan = saved == null ? null : StudyPlanGenerator.FixMockDay(saved);
                vm.PlanCreatedAt = last.CreatedAt;
            }
            // Tarihe göre sayılır: eski denemeler silinip toplam azalsa da plandan sonra çözülen test sayılsın.
            // (Plan hazırlanırken biten test, toplam farkıyla yakalanır.)
            var newSincePlan = last == null ? 0 : attempts.Count(a => a.SubmittedAt > last.CreatedAt);
            ApplyPlanRule(vm, last, newSincePlan, await _membership.StudyPlanQuotaAsync(userId));

            // ---- Test hakkı bitmiş bölümler: bir üst paket önerilir ----
            var membership = await _membership.GetAsync(userId);
            vm.UpgradeTo = Plans.Next(membership.Rules.Plan);
            if (vm.UpgradeTo != null)
            {
                var published = await _db.ExamTests
                    .Where(t => t.Passages.Any() && t.Passages.All(p => p.IsApproved))
                    .Select(t => new { t.Id, t.Title, t.Skill })
                    .ToListAsync();
                var access = await _membership.AccessMapAsync(userId, published.Select(t => (t.Id, t.Title)));
                vm.OutOfRunsSkills = published.GroupBy(t => t.Skill)
                    .Where(g => g.All(t => !access[t.Id].Allowed))
                    .Select(g => g.Key)
                    .OrderBy(s => s)
                    .ToList();

                // Hakkı kalan testlerin hepsi daha önce çözülmüşse o bölümde yeni test yok
                var taken = await _db.TestAttempts.Where(a => a.UserId == userId && a.SubmittedAt != null)
                    .Select(a => a.ExamTestId).Distinct().ToListAsync();
                vm.RetakeOnlySkills = published.GroupBy(t => t.Skill)
                    .Where(g => !vm.OutOfRunsSkills.Contains(g.Key))
                    .Where(g => g.Where(t => access[t.Id].Allowed).All(t => taken.Contains(t.Id)))
                    .Select(g => g.Key)
                    .OrderBy(s => s)
                    .ToList();
            }

            // ---- Kelime defteri özeti ----
            var now = DateTime.UtcNow;
            vm.VocabTotal = await _db.VocabularyEntries.CountAsync(v => v.UserId == userId);
            vm.VocabDue = await _db.VocabularyEntries.CountAsync(v => v.UserId == userId && v.Meaning != null && v.NextReviewAt <= now);
            vm.VocabLearned = await _db.VocabularyEntries.CountAsync(v => v.UserId == userId && v.Box >= VocabularyService.LearnedBox);
            vm.VocabRecent = await _db.VocabularyEntries.Where(v => v.UserId == userId)
                .OrderByDescending(v => v.CreatedAt).Take(6).Select(v => v.Term).ToListAsync();

            // ---- Tam denemeler: her bölümün son gönderilen testi ve puanı ----
            var mocks = await _db.MockExams.AsNoTracking()
                .Where(m => m.UserId == userId && m.CompletedAt != null)
                .OrderByDescending(m => m.CompletedAt)
                .Select(m => new { m.Id, m.CompletedAt })
                .ToListAsync();
            vm.MockCount = mocks.Count;
            vm.Mocks = mocks.Take(5).Select(m => new MockHistoryItemVm
            {
                Id = m.Id,
                CompletedAt = m.CompletedAt!.Value,
                Sections = MockSteps.Order
                    .Select(skill => attempts.LastOrDefault(a => a.MockExamId == m.Id && a.Skill == skill))
                    .Where(a => a != null)
                    .Select(a =>
                    {
                        var pending = a!.Skill == ExamSkill.Writing ? a.WritingPending : a.Skill == ExamSkill.Speaking && a.SpeakingPending;
                        var band = a.Skill is ExamSkill.Listening or ExamSkill.Reading
                            ? BandScoring.ToBand(a.Skill, a.Score ?? 0, a.TotalQuestions)
                            : pending ? null : a.Band;
                        return new MockSectionVm
                        {
                            Skill = a.Skill,
                            AttemptId = a.Id,
                            TestTitle = a.Title,
                            Band = band,
                            Status = pending ? GradingStatus.Pending : band == null ? GradingStatus.Failed : GradingStatus.Graded
                        };
                    })
                    .ToList()
            }).ToList();

            // ---- Son denemeler ----
            vm.Recent = attempts
                .OrderByDescending(a => a.SubmittedAt)
                .Take(10)
                .Select(a =>
                {
                    var pending = a.Skill == ExamSkill.Writing ? a.WritingPending : a.Skill == ExamSkill.Speaking && a.SpeakingPending;
                    var band = a.Skill is ExamSkill.Listening or ExamSkill.Reading
                        ? BandScoring.ToBand(a.Skill, a.Score ?? 0, a.TotalQuestions)
                        : a.Band;
                    var detail = a.Skill is ExamSkill.Listening or ExamSkill.Reading ? $"{a.Score ?? 0} / {a.TotalQuestions} doğru" : null;
                    return new RecentAttemptVm(a.Skill, a.Title, a.SubmittedAt!.Value, band, pending, a.Id, a.MockExamId != null, detail);
                })
                .ToList();

            return vm;
        }

        private static void ApplyPlanRule(ProgressVm vm, StudyPlan? last, int newSincePlan, (PlanRules Rules, int Used, DateTime? NextAt, DateTime PeriodStart) quota)
        {
            vm.MissingSkills = vm.Skills.Where(s => s.Count == 0).Select(s => s.Skill).ToList();

            if (!quota.Rules.HasStudyPlan)
            {
                vm.CanCreatePlan = false;
                vm.PlanNeedsUpgrade = true;
                vm.PlanHint = "Çalışma planı ücretsiz planda yok; bütün paketlerde var.";
                return;
            }

            var period = quota.Rules.StudyPlanPeriod.TotalDays >= 7 ? "haftada" : "günde";
            if (quota.NextAt is DateTime nextAt)
            {
                vm.CanCreatePlan = false;
                vm.NextPlanAt = nextAt;
                var when = nextAt.ToLocalTime().ToString("d MMMM HH:mm", new CultureInfo("tr-TR"));
                vm.PlanHint = $"Planında {period} {quota.Rules.StudyPlans} çalışma planı hakkın var ve kullandın. Yeni plan {when} itibarıyla açılır.";
                return;
            }

            if (last == null)
            {
                vm.CanCreatePlan = vm.MissingSkills.Count == 0;
                vm.PlanHint = vm.CanCreatePlan ? null
                    : "İlk çalışma planın için her bölümden en az bir test çözmelisin. Eksik: " + string.Join(", ", vm.MissingSkills) + ".";
                return;
            }

            vm.NewTestsSincePlan = Math.Max(newSincePlan, vm.SubmittedCount - last.BasedOnAttempts);
            // Son plandan sonra paket değiştiyse (yükseltme) yeni test çözmeden de yeni plan alınabilir: açılan testler programa girer
            // Yöneticide yeni test şartı aranmaz
            vm.CanCreatePlan = quota.Rules == Plans.Admin || vm.NewTestsSincePlan > 0 || last.CreatedAt < quota.PeriodStart;
            if (!vm.CanCreatePlan)
                vm.PlanHint = "Yeni analiz için son planından sonra en az bir test daha çöz.";
        }

        private static double Avg(IEnumerable<double?> values)
        {
            var list = values.Where(v => v != null).Select(v => v!.Value).ToList();
            return list.Count == 0 ? 0 : Math.Round(list.Average(), 1);
        }

        // ---------------------------------------------------------------
        // Yapay zekâ çalışma planı için öğrencinin durumunun düz metin özeti
        // Plan için modele giden özet + her bölümde önerilecek testlerin sırası (program bu sırayla yazılır, bkz. StudyPlanGenerator.AssignTests)
        public async Task<(string Summary, Dictionary<ExamSkill, List<string>> TestQueue)> PlanInputAsync(string userId, ProgressVm vm)
        {
            string B(double? b) => b == null ? "not yet taken" : b.Value.ToString("0.0", CultureInfo.InvariantCulture);
            var sb = new StringBuilder();

            sb.AppendLine($"TARGET OVERALL BAND: {(vm.TargetBand == null ? "not set" : B(vm.TargetBand))}");
            sb.AppendLine($"ESTIMATED CURRENT OVERALL: {(vm.EstimatedOverall == null ? "unknown (not all four skills taken)" : B(vm.EstimatedOverall))}");
            sb.AppendLine($"TESTS SUBMITTED: {vm.SubmittedCount}");
            sb.AppendLine();
            sb.AppendLine("SKILLS (latest band | best band | number of tests | recent bands oldest→newest):");
            foreach (var s in vm.Skills)
                sb.AppendLine($"- {s.Skill}: {B(s.Latest)} | {B(s.Best)} | {s.Count} | {string.Join(", ", s.History.Select(h => B(h)))}");

            if (vm.QuestionTypes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("READING/LISTENING ACCURACY BY QUESTION TYPE (recent tests, weakest first):");
                foreach (var t in vm.QuestionTypes)
                    sb.AppendLine($"- {t.Skill} · {t.Name}: {t.Correct}/{t.Total} correct ({t.Percent}%)");
            }

            if (vm.WritingCriteria.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"WRITING CRITERIA (average of last {vm.WritingCriteria[0].Count} graded tasks):");
                foreach (var c in vm.WritingCriteria) sb.AppendLine($"- {c.English}: {c.Average.ToString("0.0", CultureInfo.InvariantCulture)}");
            }

            if (vm.SpeakingCriteria.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"SPEAKING CRITERIA (average of last {vm.SpeakingCriteria[0].Count} graded tests; pronunciation is only estimated from text):");
                foreach (var c in vm.SpeakingCriteria) sb.AppendLine($"- {c.English}: {c.Average.ToString("0.0", CultureInfo.InvariantCulture)}");
            }

            // Son Writing/Speaking geri bildirimlerinden öneriler (examiner'ın kendi sözleri)
            var writingFeedback = await _db.WritingSubmissions
                .Where(w => w.TestAttempt.UserId == userId && w.Status == GradingStatus.Graded && w.FeedbackJson != null)
                .OrderByDescending(w => w.GradedAt).Take(2)
                .Select(w => new { w.ExamPassage.Order, w.FeedbackJson })
                .ToListAsync();
            foreach (var w in writingFeedback)
            {
                var f = JsonSerializer.Deserialize<WritingFeedback>(w.FeedbackJson!, JsonOptions);
                if (f == null) continue;
                sb.AppendLine();
                sb.AppendLine($"RECENT WRITING TASK {w.Order} FEEDBACK — improvements: {string.Join(" / ", f.Improvements)}");
                if (f.Corrections.Count > 0)
                    sb.AppendLine("Typical errors: " + string.Join(" / ", f.Corrections.Take(4).Select(c => $"\"{c.Original}\" → \"{c.Corrected}\"")));
            }

            var speakingFeedback = await _db.SpeakingSubmissions
                .Where(s => s.TestAttempt.UserId == userId && s.Status == GradingStatus.Graded && s.FeedbackJson != null && s.Band > 0)
                .OrderByDescending(s => s.GradedAt).Take(1)
                .Select(s => s.FeedbackJson)
                .ToListAsync();
            foreach (var json in speakingFeedback)
            {
                var f = JsonSerializer.Deserialize<SpeakingFeedback>(json!, JsonOptions);
                if (f == null) continue;
                sb.AppendLine();
                sb.AppendLine($"RECENT SPEAKING FEEDBACK — improvements: {string.Join(" / ", f.Improvements)}");
            }

            // Sitedeki testler: plan bunlardan isim vererek öneri yapabilsin (önce çözülmemişler)
            var solved = await _db.TestAttempts.Where(a => a.UserId == userId && a.SubmittedAt != null)
                .Select(a => a.ExamTestId).Distinct().ToListAsync();
            // Numara sırası (alfabetik sıra "Test 10"u "Test 2"den önce koyar ve model listenin başından seçer)
            var tests = (await _db.ExamTests
                .Where(t => t.Passages.Any() && t.Passages.All(p => p.IsApproved))
                .Select(t => new { t.Id, t.Title, t.Skill })
                .ToListAsync())
                .OrderBy(t => t.Skill).ThenBy(t => TestTitleOrder.Number(t.Title)).ToList();

            // Planın açtığı ve hakkı kalan testler: program sadece bunları önerebilir
            var access = await _membership.AccessMapAsync(userId, tests.Select(t => (t.Id, t.Title)));
            var open = tests.Where(t => access[t.Id].Allowed).ToList();

            // En zayıf bölüm: hiç çözülmemiş bölüm, yoksa son bandı en düşük olan (her gün bu bölümden bir test)
            var weakest = vm.Skills.OrderBy(s => s.Latest == null ? 0 : 1).ThenBy(s => s.Latest ?? 0).First().Skill;
            sb.AppendLine();
            sb.AppendLine($"WEAKEST SKILL (one full test of it every day): {weakest}");

            sb.AppendLine();
            // Her bölümde önerilecek testler, sırasıyla: önce hiç çözülmemişler (küçük numaradan), sonra hakkı kalanların tekrarı.
            // Program bu sırayı izler: 1. gün en küçük numaralı çözülmemiş test, sonraki günler bir sonraki.
            var queues = new Dictionary<ExamSkill, List<string>>();
            sb.AppendLine("NEXT TESTS FOR EACH SKILL, IN THE ORDER TO USE THEM (the first test of a skill in the week is the first one listed, the second is the second, and so on; recommend ONLY these, never any other title):");
            foreach (var skill in tests.Select(t => t.Skill).Distinct())
            {
                var list = open.Where(t => t.Skill == skill).ToList();
                var queue = BuildTestQueue(list.Select(t => (t.Title, Taken: solved.Contains(t.Id), access[t.Id].RunsLeft)).ToList());
                queues[skill] = queue;
                sb.AppendLine($"{skill}: {(queue.Count == 0 ? "none left" : string.Join(" → ", queue.Take(8)) + (queue.Count > 8 ? " → …" : ""))}");
            }
            var mockBlocked = await _membership.MockBlockedReasonAsync(userId);
            sb.AppendLine(mockBlocked == null ? "Full mock exam (all four skills in exam order): available" : "Full mock exam: NOT available on the student's plan now");

            return (sb.ToString(), queues);
        }

        // Bir bölümün test sırası: çözülmemişler numara sırasıyla, sonra kalan haklarla tekrarlar (yine numara sırasıyla).
        // Hak sınırı yoksa (null) liste birkaç tur tekrarlanır; bir haftalık plana yetecek kadar.
        public static List<string> BuildTestQueue(List<(string Title, bool Taken, int? RunsLeft)> tests)
        {
            const int MaxLength = 30;
            var queue = new List<string>();
            var left = tests.ToDictionary(t => t.Title, t => t.RunsLeft);

            foreach (var t in tests.Where(t => !t.Taken))
            {
                if (left[t.Title] is <= 0) continue;
                queue.Add(t.Title);
                if (left[t.Title] is int n) left[t.Title] = n - 1;
            }

            // Tekrar turları: önce daha önce çözülmüşler (öğrenci onları zaten bitirmiş), hepsi küçük numaradan
            var retakeOrder = tests.Where(t => t.Taken).Concat(tests.Where(t => !t.Taken)).Select(t => t.Title).ToList();
            while (queue.Count < MaxLength)
            {
                var added = false;
                foreach (var title in retakeOrder)
                {
                    if (queue.Count >= MaxLength) break;
                    if (left[title] is <= 0) continue;
                    queue.Add(title);
                    if (left[title] is int n) left[title] = n - 1;
                    added = true;
                }
                if (!added) break;
            }
            return queue;
        }
    }
}
