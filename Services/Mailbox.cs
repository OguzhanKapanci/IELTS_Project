using IELTS_Project.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // Aynı posta kutusuna giden adresleri tanır, bir kişi tek kutuyla birçok ücretsiz hesap açamasın:
    // Gmail noktaları ve "+" sonrasını yok sayar; Outlook ve iCloud yalnızca "+" sonrasını yok sayar.
    public static class Mailbox
    {
        private static readonly HashSet<string> Gmail = new() { "gmail.com", "googlemail.com" };
        private static readonly HashSet<string> PlusOnly = new() { "outlook.com", "hotmail.com", "live.com", "msn.com", "icloud.com", "me.com" };

        public static string KeyOf(string email)
        {
            email = email.Trim().ToLowerInvariant();
            var at = email.LastIndexOf('@');
            if (at <= 0) return email;
            var (name, domain) = (email[..at], email[(at + 1)..]);

            if (Gmail.Contains(domain) || PlusOnly.Contains(domain))
            {
                var plus = name.IndexOf('+');
                if (plus > 0) name = name[..plus];
            }
            if (Gmail.Contains(domain)) (name, domain) = (name.Replace(".", ""), "gmail.com");
            return $"{name}@{domain}";
        }
    }

    // Identity her hesap açılırken (kayıt, Google) bunu çalıştırır: kutu başka bir hesaptaysa yeni hesap açılmaz.
    // Bu kuraldan önce açılmış hesaplara dokunulmaz.
    public class MailboxValidator : IUserValidator<ApplicationUser>
    {
        public async Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user)
        {
            if (string.IsNullOrEmpty(user.Email)) return IdentityResult.Success;

            var key = Mailbox.KeyOf(user.Email);
            if (user.MailboxKey == key) return IdentityResult.Success;

            // Adres birebir aynıysa Identity'nin kendi kontrolü zaten reddeder; ikinci bir mesaj çıkmasın
            var normalized = manager.NormalizeEmail(user.Email);
            if (await manager.Users.AnyAsync(u => u.NormalizedEmail == normalized && u.Id != user.Id)) return IdentityResult.Success;

            if (await manager.Users.AnyAsync(u => u.MailboxKey == key && u.Id != user.Id))
            {
                var existing = await manager.Users.AnyAsync(u => u.Id == user.Id);
                return existing ? IdentityResult.Success : IdentityResult.Failed(new IdentityError
                {
                    Code = "DuplicateMailbox",
                    Description = "Bu e-posta kutusuyla açılmış bir hesap zaten var. O hesapla giriş yapabilirsin."
                });
            }

            user.MailboxKey = key;
            return IdentityResult.Success;
        }
    }
}
