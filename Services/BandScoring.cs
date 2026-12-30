using System.Text.Json;
using System.Text.RegularExpressions;
using IELTS_Project.Models;

namespace IELTS_Project.Services
{
    public static class BandScoring
    {
        // 40 soruda doğru sayısı -> band puanı (yaygın kullanılan, resmi olmayan dönüşüm tabloları)
        private static readonly (int MinCorrect, double Band)[] AcademicReading =
        {
            (39, 9.0), (37, 8.5), (35, 8.0), (33, 7.5), (30, 7.0), (27, 6.5),
            (23, 6.0), (19, 5.5), (15, 5.0), (13, 4.5), (10, 4.0), (8, 3.5),
            (6, 3.0), (4, 2.5), (3, 2.0), (2, 1.5), (1, 1.0)
        };

        private static readonly (int MinCorrect, double Band)[] Listening =
        {
            (39, 9.0), (37, 8.5), (35, 8.0), (32, 7.5), (30, 7.0), (26, 6.5),
            (23, 6.0), (18, 5.5), (16, 5.0), (13, 4.5), (10, 4.0), (8, 3.5),
            (6, 3.0), (4, 2.5), (3, 2.0), (2, 1.5), (1, 1.0)
        };

        public static double ToBand(ExamSkill skill, int correct, int totalQuestions)
        {
            // Test 40 sorudan farklıysa doğru sayısını 40'a ölçekle
            if (totalQuestions > 0 && totalQuestions != 40)
                correct = (int)Math.Round(correct * 40.0 / totalQuestions);

            var table = skill == ExamSkill.Listening ? Listening : AcademicReading;
            foreach (var (min, band) in table)
                if (correct >= min) return band;
            return 0;
        }

        // IELTS yuvarlaması: en yakın yarım banda (6.25 -> 6.5, 6.75 -> 7.0, 6.1 -> 6.0)
        public static double RoundHalf(double value) => Math.Floor(value * 2 + 0.5) / 2;

        // Bir Writing görevinin bandı: dört kriterin ortalaması
        public static double WritingTaskBand(double task, double coherence, double lexical, double grammar, double lengthPenalty = 0)
            => Math.Max(0, RoundHalf((task + coherence + lexical + grammar) / 4) - lengthPenalty);

        // Kelime sınırının altındaki yazıya görevin bandından kesin kesinti (sorudan kopyalanan kelimeler sayılmaz).
        // Eksik oranı: %10'a kadar 0.5 · %20'ye kadar 1 · üçte bire kadar 1.5 · daha fazlası 2 band.
        // Task 2 (250): 225–249 → 0.5, 200–224 → 1, 167–199 → 1.5, altı → 2. Task 1 (150): 135–149, 120–134, 100–119, altı.
        public static double WritingLengthPenalty(int countedWords, int minWords)
        {
            if (minWords <= 0 || countedWords >= minWords) return 0;
            var shortfall = (minWords - countedWords) / (double)minWords;
            return shortfall <= 0.10 ? 0.5
                 : shortfall <= 0.20 ? 1.0
                 : shortfall <= 1.0 / 3 + 1e-9 ? 1.5
                 : 2.0;
        }

        // Genel Speaking bandı. Resmi IELTS'te dört kriter eşit ağırlıklıdır; biz telaffuzu yarım ağırlıkla sayıyoruz,
        // çünkü sesi değil yazıya dökülmüş metni değerlendiriyoruz ve telaffuz puanı sadece tahmindir.
        public const double PronunciationWeight = 0.5;

        public static double SpeakingOverall(double fluency, double lexical, double grammar, double pronunciation)
            => RoundHalf((fluency + lexical + grammar + PronunciationWeight * pronunciation) / (3 + PronunciationWeight));

        // Genel Writing bandı: Task 2 iki kat ağırlıklı
        public static double WritingOverall(double task1, double task2) => RoundHalf((task1 + 2 * task2) / 3);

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

        // Bir soru grubunun cevaplarını işaretler (sorularla aynı sırada doğru/yanlış).
        // Choose TWO letters: cevapların sırası önemsiz, doğru harflerin her biri bir puan.
        public static List<bool> MarkGroup(QuestionType type, IReadOnlyList<Question> questions, IReadOnlyList<string?> given)
        {
            if (type != QuestionType.ChooseMultiple)
                return questions.Select((q, i) => IsCorrect(given[i], q.Answer, q.AcceptedAnswersJson)).ToList();

            var unused = questions.Select(q => q.Answer.Trim().ToUpperInvariant()).ToList();
            return given.Select(g => !string.IsNullOrWhiteSpace(g) && unused.Remove(g.Trim().ToUpperInvariant())).ToList();
        }

        private static string Normalize(string? value)
        {
            var s = (value ?? string.Empty).Trim().ToLowerInvariant();
            s = Regex.Replace(s, @"\s+", " ");
            return s.Trim('.', ',', ';', ':', '!', '?', '"', '\'', ' ');
        }
    }
}
