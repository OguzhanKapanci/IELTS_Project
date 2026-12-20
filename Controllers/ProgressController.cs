using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Claims;
using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.Services;
using IELTS_Project.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Controllers
{
    // "İlerlemem" paneli: hedef puan, bölüm bandları, zayıf noktalar, son denemeler ve yapay zekâ çalışma planı
    [Authorize]
    public class ProgressController : Controller
    {
        // Aynı kullanıcı düğmeye iki kez basarsa iki plan (iki ücret) oluşmasın
        private static readonly ConcurrentDictionary<string, byte> Generating = new();

        private readonly AppDbContext _db;
        private readonly ProgressService _progress;
        private readonly StudyPlanGenerator _planner;
        private readonly ILogger<ProgressController> _logger;

        public ProgressController(AppDbContext db, ProgressService progress, StudyPlanGenerator planner, ILogger<ProgressController> logger)
        {
            _db = db;
            _progress = progress;
            _planner = planner;
            _logger = logger;
        }

        private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        // GET /Progress
        public async Task<IActionResult> Index()
        {
            var vm = await _progress.BuildAsync(UserId);
            // Plan hâlâ hazırlanıyorsa (ör. kullanıcı sayfadan çıkıp geri döndüyse) düğme kapalı, bilgi notu görünür
            if (Generating.ContainsKey(UserId))
            {
                vm.CanCreatePlan = false;
                vm.PlanHint = "Planın hazırlanıyor. Birkaç saniye sonra sayfayı yenile; plan hazır olunca burada görünecek.";
            }
            return View(vm);
        }

        // POST /Progress/Target  -> hedef band (boş gönderilirse hedef kaldırılır)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Target(string? targetBand)
        {
            var user = await _db.Users.FirstAsync(u => u.Id == UserId);

            if (string.IsNullOrWhiteSpace(targetBand))
            {
                user.TargetBand = null;
            }
            else if (double.TryParse(targetBand, NumberStyles.Number, CultureInfo.InvariantCulture, out var band)
                     && band >= 4 && band <= 9 && band * 2 == Math.Floor(band * 2))
            {
                user.TargetBand = band;
            }
            else
            {
                return BadRequest();
            }

            await _db.SaveChangesAsync();
            return RedirectToAction(nameof(Index));
        }

        // POST /Progress/Plan  -> yapay zekâ çalışma planı oluşturur. Sadece kullanıcı düğmeye basınca çalışır (otomatik değil).
        // Kural ProgressService'te: ilk plan için her bölümden bir test, sonra 7 gün + en az bir yeni test.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Plan()
        {
            // İstek, kullanıcı sayfadan çıksa da (bağlantı kopsa da) sonuna kadar çalışır ve plan kaydedilir:
            // OpenAI iptal edilen isteği de ücretlendirir, yarıda kesmek sadece parayı boşa harcar.
            // Süre sınırını OpenAIClient'ın HttpClient zaman aşımı koyar.
            var ct = CancellationToken.None;
            var userId = UserId;
            if (!Generating.TryAdd(userId, 0))
                return RedirectToAction(nameof(Index), null, "plan");

            try
            {
                var vm = await _progress.BuildAsync(userId);
                if (!vm.CanCreatePlan)
                {
                    TempData["PlanError"] = vm.PlanHint;
                    return RedirectToAction(nameof(Index), null, "plan");
                }

                var (summary, testQueue) = await _progress.PlanInputAsync(userId, vm);
                var content = await _planner.CreateAsync(summary, testQueue, ct);

                _db.StudyPlans.Add(new StudyPlan
                {
                    UserId = userId,
                    CreatedAt = DateTime.UtcNow,
                    BasedOnAttempts = vm.SubmittedCount,
                    ContentJson = ProgressService.SerializePlan(content)
                });
                await _db.SaveChangesAsync(ct);
            }
            catch (AiBudgetException)
            {
                TempData["PlanError"] = "Bugünkü yapay zekâ kapasitemiz doldu. Planını yarın oluşturabilirsin.";
            }
            catch (GradingException ex)
            {
                _logger.LogWarning("Çalışma planı oluşturulamadı: {Message}", ex.Message);
                TempData["PlanError"] = "Plan şu an oluşturulamadı. Birkaç dakika sonra tekrar dene.";
            }
            finally
            {
                Generating.TryRemove(userId, out _);
            }

            return RedirectToAction(nameof(Index), null, "plan");
        }
    }
}
