namespace IELTS_Project.Models
{
    // E-postasına gönderilen kodu henüz girmemiş kayıt. Hesap ancak kod doğrulanınca açılır; satır o anda silinir.
    // Kod girilmezse bir gün içinde silinir (RegistrationCleanup).
    public class PendingRegistration
    {
        // Rastgele numara; tarayıcıdaki çerezle eşleşir. Böylece kod yalnızca kaydı başlatan tarayıcıda işe yarar.
        public Guid Id { get; set; }

        public string Email { get; set; } = string.Empty;
        public string MailboxKey { get; set; } = string.Empty;    // aynı kutuya giden adreslerin ortak hali (Mailbox.KeyOf)
        public string FullName { get; set; } = string.Empty;
        public string PasswordHash { get; set; } = string.Empty;
        public string CodeHash { get; set; } = string.Empty;
        public int Attempts { get; set; }                         // bu kod için yanlış deneme sayısı
        public int SendCount { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime LastSentAt { get; set; }
    }
}
