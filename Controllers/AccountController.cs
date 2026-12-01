using System.Security.Claims;
using IELTS_Project.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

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

        // POST /Account/Register
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Register(RegisterViewModel model, string? returnUrl = null)
        {
            if (ModelState.IsValid)
            {
                var user = new ApplicationUser
                {
                    UserName = model.Email,
                    Email = model.Email,
                    FullName = model.FullName.Trim(),
                    CreatedAt = DateTime.UtcNow
                };

                var result = await _userManager.CreateAsync(user, model.Password);

                if (result.Succeeded)
                {
                    await _signInManager.SignInAsync(user, isPersistent: false);
                    return RedirectToLocal(returnUrl);
                }

                // E-posta hem kullanıcı adı hem e-posta olduğu için aynı hata iki kez gelebilir
                foreach (var message in result.Errors.Select(e => e.Description).Distinct())
                    ModelState.AddModelError(string.Empty, message);
            }

            await SetAuthViewDataAsync(returnUrl);
            return View(model);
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
            var user = await _userManager.FindByEmailAsync(email);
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

            var linked = await _userManager.AddLoginAsync(user, info);
            if (!linked.Succeeded)
                return LoginWithError(linked.Errors.First().Description, returnUrl);

            await _signInManager.SignInAsync(user, isPersistent: true, info.LoginProvider);
            return RedirectToLocal(returnUrl);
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
