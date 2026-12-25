using IELTS_Project.Models;

namespace IELTS_Project.ViewModels
{
    // ExamPassage.ContentJson içindeki Writing görev tanımı
    public record WritingTaskDef(int MinWords, int SuggestedMinutes, List<string> Prompt, ChartDef? Chart);

    // Süreç şeması ("process") ve harita ("map") veriden çizilmez: Images resimleri, Facts resimde görünenlerin yazılı halidir
    // (puanlayıcı ve ekran okuyucular resmi göremez).
    public record ChartDef(string Type, string Title, string YLabel, List<string> Categories, List<ChartSeriesDef> Series,
                           List<ChartImageDef>? Images = null, List<string>? Facts = null);

    public record ChartImageDef(string Src, string? Caption);

    public record ChartSeriesDef(string Name, List<double> Values);

    // ---- Çözme ekranı ----
    public class WritingTakeVm
    {
        public int AttemptId { get; set; }
        public string Title { get; set; } = string.Empty;
        public int RemainingSeconds { get; set; }
        public string? DraftJson { get; set; }   // sunucuda saklanan yazı taslağı (kaldığı yerden devam)
        public List<WritingTaskVm> Tasks { get; set; } = new();
    }

    public class WritingTaskVm
    {
        public int Order { get; set; }
        public WritingTaskDef Def { get; set; } = null!;
    }

    // ---- Yapay zekâ değerlendirmesi (FeedbackJson) ----
    public record CriterionFeedback(double Band, string Comment);

    public record CorrectionFeedback(string Original, string Corrected, string Explanation);

    public record WritingFeedback(
        CriterionFeedback Task,
        CriterionFeedback Coherence,
        CriterionFeedback Lexical,
        CriterionFeedback Grammar,
        string Summary,
        List<string> Strengths,
        List<string> Improvements,
        List<CorrectionFeedback> Corrections,
        double LengthPenalty = 0,      // kelime sınırının altında kalındığı için görev bandından düşülen (sistem hesaplar)
        int? CountedWords = null);     // kesinti hesabındaki kelime sayısı (sorudan kopyalananlar hariç)

    // İki görevin ortak değerlendirmesi (sonuç sayfasının sonundaki "Sonuç ve tavsiye")
    public record WritingOverallFeedback(string Conclusion, List<string> Improvements);

    // ---- Sonuç sayfası ----
    public class WritingResultVm
    {
        public int AttemptId { get; set; }
        public int TestId { get; set; }
        public string Title { get; set; } = string.Empty;
        public double? Band { get; set; }
        public TimeSpan? Duration { get; set; }
        public DateTime SubmittedAt { get; set; }
        public bool IsPending => Tasks.Any(t => t.Status == GradingStatus.Pending);

        // Görevler puanlandıktan sonra hazırlanan ortak değerlendirme ve süre notu
        public GradingStatus? OverallStatus { get; set; }
        public WritingOverallFeedback? Overall { get; set; }
        public string? TimeNote { get; set; }
        public List<WritingResultTaskVm> Tasks { get; set; } = new();
    }

    public class WritingResultTaskVm
    {
        public int Order { get; set; }
        public WritingTaskDef Def { get; set; } = null!;
        public string Text { get; set; } = string.Empty;
        public int WordCount { get; set; }
        public GradingStatus Status { get; set; }
        public double? Band { get; set; }
        public WritingFeedback? Feedback { get; set; }
        public string? Error { get; set; }
    }
}
