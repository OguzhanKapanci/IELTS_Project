using IELTS_Project.Models;

namespace IELTS_Project.ViewModels
{
    // Yönetim > Testler: testler, gizleme düğmeleri ve yapılmış düzeltmeler
    public class AdminTestsVm
    {
        public ExamSkill Skill { get; set; }
        public List<AdminTestRow> Tests { get; set; } = new();
        public List<AdminFixRow> Fixes { get; set; } = new();
    }

    public record AdminTestRow(int Id, string Title, DateTime? HiddenAt, int FixCount, List<int> Parts)
    {
        // Ücretsiz hesaplar her bölümde yalnızca Test 1'i çözebilir
        public bool IsFreeTest => IELTS_Project.Services.TestTitleOrder.Number(Title) == 1;
    }

    // Applied false: dosya sonradan değişti, bu düzeltme artık kullanılmıyor
    public record AdminFixRow(int Id, int TestId, string TestTitle, int Part, string Where, string Old, string New, DateTime UpdatedAt, bool Applied);

    // Yönetim > Testler > bir bölümün düzeltme sayfası
    public class AdminPartVm
    {
        public AdminTestRow Test { get; set; } = null!;
        public ExamSkill Skill { get; set; }
        public int PassageId { get; set; }
        public int Part { get; set; }
        public string PassageTitle { get; set; } = string.Empty;
        public string? Problem { get; set; }             // bölümün dosyası okunamadıysa nedeni
        public List<AdminSectionVm> Sections { get; set; } = new();
    }

    // Closed: uzun ve nadiren gereken liste (konuşma metni) kapalı gelir
    public record AdminSectionVm(string Title, string? Note, bool Closed, List<AdminItemVm> Items);

    // Birlikte kaydedilen alanlar: bir paragraf, bir soru (metin, şıklar, cevap) ya da bir soru grubunun yönergesi
    public class AdminItemVm
    {
        public string Key { get; set; } = string.Empty;       // "q5", "p2", "g1"
        public string Heading { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public bool IsFixed { get; set; }
        public List<AdminFieldVm> Fields { get; set; } = new();
        public AdminAnswerVm? Answer { get; set; }
    }

    public record AdminFieldVm(string Path, string Label, string Value);

    // Choices boşsa cevap yazılır (kabul edilen başka yazımlar eklenebilir); Count > 1 ise birden çok harf seçilir
    public record AdminAnswerVm(List<string> Current, List<string> Others, List<string> Choices, int Count = 1);

    // Düzeltme formu
    public class AdminFixInput
    {
        public int PassageId { get; set; }
        public string Key { get; set; } = string.Empty;
        public Dictionary<string, string?> Fields { get; set; } = new();
        public List<string> Answer { get; set; } = new();
        public string? Others { get; set; }                   // her satırda bir yazım
    }
}
