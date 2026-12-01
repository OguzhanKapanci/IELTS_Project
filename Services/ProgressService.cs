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
        //  - ilk plan: dört bölümün her birinden en az bir test
        //  - sonraki planlar: son plandan bu yana 7 gün ve en az bir yeni test
        public static readonly TimeSpan PlanInterval = TimeSpan.FromDays(7);

        private const int RecentAttemptsPerSkill = 8;   // zayıf nokta istatistikleri son denemelerden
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

        public ProgressService(AppDbContext db)
        {
            _db = db;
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
                var bands = attempts.Where(a => a.Skill == skill)
                    .Select(a => a.Skill is ExamSkill.Listening or ExamSkill.Reading
                        ? BandScoring.ToBand(skill, a.Score ?? 0, a.TotalQuestions)
                        : a.Band)
                    .Where(b => b != null).Select(b => b!.Value).ToList();

                vm.Skills.Add(new SkillProgressVm
                {
                    Skill = skill,
                    Count = attempts.Count(a => a.Skill == skill),
                    Latest = bands.Count > 0 ? bands[^1] : null,
                    Best = bands.Count > 0 ? bands.Max() : null,
                    History = bands.TakeLast(10).ToList()
                });
            }

            if (vm.Skills.All(s => s.Latest != null))
                vm.EstimatedOverall = BandScoring.RoundHalf(vm.Skills.Average(s => s.Latest!.Value));

            // ---- Reading / Listening: soru türlerine göre başarı (son denemelerden) ----
            var recentIds = attempts
                .Where(a => a.Skill is ExamSkill.Listening or ExamSkill.Reading)
                .GroupBy(a => a.Skill)
                .SelectMany(g => g.TakeLast(RecentAttemptsPerSkill))
                .Select(a => a.Id)
                .ToList();

            var answers = await _db.AttemptAnswers
                .Where(x => recentIds.Contains(x.TestAttemptId))
                .Select(x => new { x.TestAttempt.ExamTest.Skill, x.Question.QuestionGroup.Type, x.IsCorrect })
                .ToListAsync();

            vm.QuestionTypes = answers
                .GroupBy(x => (x.Skill, x.Type))
                .Select(g => new TypeStatVm(g.Key.Skill, QuestionTypeNames.Turkish(g.Key.Type), g.Count(x => x.IsCorrect), g.Count()))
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
                vm.Plan = JsonSerializer.Deserialize<StudyPlanContent>(last.ContentJson, JsonOptions);
                vm.PlanCreatedAt = last.CreatedAt;
            }
            ApplyPlanRule(vm, last);

            // ---- Kelime defteri özeti ----
            var now = DateTime.UtcNow;
            vm.VocabTotal = await _db.VocabularyEntries.CountAsync(v => v.UserId == userId);
            vm.VocabDue = await _db.VocabularyEntries.CountAsync(v => v.UserId == userId && v.Meaning != null && v.NextReviewAt <= now);
            vm.VocabLearned = await _db.VocabularyEntries.CountAsync(v => v.UserId == userId && v.Box >= VocabularyService.LearnedBox);
            vm.VocabRecent = await _db.VocabularyEntries.Where(v => v.UserId == userId)
                .OrderByDescending(v => v.CreatedAt).Take(6).Select(v => v.Term).ToListAsync();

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

        private static void ApplyPlanRule(ProgressVm vm, StudyPlan? last)
        {
            vm.MissingSkills = vm.Skills.Where(s => s.Count == 0).Select(s => s.Skill).ToList();

            if (last == null)
            {
                vm.CanCreatePlan = vm.MissingSkills.Count == 0;
                vm.PlanHint = vm.CanCreatePlan ? null
                    : "İlk çalışma planın için her bölümden en az bir test çözmelisin. Eksik: " + string.Join(", ", vm.MissingSkills) + ".";
                return;
            }

            vm.NextPlanAt = last.CreatedAt + PlanInterval;
            vm.NewTestsSincePlan = Math.Max(0, vm.SubmittedCount - last.BasedOnAttempts);
            var waitOver = DateTime.UtcNow >= vm.NextPlanAt;
            var hasNewTest = vm.NewTestsSincePlan > 0;

            vm.CanCreatePlan = waitOver && hasNewTest;
            if (vm.CanCreatePlan) return;

            var date = vm.NextPlanAt.Value.ToLocalTime().ToString("d MMMM", new CultureInfo("tr-TR"));
            var days = Math.Max(1, (int)Math.Ceiling((vm.NextPlanAt.Value - DateTime.UtcNow).TotalDays));
            vm.PlanHint = (waitOver, hasNewTest) switch
            {
                (false, false) => $"Yeni analiz {date} tarihinde ({days} gün sonra) açılır; o zamana kadar en az bir test daha çözmelisin.",
                (false, true) => $"Yeni analiz {date} tarihinde ({days} gün sonra) açılır.",
                _ => "Bir hafta doldu. Yeni analiz için son planından sonra en az bir test daha çöz."
            };
        }

        private static double Avg(IEnumerable<double?> values)
        {
            var list = values.Where(v => v != null).Select(v => v!.Value).ToList();
            return list.Count == 0 ? 0 : Math.Round(list.Average(), 1);
        }

        // ---------------------------------------------------------------
        // Yapay zekâ çalışma planı için öğrencinin durumunun düz metin özeti
        public async Task<string> PlanInputAsync(string userId, ProgressVm vm)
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
            var tests = await _db.ExamTests
                .Where(t => t.Passages.Any() && t.Passages.All(p => p.IsApproved))
                .OrderBy(t => t.Skill).ThenBy(t => t.Title)
                .Select(t => new { t.Id, t.Title, t.Skill })
                .ToListAsync();

            sb.AppendLine();
            sb.AppendLine("TESTS AVAILABLE ON THE SITE (use these exact titles when recommending a test):");
            foreach (var t in tests)
                sb.AppendLine($"- {t.Title} ({t.Skill}){(solved.Contains(t.Id) ? " — already taken" : " — not taken yet")}");
            sb.AppendLine("- Full mock exam (all four skills in exam order)");

            return sb.ToString();
        }
    }
}
