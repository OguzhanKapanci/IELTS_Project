using System.Security.Claims;
using IELTS_Project.Models;

namespace IELTS_Project.Services
{
    // Yönetici hesabı gizli ayardan gelir (koda yazılmaz), birden çoksa virgülle ayrılır:
    //   dotnet user-secrets set "Admin:Email" "adres@ornek.com"
    // Yönetici, yönetim sayfalarını görür ve bütün haklarda sınırsızdır (MembershipService).
    public class AdminAccess
    {
        private readonly IConfiguration _config;

        public AdminAccess(IConfiguration config) => _config = config;

        // E-postası doğrulanmamış hesap yönetici sayılmaz: yoksa bu adresle ilk kayıt olan herkes yönetici olurdu.
        // (Google ile girince e-posta doğrulanmış olur.)
        public bool IsAdmin(ApplicationUser? user)
        {
            if (user?.Email == null || !user.EmailConfirmed) return false;
            return (_config["Admin:Email"] ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Contains(user.Email, StringComparer.OrdinalIgnoreCase);
        }

        // Yönetim sayfalarını açabilir mi: hesap yönetici olmalı ve bu oturum Google ile açılmış olmalı.
        // Böylece hesaba sonradan şifre konsa ya da şifre ele geçse bile şifreyle girilen oturum yönetimi göremez.
        public bool CanManage(ApplicationUser? user, ClaimsPrincipal session)
            => IsAdmin(user) && session.HasClaim(ClaimTypes.AuthenticationMethod, "Google");

        // Oturum belirli aralıklarla yenilenirken "Google ile girildi" bilgisi kaybolmasın (Program.cs)
        public static void KeepSignInMethod(ClaimsPrincipal? current, ClaimsPrincipal? renewed)
        {
            var method = current?.FindFirst(ClaimTypes.AuthenticationMethod);
            if (method != null && renewed?.Identity is ClaimsIdentity identity && !identity.HasClaim(c => c.Type == method.Type))
                identity.AddClaim(new Claim(method.Type, method.Value));
        }
    }
}
