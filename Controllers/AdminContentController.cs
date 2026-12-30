using IELTS_Project.Models;
using IELTS_Project.Services;
using IELTS_Project.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace IELTS_Project.Controllers
{
    // Yönetim: yayındaki testleri düzeltme ve gizleme, site duyurusu. Yönetici kontrolü AdminControllerBase'te.
    public class AdminContentController : AdminControllerBase
    {
        private readonly ContentFixService _fixes;
        private readonly AnnouncementService _announcements;

        public AdminContentController(ContentFixService fixes, AnnouncementService announcements)
        {
            _fixes = fixes;
            _announcements = announcements;
        }

        // GET /Yonetim/Testler
        [HttpGet("Yonetim/Testler")]
        public async Task<IActionResult> Tests(ExamSkill bolum = ExamSkill.Listening) => View(await _fixes.TestsAsync(bolum));

        // GET /Yonetim/Testler/5?bolum=2  -> bir bölümün metni, soruları ve cevapları
        [HttpGet("Yonetim/Testler/{id:int}")]
        public async Task<IActionResult> Part(int id, int bolum = 1)
        {
            var vm = await _fixes.PartAsync(id, bolum);
            return vm == null ? NotFound() : View(vm);
        }

        // GET /Yonetim/TestBul?konu=Reading Test 3 · Soru 12  (Gelen mesajlar'daki hata bildirimlerinden)
        [HttpGet("Yonetim/TestBul")]
        public async Task<IActionResult> Find(string? konu)
        {
            if (await _fixes.FindAsync(konu) is not { } found)
            {
                TempData["AdminError"] = "Bu test bulunamadı.";
                return RedirectToAction(nameof(Tests));
            }
            return RedirectToAction(nameof(Part), null, new { id = found.TestId, bolum = found.Part }, found.Question == null ? null : $"q{found.Question}");
        }

        // POST /Yonetim/Duzelt
        [HttpPost("Yonetim/Duzelt")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save(AdminFixInput input, int testId, int part)
        {
            var result = await _fixes.SaveAsync(input);
            Report(result, "Düzeltme kaydedildi ve yayında.");
            TempData["AdminItem"] = input.Key; // mesaj, düzeltilen yerin yanında gösterilir
            return RedirectToAction(nameof(Part), null, new { id = testId, bolum = part }, input.Key);
        }

        // POST /Yonetim/DuzeltmeGeriAl
        [HttpPost("Yonetim/DuzeltmeGeriAl")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Undo(int id, ExamSkill bolum)
        {
            if (await _fixes.UndoAsync(id) is { } undone) Report(undone.Result, "Düzeltme geri alındı, eski hali yayında.");
            return RedirectToAction(nameof(Tests), new { bolum });
        }

        // POST /Yonetim/TestGizle
        [HttpPost("Yonetim/TestGizle")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Hide(int id, bool hidden, ExamSkill bolum)
        {
            if (!await _fixes.SetHiddenAsync(id, hidden)) return NotFound();
            TempData["AdminOk"] = hidden
                ? "Test gizlendi. Yeni çözen olamaz; çözmeye başlamış olanlar bitirebilir, eski sonuçlar açılır."
                : "Test yeniden yayında.";
            return RedirectToAction(nameof(Tests), new { bolum });
        }

        // GET /Yonetim/Duyuru
        [HttpGet("Yonetim/Duyuru")]
        public async Task<IActionResult> Announcement()
        {
            return View(await _announcements.CurrentAsync());
        }

        // POST /Yonetim/Duyuru
        [HttpPost("Yonetim/Duyuru")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Announcement(string? text, int? days)
        {
            text = System.Text.RegularExpressions.Regex.Replace(text ?? "", @"\s+", " ").Trim();
            if (text.Length is 0 or > SiteAnnouncement.MaxText)
                TempData["AdminError"] = text.Length == 0 ? "Duyuru metnini yaz." : $"Duyuru en fazla {SiteAnnouncement.MaxText} karakter olabilir.";
            else
            {
                await _announcements.AddAsync(text, days is > 0 and <= 60 ? days : null);
                TempData["AdminOk"] = "Duyuru yayında.";
            }
            return RedirectToAction(nameof(Announcement));
        }

        // POST /Yonetim/DuyuruKaldir
        [HttpPost("Yonetim/DuyuruKaldir")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RemoveAnnouncement(int id)
        {
            await _announcements.RemoveAsync(id);
            TempData["AdminOk"] = "Duyuru kaldırıldı.";
            return RedirectToAction(nameof(Announcement));
        }

        private void Report(ContentFixService.Outcome result, string done)
        {
            if (result.Error != null) TempData["AdminError"] = result.Error;
            else if (!result.Changed) TempData["AdminOk"] = "Bir değişiklik yapmadın, kaydedilecek bir şey yok.";
            else TempData["AdminOk"] = done + (result.Raised > 0 ? $" Eski denemeler yeniden puanlandı: {result.Raised} denemenin puanı yükseldi." : "");
        }
    }
}
