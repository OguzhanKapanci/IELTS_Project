using IELTS_Project.Models;

namespace IELTS_Project.Services
{
    // Kelime defteri: aralıklı tekrar kuralları (anlamlar sözlükten gelir, bkz. GlossaryService)
    public class VocabularyService
    {
        // Leitner kutuları: bilinen kelime bir üst kutuya geçer ve daha seyrek sorulur
        //   kutu 1 -> 1 gün, 2 -> 3 gün, 3 -> 7 gün (3 = öğrenildi)
        //   Eskiden 4 kutuydu; 4. kutudaki eski kelimeler de öğrenilmiş sayılır (Box >= LearnedBox).
        public const int LearnedBox = 3;
        private static readonly TimeSpan[] Intervals =
        {
            TimeSpan.Zero, TimeSpan.FromDays(1), TimeSpan.FromDays(3), TimeSpan.FromDays(7)
        };

        public const int MaxTermLength = 60;
        public const int MaxTermWords = 6;

        public static string KeyOf(string term) => string.Join(' ', term.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

        // Tekrar kartının sonucu:
        //  "learned": yeni kelime ilk kez anlamıyla gösterildi -> 1. kutu, yarın sorulur
        //  "knew":    sorulan kelimeyi bildi -> bir üst kutu, daha seyrek sorulur
        //  "forgot":  bilemedi -> 1. kutuya döner, yarın tekrar sorulur (aynı oturumda tekrar gösterilmez)
        public static void ApplyAnswer(VocabularyEntry e, string result)
        {
            var now = DateTime.UtcNow;
            e.Box = result switch
            {
                "knew" => Math.Min(Math.Max(e.Box, 1) + 1, LearnedBox),
                _ => 1
            };
            e.NextReviewAt = now + Intervals[e.Box];
            e.LastReviewedAt = now;
        }
    }
}
