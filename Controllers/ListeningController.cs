using IELTS_Project.Data;
using IELTS_Project.Models;

namespace IELTS_Project.Controllers
{
    // Tüm akış ExamControllerBase'de. Burada sadece Listening'e özel metinler var.
    public class ListeningController : ExamControllerBase
    {
        public ListeningController(AppDbContext db) : base(db) { }

        protected override ExamSkill Skill => ExamSkill.Listening;
        protected override string Kicker => "Bölüm II";
        protected override string Description =>
            "Her test 4 bölüm ve 40 sorudan oluşur. Kayıt yalnızca bir kez dinlenir; durdurulamaz ve geri sarılamaz. " +
            "Kulaklık kullanmanızı öneririz. Soruları okurken önemli yerleri seçip vurgulayabilir ve not ekleyebilirsin.";
    }
}
