using System.ComponentModel.DataAnnotations.Schema;

namespace IELTS_Project.Models
{
    public enum AiUsageKind { WritingTask, SpeakingSession, SpeakingGrading, StudyPlan, WritingOverall }

    // OpenAI'ye giden her ücretli istek için bir satır (günlük harcama sınırı bunları toplar).
    // Kullanıcı bilgisi tutulmaz; hesap silinse de o günün harcaması doğru kalır.
    public class AiUsage
    {
        public int Id { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public AiUsageKind Kind { get; set; }

        [Column(TypeName = "decimal(9,4)")]
        public decimal Cost { get; set; }   // dolar, tahmini
    }
}
