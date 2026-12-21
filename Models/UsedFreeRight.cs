namespace IELTS_Project.Models
{
    // Silinen bir hesapta kullanılmış ücretsiz hak. Aynı posta kutusuyla yeniden kayıt olunca haklar baştan başlamasın.
    // Kime ait olduğu yazmaz; yalnızca kutunun anahtarlı özeti tutulur (FreeRightsMemory). Bir yıl sonra silinir.
    public class UsedFreeRight
    {
        public const int MockExam = 0;   // ExamTestId yerine: tam deneme hakkı

        public int Id { get; set; }
        public string MailboxHash { get; set; } = string.Empty;
        public int ExamTestId { get; set; }
        public int Count { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}
