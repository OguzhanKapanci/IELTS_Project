namespace IELTS_Project.Models
{
    // Yönetim panelinden yapılan bir düzeltme. Testler her açılışta SeedData dosyalarından yeniden okunur;
    // düzeltmeler dosyanın üstüne uygulanır (Services/ContentPatcher.cs), böylece eski hali geri gelmez.
    // Dosyadaki değer OldJson'dan farklıysa (dosya sonradan değiştiyse) düzeltme uygulanmaz, dosya geçerlidir.
    public class ContentFix
    {
        public const int MaxPath = 120;

        public int Id { get; set; }
        public int ExamPassageId { get; set; }
        public ExamPassage ExamPassage { get; set; } = null!;

        // Dosyanın neresi: "q5.text", "q5.key", "p2", "g1.box.C" gibi
        public string Path { get; set; } = string.Empty;

        public string OldJson { get; set; } = string.Empty;   // dosyadaki değer
        public string NewJson { get; set; } = string.Empty;   // düzeltilmiş değer

        // Cevap düzeltmelerinde sorunun metni: dosyada o numaraya başka bir soru gelirse eski cevap ona yapışmasın
        public string? Context { get; set; }

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    // Duyurular sayfasında görünen kısa duyuru
    public class SiteAnnouncement
    {
        public const int MaxText = 200;

        public int Id { get; set; }
        public string Text { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? EndsAt { get; set; }                 // null: yönetici kaldırana kadar durur
    }
}
