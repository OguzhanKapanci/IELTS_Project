using System.ComponentModel.DataAnnotations;

namespace IELTS_Project.Models
{
    public enum FeedbackKind { Question, Opinion, TestError }

    // Kullanıcının siteye yazdığı soru ya da görüş ve yöneticinin yanıtı
    public class Feedback
    {
        public const int MaxMessage = 2000;

        public int Id { get; set; }

        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = null!;

        public FeedbackKind Kind { get; set; }

        [Required, MaxLength(MaxMessage)]
        public string Message { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Yönetici mesajla ilgilenince dolar (okundu işaretler ya da yanıtlar)
        public DateTime? HandledAt { get; set; }

        [MaxLength(MaxMessage)]
        public string? Reply { get; set; }
        public DateTime? RepliedAt { get; set; }

        // Kullanıcı yanıtı görünce dolar (menüdeki "yeni yanıt" işareti için)
        public DateTime? ReplySeenAt { get; set; }
    }

    public class FeedbackInput
    {
        [Required(ErrorMessage = "Mesajının türünü seç.")]
        [EnumDataType(typeof(FeedbackKind), ErrorMessage = "Mesajının türünü seç.")]
        public FeedbackKind? Kind { get; set; }

        [Required(ErrorMessage = "Mesajını yaz.")]
        [StringLength(Feedback.MaxMessage, MinimumLength = 10, ErrorMessage = "Mesajın 10 ile 2000 karakter arasında olmalı.")]
        public string Message { get; set; } = string.Empty;

        // Sonuç sayfasındaki "Hata bildir" ile gelindiyse: deneme ve (seçildiyse) soru numarası
        public int? AttemptId { get; set; }
        public int? Question { get; set; }
    }

    // Hata bildirilen test. Writing ve Speaking'de soru numarası yok (QuestionCount = 0).
    public record ReportedTest(string Title, int QuestionCount);

    public class FeedbackPageVm
    {
        public ReportedTest? Test { get; set; }
        public FeedbackInput Input { get; set; } = new();
        public List<Feedback> Mine { get; set; } = new();
    }

    public class FeedbackAdminVm
    {
        public List<Feedback> Items { get; set; } = new();
        public bool ShowAll { get; set; }
        public FeedbackKind? Kind { get; set; }
        public int Page { get; set; }
        public bool HasNext { get; set; }
        public int WaitingCount { get; set; }
        public int TotalCount { get; set; }
    }
}
