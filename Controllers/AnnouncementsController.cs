using System.Security.Claims;
using IELTS_Project.Services;
using Microsoft.AspNetCore.Mvc;

namespace IELTS_Project.Controllers
{
    // Duyurular: herkes okuyabilir. Yazma ve kaldırma Yönetim > Duyurular'da.
    public class AnnouncementsController : Controller
    {
        // GET /Duyurular
        [HttpGet("Duyurular")]
        public async Task<IActionResult> Index([FromServices] AnnouncementService announcements)
        {
            var list = await announcements.CurrentAsync();
            if (User.FindFirstValue(ClaimTypes.NameIdentifier) is string userId) await announcements.MarkSeenAsync(userId, list);
            return View(list);
        }
    }
}
