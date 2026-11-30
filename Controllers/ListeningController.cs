using IELTS_Project.Data;
using IELTS_Project.Models;

namespace IELTS_Project.Controllers
{
    // TÃ¼m akÄ±ÅŸ ExamControllerBase'de. Burada sadece Listening'e Ã¶zel metinler var.
    public class ListeningController : ExamControllerBase
    {
        public ListeningController(AppDbContext db) : base(db) { }

        protected override ExamSkill Skill => ExamSkill.Listening;
        protected override string Kicker => "Bölüm II";
        protected override string Description =>
            "Her test 4 bölüm ve 40 sorudan oluşur. Kayıt yalnızca bir kez dinlenir; durdurulamaz ve geri sarılamaz. " +
            "Kulaklık kullanmanızı öneririz.";
    }
}
