using System.Text.Json;
using System.Text.RegularExpressions;

namespace IELTS_Project.Services
{
    public static class ReadingScoring
    {
        // Academic Reading: 40 soruda doğru sayısı -> band puanı (yaygın kullanılan resmi olmayan tablo)
        private static readonly (int MinCorrect, double Band)[] AcademicTable =
        {
            (39, 9.0), (37, 8.5), (35, 8.0), (33, 7.5), (30, 7.0), (27, 6.5),
            (23, 6.0), (19, 5.5), (15, 5.0), (13, 4.5), (10, 4.0), (8, 3.5),
            (6, 3.0), (4, 2.5), (3, 2.0), (2, 1.5), (1, 1.0)
        };

        public static double ToBand(int correct, int totalQuestions)
        {
            // Test 40 sorudan farklıysa doğru sayısını 40'a ölçekle
            if (totalQuestions > 0 && totalQuestions != 40)
                correct = (int)Math.Round(correct * 40.0 / totalQuestions);

            foreach (var (min, band) in AcademicTable)
                if (correct >= min) return band;
            return 0;
        }

        // Kullanıcının cevabını doğru cevap(lar)la karşılaştırır.
        // Büyük/küçük harf, baştaki/sondaki boşluk ve noktalama farkı önemsenmez.
        public static bool IsCorrect(string? userAnswer, string answer, string acceptedAnswersJson)
        {
            var user = Normalize(userAnswer);
            if (user.Length == 0) return false;

            var accepted = new List<string> { answer };
            try
            {
                accepted.AddRange(JsonSerializer.Deserialize<List<string>>(acceptedAnswersJson) ?? new());
            }
            catch (JsonException)
            {
                // Bozuk JSON varsa yalnızca ana cevaba göre kontrol et
            }

            return accepted.Any(a => Normalize(a) == user);
        }

        private static string Normalize(string? value)
        {
            var s = (value ?? string.Empty).Trim().ToLowerInvariant();
            s = Regex.Replace(s, @"\s+", " ");
            return s.Trim('.', ',', ';', ':', '!', '?', '"', '\'', ' ');
        }
    }
}
