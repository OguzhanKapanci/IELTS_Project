using System.Text.Json;
using IELTS_Project.Models;

namespace IELTS_Project.ViewModels
{
    // GET /Progress  -> "İlerlemem" paneli
    public class ProgressVm
    {
        public double? TargetBand { get; set; }
        public int SubmittedCount { get; set; }
        public List<SkillProgressVm> Skills { get; set; } = new();

        // Dört bölümün son bandlarının ortalaması (IELTS yuvarlaması); dört bölüm de çözülmediyse null
        public double? EstimatedOverall { get; set; }

        public List<TypeStatVm> QuestionTypes { get; set; } = new();
        public List<CriterionStatVm> WritingCriteria { get; set; } = new();
        public List<CriterionStatVm> SpeakingCriteria { get; set; } = new();
        public List<RecentAttemptVm> Recent { get; set; } = new();

        // Son tam denemeler (en fazla 5); MockCount hepsinin sayısı
        public List<MockHistoryItemVm> Mocks { get; set; } = new();
        public int MockCount { get; set; }

        // Yapay zekâ çalışma planı
        public StudyPlanContent? Plan { get; set; }
        public DateTime? PlanCreatedAt { get; set; }
        public bool CanCreatePlan { get; set; }
        public bool PlanNeedsUpgrade { get; set; }   // üyelik planında çalışma planı yok
        public string? PlanHint { get; set; }   // neden şu an oluşturulamadığı / ne zaman yenilenebileceği

        // Üyelik planında yeni test hakkı kalmayan bölümler ve önerilecek üst paket
        public List<ExamSkill> OutOfRunsSkills { get; set; } = new();
        // Hakkı olan ama hepsi en az bir kez çözülmüş bölümler (sadece tekrar çözülebilir, yeni test yok)
        public List<ExamSkill> RetakeOnlySkills { get; set; } = new();
        public PlanRules? UpgradeTo { get; set; }

        // İlk plan için hiç test çözülmemiş bölümler (boşsa dört bölüm de tamam)
        public List<ExamSkill> MissingSkills { get; set; } = new();

        // Sonraki planın açılacağı tarih (7 gün kuralı); plan yoksa null
        public DateTime? NextPlanAt { get; set; }

        // Son plandan sonra çözülen test sayısı
        public int NewTestsSincePlan { get; set; }

        // Kelime defteri özeti
        public int VocabTotal { get; set; }
        public int VocabDue { get; set; }
        public int VocabLearned { get; set; }
        public List<string> VocabRecent { get; set; } = new();
    }

    public class SkillProgressVm
    {
        public ExamSkill Skill { get; set; }
        public double? Latest { get; set; }
        public double? Best { get; set; }
        public int Count { get; set; }
        public List<double> History { get; set; } = new();   // eskiden yeniye, en fazla son 10 (çalışma planı için)
        public List<SkillPointVm> Points { get; set; } = new();   // karttaki grafik: eskiden yeniye son 5 test
    }

    public record SkillPointVm(double Band, string Title, DateTime SubmittedAt, int AttemptId)
    {
        public string TestName => Services.TestTitleOrder.ShortName(Title);
    }

    // Reading/Listening'de bir soru türündeki başarı
    public record TypeStatVm(ExamSkill Skill, string Name, int Correct, int Total)
    {
        public int Percent => Total == 0 ? 0 : (int)Math.Round(100.0 * Correct / Total);
    }

    // Writing/Speaking'de bir kriterin son değerlendirmelerdeki ortalaması
    public record CriterionStatVm(string English, string Turkish, double Average, int Count);

    public record RecentAttemptVm(ExamSkill Skill, string Title, DateTime SubmittedAt, double? Band, bool Pending, int AttemptId, bool InMock, string? Detail)
    {
        // Telefonda test sütunu gizli; numara bölüm adının altında kısa yazılır
        public string TestName => Services.TestTitleOrder.ShortName(Title);
    }

    // ---- Yapay zekâ çalışma planı (JSON şemasıyla aynı yapı) ----
    public record StudyPlanContent(string Summary, List<StudyPriority> Priorities, List<StudyDay> Week, string Encouragement);

    public record StudyPriority(string Title, string Why, List<string> Actions);

    // Task: eski planlar (günde tek görev). Yeni planlarda Tasks (günün görevleri) ve Minutes (toplam süre)
    public record StudyDay(string Day, string? Task = null, List<string>? Tasks = null, int? Minutes = null);

    public static class QuestionTypeNames
    {
        // Eşleştirme ve boşluk doldurma, sınavda birbirinden farklı görevleri kapsar (harita, tablo, akış şeması…).
        // Hangisi olduğu grubun düzeninden (LayoutJson), düzen yoksa İngilizce yönergesinden anlaşılır.
        public static string Turkish(QuestionType t, string? instructions, string? layoutJson)
        {
            if (t is not (QuestionType.MatchingInformation or QuestionType.SentenceCompletion)) return Turkish(t);

            if (HasLayout(layoutJson, "image")) return "Harita ya da plan üzerinde işaretleme";
            if (HasLayout(layoutJson, "flow")) return "Akış şeması tamamlama";
            if (HasLayout(layoutJson, "table")) return "Tablo doldurma";

            bool Says(string text) => instructions?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
            if (t == QuestionType.SentenceCompletion)
                return HasLayout(layoutJson, "lines") || Says("complete the notes") ? "Not ya da form doldurma" : "Cümle tamamlama";

            if (Says("which paragraph contains")) return "Bilginin geçtiği paragrafı bulma";
            if (Says("correct ending")) return "Cümlenin sonunu bulma";
            if (Says("complete the summary")) return Turkish(QuestionType.SummaryCompletion);
            if (Says("list of people") || Says("list of researchers")) return "Görüşü sahibiyle eşleştirme";
            return "Kutudan eşleştirme";
        }

        private static bool HasLayout(string? layoutJson, string part)
        {
            if (string.IsNullOrWhiteSpace(layoutJson)) return false;
            using var doc = JsonDocument.Parse(layoutJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty(part, out var value) && value.ValueKind != JsonValueKind.Null;
        }

        private static string Turkish(QuestionType t) => t switch
        {
            QuestionType.TrueFalseNotGiven => "Doğru / Yanlış / Verilmemiş",
            QuestionType.YesNoNotGiven => "Evet / Hayır / Verilmemiş",
            QuestionType.MatchingHeadings => "Paragraf başlığı eşleştirme",
            QuestionType.MultipleChoice => "Çoktan seçmeli",
            QuestionType.SummaryCompletion => "Özet tamamlama",
            QuestionType.ShortAnswer => "Kısa cevap",
            QuestionType.ChooseMultiple => "Birden fazla seçenek seçme",
            _ => t.ToString()
        };
    }
}
