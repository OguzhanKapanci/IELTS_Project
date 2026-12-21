using System.Security.Claims;
using System.Text;
using IELTS_Project.Models;
using IELTS_Project.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace IELTS_Project.Controllers
{
    public class AccountController : Controller
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly ILogger<AccountController> _logger;

        public AccountController(UserManager<ApplicationUser> userManager, SignInManager<ApplicationUser> signInManager,
            ILogger<AccountController> logger)
        {
            _userManager = userManager;
            _signInManager = signInManager;
            _logger = logger;
        }

        // GET /Account/Register
        [HttpGet]
        public async Task<IActionResult> Register(string? returnUrl = null)
        {
            if (User.Identity?.IsAuthenticated == true) return RedirectToLocal(returnUrl);

            await SetAuthViewDataAsync(returnUrl);
            return View();
        }

        // POST /Account/Register  -> hesap henüz açılmaz; e-postaya kod gider, kod sayfasına geçilir
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Register(RegisterViewModel model, [FromServices] RegistrationService registration, string? returnUrl = null)
        {
            if (ModelState.IsValid)
            {
                var (id, errors) = await registration.StartAsync(model, HttpContext.Connection.RemoteIpAddress?.ToString());
                if (id != null)
                {
                    Response.Cookies.Append(PendingCookie, id.Value.ToString("N"), new CookieOptions
                    {
                        HttpOnly = true,
                        Secure = Request.IsHttps,
                        SameSite = SameSiteMode.Lax,
                        IsEssential = true,
                        MaxAge = RegistrationService.Lifetime
                    });
                    return RedirectToAction(nameof(VerifyEmail), new { returnUrl });
                }

                foreach (var message in errors) ModelState.AddModelError(string.Empty, message);
            }

            await SetAuthViewDataAsync(returnUrl);
            return View(model);
        }

        // ---------------- Kayıtta e-posta kodu ----------------

        private const string PendingCookie = "ielts-kayit";   // hangi kaydın kodu beklendiğini tutar

        private async Task<PendingRegistration?> PendingAsync(RegistrationService registration)
            => Guid.TryParseExact(Request.Cookies[PendingCookie], "N", out var id) ? await registration.FindAsync(id) : null;

        // GET /Account/VerifyEmail
        [HttpGet]
        public async Task<IActionResult> VerifyEmail([FromServices] RegistrationService registration, string? returnUrl = null)
        {
            if (User.Identity?.IsAuthenticated == true) return RedirectToLocal(returnUrl);

            var pending = await PendingAsync(registration);
            if (pending == null) return RedirectToAction(nameof(Register), new { returnUrl });

            ViewData["ReturnUrl"] = returnUrl;
            return View(model: pending.Email);
        }

        // POST /Account/VerifyEmail  -> kod doğruysa hesap açılır ve giriş yapılır
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> VerifyEmail(string? code, [FromServices] RegistrationService registration, string? returnUrl = null)
        {
            if (User.Identity?.IsAuthenticated == true) return RedirectToLocal(returnUrl);

            var pending = await PendingAsync(registration);
            if (pending == null) return RedirectToAction(nameof(Register), new { returnUrl });

            var (user, error) = await registration.ConfirmAsync(pending, code);
            if (user == null)
            {
                ViewData["ReturnUrl"] = returnUrl;
                ViewData["CodeError"] = error;
                return View(model: pending.Email);
            }

            Response.Cookies.Delete(PendingCookie);
            await _signInManager.SignInAsync(user, isPersistent: false);
            return RedirectToLocal(returnUrl);
        }

        // POST /Account/ResendCode
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResendCode([FromServices] RegistrationService registration, string? returnUrl = null)
        {
            var pending = await PendingAsync(registration);
            if (pending == null) return RedirectToAction(nameof(Register), new { returnUrl });

            TempData["VerifyInfo"] = await registration.ResendAsync(pending) ?? "Yeni kod gönderildi. Eski kod artık geçersiz.";
            return RedirectToAction(nameof(VerifyEmail), new { returnUrl });
        }

        // GET /Account/Login
        [HttpGet]
        public async Task<IActionResult> Login(string? returnUrl = null)
        {
            if (User.Identity?.IsAuthenticated == true) return RedirectToLocal(returnUrl);

            await SetAuthViewDataAsync(returnUrl);
            return View();
        }

        // POST /Account/Login
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Login(LoginViewModel model, string? returnUrl = null)
        {
            if (ModelState.IsValid)
            {
                // lockoutOnFailure: 5 yanlış denemede hesap 15 dakika kilitlenir (Program.cs)
                var result = await _signInManager.PasswordSignInAsync(
                    model.Email,
                    model.Password,
                    model.RememberMe,
                    lockoutOnFailure: true);

                if (result.Succeeded) return RedirectToLocal(returnUrl);

                ModelState.AddModelError(string.Empty, result.IsLockedOut
                    ? "Çok fazla hatalı deneme yapıldı. Güvenliğin için hesap 15 dakika kilitlendi; sonra tekrar dene."
                    : "E-posta ya da şifre yanlış.");
            }

            await SetAuthViewDataAsync(returnUrl);
            return View(model);
        }

        // POST /Account/Logout
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Logout()
        {
            await _signInManager.SignOutAsync();
            return RedirectToAction("Index", "Home");
        }

        // GET /Account/AccessDenied  -> giriş yapmış ama bu sayfaya yetkisi olmayan kullanıcı
        [HttpGet]
        public IActionResult AccessDenied() => View();

        // ---------------- Hesap silme ----------------

        // GET /Account/Delete
        [Authorize]
        [HttpGet]
        public async Task<IActionResult> Delete()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return RedirectToAction(nameof(Login));
            return View(await DeleteVmAsync(user));
        }

        // POST /Account/Delete  -> onay doğruysa hesabı ve bütün çalışmaları siler (geri alınamaz)
        [Authorize]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(string? password, string? confirmEmail, [FromServices] AccountDeletion deletion)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null) return RedirectToAction(nameof(Login));

            if (await _userManager.HasPasswordAsync(user))
            {
                // Yanlış denemeler girişteki gibi sayılır: açık kalmış bir oturumdan şifre tahmin edilemesin
                var check = await _signInManager.CheckPasswordSignInAsync(user, password ?? "", lockoutOnFailure: true);
                if (!check.Succeeded)
                    ModelState.AddModelError(string.Empty, check.IsLockedOut
                        ? "Çok fazla hatalı deneme yapıldı. 15 dakika sonra tekrar dene."
                        : "Şifre yanlış. Hesabın silinmedi.");
            }
            else if (!string.Equals(confirmEmail?.Trim(), user.Email, StringComparison.OrdinalIgnoreCase))
            {
                ModelState.AddModelError(string.Empty, "E-posta adresi hesabınla aynı değil. Hesabın silinmedi.");
            }

            if (!ModelState.IsValid) return View(await DeleteVmAsync(user));

            if (!await deletion.DeleteAsync(user))
            {
                ModelState.AddModelError(string.Empty, "Hesabın silinemedi. Biraz sonra tekrar dene.");
                return View(await DeleteVmAsync(user));
            }

            await _signInManager.SignOutAsync();
            return RedirectToAction(nameof(Deleted));
        }

        // GET /Account/Deleted
        [HttpGet]
        public IActionResult Deleted() => View();

        private async Task<DeleteAccountViewModel> DeleteVmAsync(ApplicationUser user) => new()
        {
            Email = user.Email ?? "",
            HasPassword = await _userManager.HasPasswordAsync(user),
            PaidUntil = HttpContext.RequestServices.GetRequiredService<MembershipService>().PlanOf(user, DateTime.UtcNow).ExpiresAt
        };

        // ---------------- Google ile giriş ----------------

        // POST /Account/ExternalLogin  -> kullanıcıyı Google'ın giriş sayfasına yollar
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ExternalLogin(string provider, string? returnUrl = null)
        {
            var schemes = await _signInManager.GetExternalAuthenticationSchemesAsync();
            if (!schemes.Any(s => s.Name == provider)) return RedirectToAction(nameof(Login));

            var redirectUrl = Url.Action(nameof(ExternalLoginCallback), new { returnUrl });
            var properties = _signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl);
            return Challenge(properties, provider);
        }

        // GET /Account/ExternalLoginCallback  -> Google kullanıcıyı buraya geri gönderir
        [HttpGet]
        public async Task<IActionResult> ExternalLoginCallback(string? returnUrl = null, string? remoteError = null)
        {
            if (remoteError != null) return LoginWithError("Google ile giriş yapılamadı. Tekrar dene.", returnUrl);

            var info = await _signInManager.GetExternalLoginInfoAsync();
            if (info == null) return LoginWithError("Google ile giriş yapılamadı. Tekrar dene.", returnUrl);

            // Bu Google hesabı daha önce bağlandıysa doğrudan giriş
            var result = await _signInManager.ExternalLoginSignInAsync(info.LoginProvider, info.ProviderKey,
                isPersistent: true, bypassTwoFactor: true);
            if (result.Succeeded) return RedirectToLocal(returnUrl);
            if (result.IsLockedOut)
                return LoginWithError("Hesabın geçici olarak kilitli. 15 dakika sonra tekrar dene.", returnUrl);

            var email = info.Principal.FindFirstValue(ClaimTypes.Email);
            if (string.IsNullOrEmpty(email)) return LoginWithError("Google hesabından e-posta adresi alınamadı.", returnUrl);

            // Aynı e-postayla hesap varsa Google'ı o hesaba bağla, yoksa yeni hesap aç.
            // Google e-posta adresini doğruladığı için hesap e-postası onaylı sayılır.
            // Adres birebir aynı değilse aynı posta kutusunun hesabına da bakılır (ör. noktasız yazılmış Gmail)
            var user = await _userManager.FindByEmailAsync(email);
            if (user == null)
            {
                var key = Mailbox.KeyOf(email);
                user = await _userManager.Users.FirstOrDefaultAsync(u => u.MailboxKey == key);
            }
            if (user == null)
            {
                user = new ApplicationUser
                {
                    UserName = email,
                    Email = email,
                    EmailConfirmed = true,
                    FullName = info.Principal.FindFirstValue(ClaimTypes.Name) ?? string.Empty,
                    CreatedAt = DateTime.UtcNow
                };
                var created = await _userManager.CreateAsync(user);
                if (!created.Succeeded)
                {
                    _logger.LogWarning("Google ile hesap açılamadı: {Errors}", string.Join("; ", created.Errors.Select(e => e.Code)));
                    return LoginWithError("Hesap oluşturulamadı. Tekrar dene.", returnUrl);
                }
            }
            else if (await _userManager.IsLockedOutAsync(user))
            {
                return LoginWithError("Hesabın geçici olarak kilitli. 15 dakika sonra tekrar dene.", returnUrl);
            }
            else if (!user.EmailConfirmed)
            {
                // E-postası hiç doğrulanmamış hesabı başkası, bu e-postayı kullanarak önceden açmış olabilir.
                // Google adresin sahibini doğruladığı için hesap ona geçer: o şifre silinir, e-posta onaylanır.
                if (await _userManager.HasPasswordAsync(user))
                    await _userManager.RemovePasswordAsync(user);
                user.EmailConfirmed = true;
                await _userManager.UpdateAsync(user);
                await _userManager.UpdateSecurityStampAsync(user);
            }

            var linked = await _userManager.AddLoginAsync(user, info);
            if (!linked.Succeeded)
                return LoginWithError(linked.Errors.First().Description, returnUrl);

            await _signInManager.SignInAsync(user, isPersistent: true, info.LoginProvider);
            return RedirectToLocal(returnUrl);
        }

        // ---------------- Şifremi unuttum ----------------

        // GET /Account/ForgotPassword
        [HttpGet]
        public IActionResult ForgotPassword() => View();

        // POST /Account/ForgotPassword
        // Hesap var olsun ya da olmasın aynı sayfa gösterilir: böylece bir e-postanın sitede kayıtlı olup
        // olmadığı bu formdan öğrenilemez.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ForgotPassword(ForgotPasswordViewModel model,
            [FromServices] EmailSender email, [FromServices] IMemoryCache cache,
            [FromServices] IConfiguration config, [FromServices] IWebHostEnvironment env)
        {
            if (!ModelState.IsValid) return View(model);

            var address = model.Email.Trim();
            // Aynı adrese 2 dakikada en fazla bir e-posta (başkasının kutusunu doldurmayı engeller)
            var cooldownKey = "pwreset:" + address.ToLowerInvariant();
            var user = await _userManager.FindByEmailAsync(address);

            // Bağlantıdaki site adresi ayardan gelir. İstekteki adrese güvenilmez: saldırgan onu değiştirip
            // başkasına, kendi sitesine giden gerçek bir sıfırlama bağlantısı gönderebilirdi.
            var baseUrl = config["Site:BaseUrl"];
            if (string.IsNullOrWhiteSpace(baseUrl) && env.IsDevelopment()) baseUrl = $"{Request.Scheme}://{Request.Host}";
            if (string.IsNullOrWhiteSpace(baseUrl))
                _logger.LogError("Site:BaseUrl ayarlanmamış; şifre sıfırlama e-postası gönderilmedi");
            else if (user != null && !cache.TryGetValue(cooldownKey, out _))
            {
                cache.Set(cooldownKey, true, TimeSpan.FromMinutes(2));

                var token = await _userManager.GeneratePasswordResetTokenAsync(user);
                var link = baseUrl.TrimEnd('/') + Url.Action(nameof(ResetPassword), "Account",
                    new { email = user.Email, token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token)) });

                try
                {
                    var (html, text) = ResetEmail(user.FullName, link);
                    await email.SendAsync(user.Email!, "IELTS Practice: şifreni sıfırla", html, text, HttpContext.RequestAborted);
                }
                catch (Exception ex)
                {
                    // Kullanıcıya ayrıntı gösterilmez; sorun logda görünür
                    _logger.LogError(ex, "Şifre sıfırlama e-postası gönderilemedi");
                }
            }

            return View("ForgotPasswordSent", address);
        }

        // GET /Account/ResetPassword?email=...&token=...  (e-postadaki bağlantı)
        [HttpGet]
        public IActionResult ResetPassword(string? email, string? token)
        {
            if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(token)) return RedirectToAction(nameof(ForgotPassword));
            return View(new ResetPasswordViewModel { Email = email, Token = token });
        }

        // POST /Account/ResetPassword
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResetPassword(ResetPasswordViewModel model)
        {
            if (!ModelState.IsValid) return View(model);

            var user = await _userManager.FindByEmailAsync(model.Email);
            string? token = null;
            try { token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(model.Token)); }
            catch (FormatException) { /* bozuk bağlantı: aşağıda geçersiz sayılır */ }

            if (user == null || token == null)
            {
                ModelState.AddModelError(string.Empty, "Bağlantının süresi dolmuş ya da geçersiz. Yeni bir bağlantı iste.");
                return View(model);
            }

            var result = await _userManager.ResetPasswordAsync(user, token, model.Password);
            if (!result.Succeeded)
            {
                foreach (var message in result.Errors.Select(e => e.Description).Distinct())
                    ModelState.AddModelError(string.Empty, message);
                return View(model);
            }

            // Şifresini yenileyen kişi hesabın sahibi: yanlış denemelerden gelen kilidi kaldır.
            // (ResetPasswordAsync güvenlik damgasını da yeniler; başka cihazlardaki oturumlar kapanır.)
            await _userManager.SetLockoutEndDateAsync(user, null);
            await _userManager.ResetAccessFailedCountAsync(user);

            TempData["LoginInfo"] = "Şifren değiştirildi. Yeni şifrenle giriş yapabilirsin.";
            return RedirectToAction(nameof(Login));
        }

        private static (string Html, string Text) ResetEmail(string? fullName, string link)
        {
            var name = string.IsNullOrWhiteSpace(fullName) ? "Merhaba" : "Merhaba " + fullName.Trim();
            var safeName = System.Net.WebUtility.HtmlEncode(name);
            var safeLink = System.Net.WebUtility.HtmlEncode(link);

            var text = $"""
                {name},

                IELTS Practice hesabın için şifre sıfırlama isteği aldık. Yeni şifreni belirlemek için bu bağlantıyı aç:
                {link}

                Bağlantı 1 saat geçerlidir ve yalnızca bir kez kullanılabilir.
                Bu isteği sen yapmadıysan bu e-postayı görmezden gelebilirsin; şifren değişmez.
                """;

            var html = $"""
                <div style="font-family:Georgia,serif;max-width:520px;margin:0 auto;padding:24px;color:#1e180d;background:#fffcf8;border:1px solid #eadcc6;border-radius:10px">
                  <p style="font-size:20px;margin:0 0 16px"><strong>IELTS</strong> <em style="color:#8f5a4c">Practice</em></p>
                  <p style="font-family:Arial,sans-serif;font-size:15px;line-height:1.6">{safeName},</p>
                  <p style="font-family:Arial,sans-serif;font-size:15px;line-height:1.6">Hesabın için şifre sıfırlama isteği aldık. Yeni şifreni belirlemek için aşağıdaki düğmeye tıkla.</p>
                  <p style="margin:24px 0"><a href="{safeLink}" style="display:inline-block;background:#1e180d;color:#fffcf8;text-decoration:none;font-family:Arial,sans-serif;font-weight:bold;padding:12px 22px;border-radius:999px">Yeni şifre belirle</a></p>
                  <p style="font-family:Arial,sans-serif;font-size:13px;line-height:1.6;color:#5e5245">Düğme çalışmazsa bu adresi kopyalayıp tarayıcına yapıştır:<br /><a href="{safeLink}" style="color:#8f5a4c;word-break:break-all">{safeLink}</a></p>
                  <p style="font-family:Arial,sans-serif;font-size:13px;line-height:1.6;color:#5e5245">Bağlantı 1 saat geçerlidir ve yalnızca bir kez kullanılabilir. Bu isteği sen yapmadıysan bu e-postayı görmezden gelebilirsin; şifren değişmez.</p>
                </div>
                """;

            return (html, text);
        }

        // ---------------------------------------------------------------

        // Giriş/kayıt ekranları: geri dönülecek sayfa ve Google düğmesi gösterilsin mi
        private async Task SetAuthViewDataAsync(string? returnUrl)
        {
            ViewData["ReturnUrl"] = returnUrl;
            ViewData["ExternalLogins"] = (await _signInManager.GetExternalAuthenticationSchemesAsync()).ToList();
        }

        private IActionResult LoginWithError(string message, string? returnUrl)
        {
            TempData["LoginError"] = message;
            return RedirectToAction(nameof(Login), new { returnUrl });
        }

        // Sadece bu sitenin içindeki adreslere dön (başka siteye yönlendirme saldırısına karşı)
        private IActionResult RedirectToLocal(string? returnUrl)
            => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)
                ? Redirect(returnUrl)
                : RedirectToAction("Index", "Home");
    }
}
