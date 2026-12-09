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
        public List<double> History { get; set; } = new();   // eskiden yeniye, en fazla son 10
    }

    // Reading/Listening'de bir soru türündeki başarı
    public record TypeStatVm(ExamSkill Skill, string Name, int Correct, int Total)
    {
        public int Percent => Total == 0 ? 0 : (int)Math.Round(100.0 * Correct / Total);
    }

    // Writing/Speaking'de bir kriterin son değerlendirmelerdeki ortalaması
    public record CriterionStatVm(string English, string Turkish, double Average, int Count);

    public record RecentAttemptVm(ExamSkill Skill, string Title, DateTime SubmittedAt, double? Band, bool Pending, int AttemptId, bool InMock, string? Detail);

    // ---- Yapay zekâ çalışma planı (JSON şemasıyla aynı yapı) ----
    public record StudyPlanContent(string Summary, List<StudyPriority> Priorities, List<StudyDay> Week, string Encouragement);

    public record StudyPriority(string Title, string Why, List<string> Actions);

    // Task: eski planlar (günde tek görev). Yeni planlarda Tasks (günün görevleri) ve Minutes (toplam süre)
    public record StudyDay(string Day, string? Task = null, List<string>? Tasks = null, int? Minutes = null);

    public static class QuestionTypeNames
    {
        public static string Turkish(QuestionType t) => t switch
        {
            QuestionType.TrueFalseNotGiven => "Doğru / Yanlış / Verilmemiş",
            QuestionType.YesNoNotGiven => "Evet / Hayır / Verilmemiş",
            QuestionType.MatchingInformation => "Eşleştirme",
            QuestionType.MatchingHeadings => "Paragraf başlığı eşleştirme",
            QuestionType.MultipleChoice => "Çoktan seçmeli",
            QuestionType.SentenceCompletion => "Boşluk doldurma (cümle, form, not)",
            QuestionType.SummaryCompletion => "Özet tamamlama",
            QuestionType.ShortAnswer => "Kısa cevap",
            QuestionType.ChooseMultiple => "Birden fazla seçenek seçme",
            _ => t.ToString()
        };
    }
}
