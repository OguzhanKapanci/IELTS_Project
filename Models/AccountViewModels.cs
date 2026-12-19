using System.ComponentModel.DataAnnotations;

namespace IELTS_Project.Models
{
    public class LoginViewModel
    {
        [Required(ErrorMessage = "E-posta adresi zorunludur.")]
        [EmailAddress(ErrorMessage = "Geçerli bir e-posta adresi giriniz.")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Şifre zorunludur.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        public bool RememberMe { get; set; }
    }

    public class RegisterViewModel
    {
        [Required(ErrorMessage = "Ad Soyad alanı zorunludur.")]
        [MaxLength(100, ErrorMessage = "Ad soyad en fazla 100 karakter olabilir.")]
        public string FullName { get; set; } = string.Empty;

        [Required(ErrorMessage = "E-posta adresi zorunludur.")]
        [EmailAddress(ErrorMessage = "Geçerli bir e-posta adresi giriniz.")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Şifre zorunludur.")]
        [MinLength(Services.PasswordRules.MinLength, ErrorMessage = "Şifre en az 8 karakter olmalıdır.")]
        [RegularExpression(Services.PasswordRules.ClientPattern, ErrorMessage = "Şifre en az bir harf içermelidir.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        [Required(ErrorMessage = "Şifre tekrarı zorunludur.")]
        [Compare("Password", ErrorMessage = "Şifreler birbiriyle eşleşmiyor.")]
        [DataType(DataType.Password)]
        public string ConfirmPassword { get; set; } = string.Empty;
    }

    // Hesap silme onayı: şifresi olan şifresini, yalnızca Google ile giren e-posta adresini yazar
    public class DeleteAccountViewModel
    {
        public string? Password { get; set; }
        public string? ConfirmEmail { get; set; }

        // Sayfada göstermek için; formdan okunmaz, sunucu doldurur
        public string Email { get; set; } = string.Empty;
        public bool HasPassword { get; set; }
        public DateTime? PaidUntil { get; set; }
    }

    public class ForgotPasswordViewModel
    {
        [Required(ErrorMessage = "E-posta adresi zorunludur.")]
        [EmailAddress(ErrorMessage = "Geçerli bir e-posta adresi giriniz.")]
        public string Email { get; set; } = string.Empty;
    }

    public class ResetPasswordViewModel
    {
        // E-postadaki bağlantıdan gelir (gizli alanlar)
        [Required]
        public string Email { get; set; } = string.Empty;

        [Required]
        public string Token { get; set; } = string.Empty;

        [Required(ErrorMessage = "Yeni şifre zorunludur.")]
        [MinLength(Services.PasswordRules.MinLength, ErrorMessage = "Şifre en az 8 karakter olmalıdır.")]
        [RegularExpression(Services.PasswordRules.ClientPattern, ErrorMessage = "Şifre en az bir harf içermelidir.")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        [Required(ErrorMessage = "Şifre tekrarı zorunludur.")]
        [Compare("Password", ErrorMessage = "Şifreler birbiriyle eşleşmiyor.")]
        [DataType(DataType.Password)]
        public string ConfirmPassword { get; set; } = string.Empty;
    }
}
