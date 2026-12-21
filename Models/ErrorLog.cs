namespace IELTS_Project.Models
{
    // Sitede oluşan bir hata ya da uyarı. Aynı hata tekrar edince yeni satır açılmaz, Count artar.
    // Kullanıcı, IP ya da form içeriği tutulmaz (Services/ErrorLog.cs).
    public class ErrorLog
    {
        public const int MaxSource = 100, MaxMessage = 500, MaxPath = 200, MaxDetail = 6000;

        public int Id { get; set; }
        public string Fingerprint { get; set; } = string.Empty;   // aynı hatayı tanımak için özet
        public bool IsError { get; set; }                         // false: uyarı
        public string Source { get; set; } = string.Empty;        // hatayı yazan sınıf
        public string Message { get; set; } = string.Empty;       // son görülen mesaj
        public string? Path { get; set; }                         // son görüldüğü sayfa (arka plan işlerinde yok)
        public string? Detail { get; set; }                       // hatanın koddaki yeri
        public int Count { get; set; }
        public DateTime FirstAt { get; set; }
        public DateTime LastAt { get; set; }
    }

    public class ErrorLogVm
    {
        public List<ErrorLog> Items { get; set; } = new();
        public int Page { get; set; }
        public bool HasNext { get; set; }
        public int TotalCount { get; set; }
    }
}
