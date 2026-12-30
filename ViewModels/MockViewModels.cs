using IELTS_Project.Models;

namespace IELTS_Project.ViewModels
{
    // Tam deneme sınavında bölümlerin sırası ve sabit bilgileri (gerçek sınav günündeki sıra)
    public static class MockSteps
    {
        public static readonly ExamSkill[] Order = { ExamSkill.Listening, ExamSkill.Reading, ExamSkill.Writing, ExamSkill.Speaking };

        public static int StepOf(ExamSkill skill) => Array.IndexOf(Order, skill) + 1;

        public static string Duration(ExamSkill skill) => skill switch
        {
            ExamSkill.Listening => "yaklaşık 30 dakika",
            ExamSkill.Reading => "60 dakika",
            ExamSkill.Writing => "60 dakika",
            _ => "11–14 dakika"
        };

        public static string Hint(ExamSkill skill) => skill switch
        {
            ExamSkill.Listening => "Dört bölüm kayıt, her biri yalnızca bir kez çalar. Kulaklık takmanı öneririz.",
            ExamSkill.Reading => "Üç akademik metin ve 40 soru. Süre dolunca cevapların otomatik gönderilir.",
            ExamSkill.Writing => "Task 1'de grafiği anlat (en az 150 kelime), Task 2'de deneme yaz (en az 250 kelime).",
            _ => "Yapay zekâ sınav görevlisiyle sesli görüşme. Mikrofonun ve kulaklığın hazır olsun."
        };
    }

    // Çözme ekranının üstündeki "Tam deneme · 2/4" etiketi için (Views/Shared/_MockBadge.cshtml okur)
    public static class MockLink
    {
        public static void SetStep(Microsoft.AspNetCore.Mvc.ViewFeatures.ViewDataDictionary viewData, TestAttempt attempt, ExamSkill skill)
        {
            if (attempt.MockExamId == null) return;
            viewData["MockStep"] = MockSteps.StepOf(skill);

            // "Testi bitir" yerine sıradaki bölüme geçiş (Speaking'de "Sınavı bitir" olarak kalır)
            var i = Array.IndexOf(MockSteps.Order, skill);
            if (i < MockSteps.Order.Length - 1)
            {
                var next = MockSteps.Order[i + 1];
                viewData["SubmitLabel"] = $"{next}'e geç";
                viewData["SubmitTitle"] = $"{skill} bölümünü bitirip {next} bölümüne geçmek istiyor musun?";
                viewData["SubmitConfirm"] = $"Gönder ve {next}'e geç";
            }
        }
    }

    // GET /Mock
    public class MockIndexVm
    {
        public int? InProgressId { get; set; }
        public ExamSkill? InProgressSkill { get; set; }
        public List<MockHistoryItemVm> History { get; set; } = new();

        // Üyelik planı yeni tam deneme açmaya izin vermiyorsa nedeni
        public string? BlockedReason { get; set; }
    }

    public class MockHistoryItemVm
    {
        public int Id { get; set; }
        public DateTime CompletedAt { get; set; }
        public List<MockSectionVm> Sections { get; set; } = new();
        public double? Overall => MockResultVm.OverallOf(Sections);
        public bool IsPending => Sections.Any(s => s.Status == GradingStatus.Pending);
    }

    // GET /Mock/Continue/5  -> bölüm arası sayfa
    public class MockBreakVm
    {
        public int MockId { get; set; }
        public ExamSkill Next { get; set; }
        public ExamSkill? Finished { get; set; }
        public bool HasTest { get; set; } = true;

        // Plan hakkı ya da bölüm başına sınır yüzünden başlatılamıyorsa nedeni
        public string? BlockedReason { get; set; }
        public bool CanRestart { get; set; } = true;

        // Bu bölüm yarım kaldıysa: kaldığı yerden devam ya da baştan başlama seçeneği
        public int? ResumeAttemptId { get; set; }
        public int ResumeRemainingSeconds { get; set; }
    }

    // GET /Mock/Result/5
    public class MockResultVm
    {
        public int MockId { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime CompletedAt { get; set; }
        public List<MockSectionVm> Sections { get; set; } = new();

        public bool IsPending => Sections.Any(s => s.Status == GradingStatus.Pending);
        public bool AnyFailed => Sections.Any(s => s.Status == GradingStatus.Failed);

        // Genel band: dört bölümün ortalaması, IELTS kuralıyla en yakın yarım banda yuvarlanır
        public double? Overall => OverallOf(Sections);

        public static double? OverallOf(List<MockSectionVm> sections) => sections.Count == 4 && sections.All(s => s.Band != null)
            ? Services.BandScoring.RoundHalf(sections.Average(s => s.Band!.Value))
            : null;
    }

    public class MockSectionVm
    {
        public ExamSkill Skill { get; set; }
        public int AttemptId { get; set; }
        public string TestTitle { get; set; } = string.Empty;

        // "Academic Reading Test 4" -> "Test 4" (bölümün adı zaten yanında yazar)
        public string TestName => Services.TestTitleOrder.ShortName(TestTitle);
        public double? Band { get; set; }
        public GradingStatus Status { get; set; }
        public string? Detail { get; set; }   // örn. "31 / 40 doğru"
    }
}
