using IELTS_Project.ViewModels;

namespace IELTS_Project.Services
{
    // Writing sınavında sürenin yetip yetmediği. Yapay zekânın tahminine bırakılmaz, sınavın kendi sayacından hesaplanır.
    //  RanOut: süre dolduğu için sınav kendiliğinden gönderildi (ya da son saniyelerde bitti)
    //  Unfinished: yarım kalan görevler (kelime sınırının altında ya da süre dolduğunda cümlesi yarıda kalmış)
    public record WritingTime(bool Known, bool RanOut, int UsedMinutes, int LeftMinutes, List<WritingOverallTask> Unfinished)
    {
        private const int RanOutMarginSeconds = 20;

        // Bu kadar ya da daha çok süre kalmışken eksik yazı gönderen öğrenciye kalan süre hatırlatılır
        private const int EarlyMinutes = 5;

        public static WritingTime Check(int usedSeconds, int totalMinutes, IReadOnlyList<WritingOverallTask> tasks)
        {
            var left = Math.Max(0, totalMinutes * 60 - usedSeconds);
            var ranOut = left <= RanOutMarginSeconds;
            var unfinished = tasks.Where(t => t.WordCount < t.Def.MinWords || ranOut && EndsMidSentence(t.Text)).ToList();
            return new WritingTime(usedSeconds > 0, ranOut, Math.Min(totalMinutes, usedSeconds / 60), left / 60, unfinished);
        }

        public static bool EndsMidSentence(string text)
        {
            var end = text.TrimEnd().TrimEnd('"', '\'', '”', '’', ')');
            return end.Length > 0 && end[^1] is not ('.' or '!' or '?' or '…');
        }

        // Sonuç sayfasında öğrenciye gösterilen not; söylenecek bir şey yoksa null
        public string? StudentNote()
        {
            if (!Known || Unfinished.Count == 0) return null;

            var what = string.Join(", ", Unfinished.Select(t => t.WordCount == 0
                ? $"Task {t.Order} boş kaldı"
                : t.WordCount < t.Def.MinWords
                    ? $"Task {t.Order} {t.WordCount} kelimede kaldı (en az {t.Def.MinWords} olmalıydı)"
                    : $"Task {t.Order} yarım bir cümleyle bitti"));

            if (RanOut)
                return $"Süreni yetiştiremedin: {what}. Süreni daha dikkatli kullan: Task 1'e en fazla 20, Task 2'ye en az 40 dakika ayır. "
                     + "Task 2 iki kat puan getirdiği için ona geç başlama; son birkaç dakikayı da sonuç cümlene ve kontrole bırak.";

            return LeftMinutes >= EarlyMinutes
                ? $"Sınavı {LeftMinutes} dakika kala bitirdin ama {what}. Bir dahaki sefere kalan süreni yazını tamamlamak ve kontrol etmek için kullan."
                : null;
        }
    }
}
