using IELTS_Project.Models;
using Microsoft.AspNetCore.Identity;

namespace IELTS_Project.Services
{
    // Şifre kuralları tek yerde: kayıt ekranındaki açıklama ve doğrulama aynı sabitleri kullanır
    public static class PasswordRules
    {
        public const int MinLength = 8;
        public const string Hint = "En az 8 karakter olmalı ve en az bir harf içermeli.";

        // Tarayıcıdaki doğrulama için (JavaScript \p{L} desteklemediği için harfler açıkça yazıldı)
        public const string ClientPattern = @"^(?=.*[A-Za-zÇĞİÖŞÜçğıöşü]).{8,}$";
    }

    // Şifrede en az bir harf olmalı ("12345678" kabul edilmez). Identity'de bunun hazır ayarı yok:
    // sadece "büyük harf" ya da "küçük harf" zorunluluğu var.
    public class LetterPasswordValidator : IPasswordValidator<ApplicationUser>
    {
        public Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user, string? password)
        {
            if (password != null && password.Any(char.IsLetter))
                return Task.FromResult(IdentityResult.Success);

            return Task.FromResult(IdentityResult.Failed(new IdentityError
            {
                Code = "PasswordRequiresLetter",
                Description = "Şifre en az bir harf içermeli."
            }));
        }
    }

    // Identity'nin İngilizce hata mesajlarının Türkçesi
    public class TurkishIdentityErrorDescriber : IdentityErrorDescriber
    {
        private static IdentityError E(string code, string text) => new() { Code = code, Description = text };

        // Kullanıcı adı olarak e-posta kullanıldığı için iki hata aynı anda gelir; ikisi de aynı mesajı verir
        // (controller tekrarları ayıklar). Mesaj e-posta adresini yazmaz.
        public override IdentityError DuplicateEmail(string email) =>
            E(nameof(DuplicateEmail), "Bu e-posta adresiyle zaten bir hesap var. Giriş yapmayı dene.");
        public override IdentityError DuplicateUserName(string userName) =>
            E(nameof(DuplicateEmail), "Bu e-posta adresiyle zaten bir hesap var. Giriş yapmayı dene.");

        public override IdentityError InvalidEmail(string? email) => E(nameof(InvalidEmail), "Geçerli bir e-posta adresi gir.");
        public override IdentityError InvalidUserName(string? userName) => E(nameof(InvalidEmail), "Geçerli bir e-posta adresi gir.");

        public override IdentityError PasswordTooShort(int length) => E(nameof(PasswordTooShort), $"Şifre en az {length} karakter olmalı.");
        public override IdentityError PasswordRequiresDigit() => E(nameof(PasswordRequiresDigit), "Şifre en az bir rakam içermeli.");
        public override IdentityError PasswordRequiresLower() => E(nameof(PasswordRequiresLower), "Şifre en az bir küçük harf içermeli.");
        public override IdentityError PasswordRequiresUpper() => E(nameof(PasswordRequiresUpper), "Şifre en az bir büyük harf içermeli.");
        public override IdentityError PasswordRequiresNonAlphanumeric() => E(nameof(PasswordRequiresNonAlphanumeric), "Şifre en az bir sembol içermeli.");
        public override IdentityError PasswordRequiresUniqueChars(int uniqueChars) => E(nameof(PasswordRequiresUniqueChars), $"Şifre en az {uniqueChars} farklı karakter içermeli.");
        public override IdentityError PasswordMismatch() => E(nameof(PasswordMismatch), "Şifre yanlış.");

        public override IdentityError LoginAlreadyAssociated() => E(nameof(LoginAlreadyAssociated), "Bu Google hesabı zaten başka bir hesaba bağlı.");
        public override IdentityError UserLockoutNotEnabled() => E(nameof(UserLockoutNotEnabled), "Bu hesap için kilitleme açık değil.");
        public override IdentityError ConcurrencyFailure() => E(nameof(ConcurrencyFailure), "Kayıt aynı anda başka bir yerde değişti. Tekrar dene.");
        public override IdentityError InvalidToken() => E(nameof(InvalidToken), "Bağlantının süresi dolmuş ya da geçersiz.");
        public override IdentityError DefaultError() => E(nameof(DefaultError), "Bir hata oluştu. Lütfen tekrar dene.");
    }
}
