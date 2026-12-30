using IELTS_Project.Models;
using IELTS_Project.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace IELTS_Project.Controllers
{
    // Soru ve görüşler: kullanıcı yazar, yönetici okuyup yanıtlar
    [Authorize]
    public class FeedbackController : Controller
    {
        private readonly FeedbackService _feedback;
        private readonly AdminAccess _access;
        private readonly UserManager<ApplicationUser> _users;

        public FeedbackController(FeedbackService feedback, AdminAccess access, UserManager<ApplicationUser> users)
        {
            _feedback = feedback;
            _access = access;
            _users = users;
        }

        // GET /GeriBildirim  (?deneme=12: sonuç sayfasındaki "Hata bildir")
        [HttpGet("GeriBildirim")]
        public async Task<IActionResult> Index(int? deneme = null)
        {
            var userId = _users.GetUserId(User)!;
            var vm = new FeedbackPageVm { Mine = await _feedback.MineAsync(userId) };
            await _feedback.MarkRepliesSeenAsync(userId);

            vm.Test = await _feedback.ReportedTestAsync(userId, deneme);
            if (vm.Test != null) vm.Input = new FeedbackInput { Kind = FeedbackKind.TestError, AttemptId = deneme };
            return View(vm);
        }

        // POST /GeriBildirim
        [HttpPost("GeriBildirim")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Index([Bind(Prefix = "Input")] FeedbackInput input)
        {
            var userId = _users.GetUserId(User)!;

            var test = await _feedback.ReportedTestAsync(userId, input.AttemptId);
            if (FeedbackService.MessageText(input, test).Length > Feedback.MaxMessage)
                ModelState.TryAddModelError("Input.Message", "Mesajın biraz uzun, kısaltıp tekrar gönder.");

            if (ModelState.IsValid)
            {
                if (await _feedback.AddAsync(userId, input, test))
                {
                    TempData["FeedbackSent"] = true;
                    return RedirectToAction(nameof(Index));
                }
                ModelState.AddModelError(string.Empty,
                    $"Bir günde en fazla {FeedbackService.DailyLimit} mesaj gönderebilirsin. Yarın tekrar yazabilirsin.");
            }

            return View(new FeedbackPageVm { Input = input, Test = test, Mine = await _feedback.MineAsync(userId) });
        }

        // GET /GeriBildirim/Yonetim  (yönetici değilse sayfa yokmuş gibi davranır)
        [HttpGet("GeriBildirim/Yonetim")]
        public async Task<IActionResult> Admin(bool hepsi = false, FeedbackKind? tur = null, int sayfa = 1)
        {
            if (!await IsAdminAsync()) return NotFound();
            return View(await _feedback.ListAsync(hepsi, tur, sayfa));
        }

        // POST /GeriBildirim/Yanitla
        [HttpPost("GeriBildirim/Yanitla")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Handle(int id, string? reply, bool hepsi = false, FeedbackKind? tur = null, int sayfa = 1)
        {
            if (!await IsAdminAsync()) return NotFound();

            if (reply?.Length > Feedback.MaxMessage)
                TempData["FeedbackError"] = $"Yanıt en fazla {Feedback.MaxMessage} karakter olabilir; kaydedilmedi.";
            else
                await _feedback.HandleAsync(id, reply);

            return RedirectToAction(nameof(Admin), new { hepsi, tur, sayfa });
        }

        private async Task<bool> IsAdminAsync() => _access.CanManage(await _users.GetUserAsync(User), User);
    }
}
