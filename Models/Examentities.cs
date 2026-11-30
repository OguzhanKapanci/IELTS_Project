using System.ComponentModel.DataAnnotations;

namespace IELTS_Project.Models
{
    public enum ExamSkill
    {
        Listening,
        Reading,
        Writing,
        Speaking
    }

    public enum QuestionType
    {
        TrueFalseNotGiven,
        YesNoNotGiven,
        MatchingInformation,
        MatchingHeadings,
        MultipleChoice,
        SentenceCompletion,
        SummaryCompletion,
        ShortAnswer
    }

    // Bir sınav: örn. "Academic Reading Practice Test 1"
    public class ExamTest
    {
        public int Id { get; set; }

        [Required, MaxLength(200)]
        public string Title { get; set; } = string.Empty;

        public ExamSkill Skill { get; set; }

        // "Academic" veya "General"
        [MaxLength(30)]
        public string Module { get; set; } = "Academic";

        public int TotalMinutes { get; set; }
        public int TotalQuestions { get; set; }

        public List<ExamPassage> Passages { get; set; } = new();
    }

    // Reading'de passage, Listening'de part (ses dosyası ile)
    public class ExamPassage
    {
        public int Id { get; set; }
        public int ExamTestId { get; set; }
        public ExamTest ExamTest { get; set; } = null!;

        public int Order { get; set; }

        [Required, MaxLength(300)]
        public string Title { get; set; } = string.Empty;

        public int EstimatedMinutes { get; set; }

        // Paragraflar JSON olarak saklanır: [{ "label": "A", "text": "..." }, ...]
        public string ContentJson { get; set; } = "[]";

        // Sadece Listening için
        [MaxLength(300)]
        public string? AudioPath { get; set; }

        // Metni ve cevap anahtarını kontrol ettikten sonra true yapılır
        public bool IsApproved { get; set; }

        public List<QuestionGroup> QuestionGroups { get; set; } = new();
    }

    // Aynı yönergeyi paylaşan soru grubu: örn. "Questions 1-5, TRUE/FALSE/NOT GIVEN"
    public class QuestionGroup
    {
        public int Id { get; set; }
        public int ExamPassageId { get; set; }
        public ExamPassage ExamPassage { get; set; } = null!;

        public int Order { get; set; }
        public QuestionType Type { get; set; }
        public int StartNumber { get; set; }
        public int EndNumber { get; set; }

        [Required]
        public string Instructions { get; set; } = string.Empty;

        // Seçenekler JSON dizisi: ["TRUE","FALSE","NOT GIVEN"] gibi. Yoksa null.
        public string? OptionsJson { get; set; }

        // Eşleştirme sorularında kutuda gösterilen seçenekler: [{ "key": "A", "text": "It is the fastest." }, ...]
        public string? OptionListJson { get; set; }

        // Cümle/özet tamamlamada kelime sınırı
        public int? WordLimit { get; set; }

        public List<Question> Questions { get; set; } = new();
    }

    public class Question
    {
        public int Id { get; set; }
        public int QuestionGroupId { get; set; }
        public QuestionGroup QuestionGroup { get; set; } = null!;

        // Testin tamamında 1-40 arası numara
        public int Number { get; set; }

        [Required]
        public string Text { get; set; } = string.Empty;

        // Çoktan seçmeli sorularda bu soruya özel şıklar: [{ "key": "A", "text": "..." }, ...]. Yoksa null.
        public string? OptionsJson { get; set; }

        [Required, MaxLength(200)]
        public string Answer { get; set; } = string.Empty;

        // Kabul edilen alternatif cevaplar (JSON dizisi): ["sea walls","seawalls"]
        public string AcceptedAnswersJson { get; set; } = "[]";
    }

    // Bir kullanıcının bir sınavı çözme denemesi
    public class TestAttempt
    {
        public int Id { get; set; }

        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = null!;

        public int ExamTestId { get; set; }
        public ExamTest ExamTest { get; set; } = null!;

        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public DateTime? SubmittedAt { get; set; }

        public int? Score { get; set; }
        public int TotalQuestions { get; set; }

        public List<AttemptAnswer> Answers { get; set; } = new();
    }

    public class AttemptAnswer
    {
        public int Id { get; set; }

        public int TestAttemptId { get; set; }
        public TestAttempt TestAttempt { get; set; } = null!;

        public int QuestionId { get; set; }
        public Question Question { get; set; } = null!;

        [MaxLength(500)]
        public string? UserAnswer { get; set; }

        public bool IsCorrect { get; set; }
    }
}