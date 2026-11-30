using IELTS_Project.Models;

namespace IELTS_Project.ViewModels
{
    // ---- Liste sayfası ----
    public class ReadingListItemVm
    {
        public int TestId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Module { get; set; } = string.Empty;
        public int TotalMinutes { get; set; }
        public int TotalQuestions { get; set; }
        public int PassageCount { get; set; }

        // Giriş yapmış kullanıcı için
        public int AttemptCount { get; set; }
        public double? BestBand { get; set; }
        public int? LastAttemptId { get; set; }
        public bool HasUnfinished { get; set; }
    }

    // ---- Çözme ekranı ----
    // DİKKAT: Bu modellerde cevap anahtarı YOK. Tarayıcıya giden HTML'de doğru cevaplar görünmemeli.
    public class ReadingTakeVm
    {
        public int AttemptId { get; set; }
        public string Title { get; set; } = string.Empty;
        public int RemainingSeconds { get; set; }
        public int TotalQuestions { get; set; }
        public List<PassageVm> Passages { get; set; } = new();
    }

    public class PassageVm
    {
        public int Order { get; set; }
        public string Title { get; set; } = string.Empty;
        public List<ParagraphVm> Paragraphs { get; set; } = new();
        public List<GroupVm> Groups { get; set; } = new();

        public int FirstNumber => Groups.Count == 0 ? 0 : Groups.Min(g => g.StartNumber);
        public int LastNumber => Groups.Count == 0 ? 0 : Groups.Max(g => g.EndNumber);
    }

    public record ParagraphVm(string Label, string Text);

    public class GroupVm
    {
        public QuestionType Type { get; set; }
        public int StartNumber { get; set; }
        public int EndNumber { get; set; }
        public string Instructions { get; set; } = string.Empty;
        public List<string> Options { get; set; } = new();
        public int? WordLimit { get; set; }
        public List<QuestionVm> Questions { get; set; } = new();
    }

    public record QuestionVm(int Id, int Number, string Text);

    // ---- Sonuç sayfası ----
    public class ReadingResultVm
    {
        public int AttemptId { get; set; }
        public int TestId { get; set; }
        public string Title { get; set; } = string.Empty;
        public int Score { get; set; }
        public int TotalQuestions { get; set; }
        public double Band { get; set; }
        public TimeSpan? Duration { get; set; }
        public DateTime SubmittedAt { get; set; }
        public List<ResultPartVm> Parts { get; set; } = new();
    }

    public class ResultPartVm
    {
        public int Order { get; set; }
        public string Title { get; set; } = string.Empty;
        public List<ResultRowVm> Rows { get; set; } = new();
        public int Correct => Rows.Count(r => r.IsCorrect);
    }

    public record ResultRowVm(int Number, string Question, string? UserAnswer, string CorrectAnswer, bool IsCorrect);
}
