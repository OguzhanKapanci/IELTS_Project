using Microsoft.AspNetCore.Identity;

namespace IELTS_Project.Models
{
    public class ApplicationUser : IdentityUser
    {
        public string FullName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Ana sayfadaki "Hedef Puanın" kartı için (ör. 7.5)
        public double? TargetBand { get; set; }
    }
}