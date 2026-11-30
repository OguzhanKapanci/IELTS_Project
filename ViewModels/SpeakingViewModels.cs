using IELTS_Project.Models;

namespace IELTS_Project.ViewModels
{
    // ExamPassage.ContentJson içindeki Speaking test tanımı
    public record SpeakingTaskDef(string ExaminerName, SpeakingPart1Def Part1, SpeakingPart2Def Part2, SpeakingPart3Def Part3);

    public record SpeakingPart1Def(List<SpeakingTopicDef> Topics);

    public record SpeakingTopicDef(string Name, string Intro, List<string> Questions);

    public record SpeakingPart2Def(string Topic, List<string> Points, string Ending, string RoundingOff);

    public record SpeakingPart3Def(string Theme, List<string> Questions);

    // Konuşma dökümünün bir satırı. Role: "examiner" | "candidate"
    public record TranscriptEntry(string Role, int Part, string Text);

    // Yapay zekâ değerlendirmesi (FeedbackJson)
    public record SpeakingFeedback(
        CriterionFeedback Fluency,
        CriterionFeedback Lexical,
        CriterionFeedback Grammar,
        CriterionFeedback Pronunciation,
        string Summary,
        List<string> Strengths,
        List<string> Improvements,
        List<CorrectionFeedback> Corrections);

    // ---- Sınav ekranı ----
    public class SpeakingTakeVm
    {
        public int AttemptId { get; set; }
        public string Title { get; set; } = string.Empty;
        public SpeakingTaskDef Def { get; set; } = null!;
        public IELTS_Project.Services.SpeakingScript Script { get; set; } = null!;
        public int MaxSeconds { get; set; }
    }

    // ---- Sonuç sayfası ----
    public class SpeakingResultVm
    {
        public int AttemptId { get; set; }
        public int TestId { get; set; }
        public string Title { get; set; } = string.Empty;
        public DateTime SubmittedAt { get; set; }
        public int DurationSeconds { get; set; }
        public int CandidateWordCount { get; set; }
        public GradingStatus Status { get; set; }
        public double? Band { get; set; }
        public SpeakingFeedback? Feedback { get; set; }
        public List<TranscriptEntry> Transcript { get; set; } = new();
        public string? Error { get; set; }
    }
}
