using Microsoft.AspNetCore.Mvc;

namespace IELTS_Project.Controllers
{
    // Yasal sayfalar: gizlilik politikası, KVKK aydınlatma metni, kullanım şartları. Giriş yapmadan da okunur.
    //
    // Site sahibinin adı ve iletişim bilgisi appsettings.json -> "Legal" bölümünden gelir. Boş bırakılan bilgi
    // sayfada "[yayından önce eklenecek]" diye görünür; yayına çıkmadan hepsi doldurulmalı.
    // Toplanan veri ya da kullanılan servis değişirse (yeni bir analiz aracı, ödeme sistemi...) metinler de güncellenmeli.
    public class LegalController : Controller
    {
        [HttpGet("Gizlilik")]
        public IActionResult Privacy() => View();

        [HttpGet("KVKK")]
        public IActionResult Kvkk() => View();

        [HttpGet("KullanimSartlari")]
        public IActionResult Terms() => View();
    }
}
