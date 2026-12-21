using System.Security.Claims;
using IELTS_Project.Services;
using Microsoft.AspNetCore.Mvc;

namespace IELTS_Project.Controllers
{
    public class HomeController : Controller
    {
        private readonly ProgressService _progress;

        public HomeController(ProgressService progress)
        {
            _progress = progress;
        }

        // Giriş yapmış kullanıcıya ana sayfada panel özeti (bandlar, eksik bölümler, çalışma planı) gösterilir.
        // Bu sadece veritabanını okur; yapay zekâya istek gitmez.
        public async Task<IActionResult> Index()
        {
            if (User.Identity?.IsAuthenticated != true) return View(model: null);

            var vm = await _progress.BuildAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
            return View(vm);
        }

        // Yakalanmamış bir hatadan sonra gösterilen sayfa (Program.cs, UseExceptionHandler). Hata bir form gönderirken
        // çıktıysa buraya POST ile gelinir, o yüzden istek türü kısıtlanmaz.
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error() => View();
    }
}
