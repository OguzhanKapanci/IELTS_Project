using Microsoft.AspNetCore.Mvc;

namespace IELTS_Project.Controllers
{
    // IELTS rehberi: sınavın formatı ve dört bölümün taktikleri. Giriş yapmadan da okunur.
    public class GuideController : Controller
    {
        // GET /Rehber
        [HttpGet("Rehber")]
        public IActionResult Index()
        {
            ViewData["Title"] = "IELTS rehberi";
            return View();
        }
    }
}
