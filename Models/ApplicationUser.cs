using Microsoft.AspNetCore.Identity;

namespace IELTS_Project.Models
{
    public class ApplicationUser : IdentityUser
    {
        public string FullName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Aynı posta kutusuna giden adreslerin ortak hali (Services/Mailbox.cs); bir kutuyla tek hesap açılır
        public string? MailboxKey { get; set; }

        // Ana sayfadaki "Hedef Puanın" kartı için (ör. 7.5)
        public double? TargetBand { get; set; }

        // Üyelik planı. Sadece sunucu değiştirir (kullanıcının gönderdiği hiçbir form bu alanları bağlamaz).
        // Süresi dolan ücretli plan kendiliğinden ücretsiz plana döner (MembershipService.PlanOf).
        public MembershipPlan Plan { get; set; } = MembershipPlan.Free;
        public DateTime? PlanStartedAt { get; set; }
        public DateTime? PlanExpiresAt { get; set; }

        // Kelime defterine bugün kaç kelime eklendi (günlük sınır; silinen kelime hakkı geri vermez)
        public DateTime? VocabAddDay { get; set; }
        public int VocabAddCount { get; set; }

        // Duyurular sayfasında gördüğü son duyuru; bundan sonrakiler menüde "yeni" sayılır
        public int SeenAnnouncementId { get; set; }
    }
}