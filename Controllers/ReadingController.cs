using IELTS_Project.Data;
using IELTS_Project.Models;

namespace IELTS_Project.Controllers
{
    // Tüm akış ExamControllerBase'de. Burada sadece Reading'e özel metinler var.
    public class ReadingController : ExamControllerBase
    {
        public ReadingController(AppDbContext db) : base(db) { }

        protected override ExamSkill Skill => ExamSkill.Reading;
        protected override string Kicker => "Bölüm II";
        protected override string Description =>
            "Her test 3 passage ve 40 sorudan oluşur, süre 60 dakikadır. Metin solda, sorular sağda. " +
            "Süre dolduğunda cevapların otomatik olarak gönderilir. Metni seçip vurgulayabilir ve not ekleyebilirsin.";
    }
}
