using IELTS_Project.Models;
using IELTS_Project.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace IELTS_Project.Controllers
{
    // Yönetim sayfalarının ortak kontrolü. Yönetici olmayana sayfa yokmuş gibi davranır.
    [Authorize]
    public abstract class AdminControllerBase : Controller
    {
        // Bu denetleyicilerdeki her istekten önce çalışır; yeni bir sayfa eklenince kontrol unutulmaz
        public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            var services = context.HttpContext.RequestServices;
            var user = await services.GetRequiredService<UserManager<ApplicationUser>>().GetUserAsync(User);
            if (!services.GetRequiredService<AdminAccess>().CanManage(user, User))
            {
                context.Result = NotFound();
                return;
            }
            Response.Headers.CacheControl = "no-store"; // kullanıcı bilgileri tarayıcıda ya da arada saklanmasın
            await next();
        }
    }

    // Yönetim: genel durum, kullanıcılar ve elle plan verme
    public class AdminController : AdminControllerBase
    {
        private readonly AdminService _admin;
        private readonly AdminAccess _access;
        private readonly UserManager<ApplicationUser> _users;

        public AdminController(AdminService admin, AdminAccess access, UserManager<ApplicationUser> users)
        {
            _admin = admin;
            _access = access;
            _users = users;
        }

        // GET /Yonetim
        [HttpGet("Yonetim")]
        public async Task<IActionResult> Index(string? ara = null, MembershipPlan? plan = null, int sayfa = 1)
            => View(await _admin.OverviewAsync(ara, plan, sayfa));

        // GET /Yonetim/Kullanici/{id}
        [HttpGet("Yonetim/Kullanici/{id}")]
        public async Task<IActionResult> UserDetail(string id)
        {
            var vm = await _admin.UserAsync(id);
            return vm == null ? NotFound() : View(vm);
        }

        // GET /Yonetim/Hatalar
        [HttpGet("Yonetim/Hatalar")]
        public async Task<IActionResult> Errors(int sayfa = 1) => View(await _admin.ErrorsAsync(sayfa));

        // POST /Yonetim/HataSil  -> düzeltilen hatayı listeden kaldırır; yeniden olursa yeni kayıt açılır
        [HttpPost("Yonetim/HataSil")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteError(int id)
        {
            await _admin.DeleteErrorAsync(id);
            TempData["AdminOk"] = "Kayıt listeden kaldırıldı.";
            return RedirectToAction(nameof(Errors));
        }

        // POST /Yonetim/PlanVer
        [HttpPost("Yonetim/PlanVer")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetPlan(string id, MembershipPlan? plan, int months)
        {
            var error = plan == null ? "Geçerli bir plan seç." : await _admin.SetPlanAsync(id, plan.Value, months, _users.GetUserId(User)!);
            TempData[error == null ? "AdminOk" : "AdminError"] = error ?? "Plan güncellendi.";
            return RedirectToAction(nameof(UserDetail), new { id });
        }

        // POST /Yonetim/KullaniciSil  -> kullanıcının e-postası aynen yazılmadan silinmez (geri alınamaz)
        [HttpPost("Yonetim/KullaniciSil")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteUser(string id, string? confirmEmail,
            [FromServices] AccountDeletion deletion, [FromServices] ILogger<AdminController> logger)
        {
            var user = await _users.FindByIdAsync(id ?? "");
            if (user == null) return NotFound();

            var error = _access.IsAdmin(user) ? "Yönetici hesabı buradan silinemez."
                : !string.Equals(confirmEmail?.Trim(), user.Email, StringComparison.OrdinalIgnoreCase)
                    ? "Yazdığın e-posta bu kullanıcınınkiyle aynı değil. Hesap silinmedi."
                : await deletion.DeleteAsync(user) ? null
                : "Hesap silinemedi. Biraz sonra tekrar dene.";

            if (error != null)
            {
                TempData["AdminError"] = error;
                return RedirectToAction(nameof(UserDetail), new { id });
            }

            logger.LogInformation("Hesap yönetici tarafından silindi: kullanıcı {UserId}, yönetici {AdminId}", id, _users.GetUserId(User));
            TempData["AdminOk"] = "Kullanıcı ve bütün verileri silindi.";
            return RedirectToAction(nameof(Index));
        }
    }
}
