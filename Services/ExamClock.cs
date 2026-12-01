using IELTS_Project.Models;

namespace IELTS_Project.Services
{
    // Sınav süresinin hesabı. Süre gerçek saatle değil, sınav sayfasının açık kaldığı süreyle işler:
    // bağlantı koparsa ya da sayfa kapanırsa, kullanıcı geri döndüğünde kalan süresi kaldığı yerden devam eder.
    public static class ExamClock
    {
        // Süre dolduktan sonra gönderimin gelmesi için tanınan ek süre (sayfa yavaşsa vs.)
        public const int GraceSeconds = 120;

        // Taslağın en büyük boyutu (40 cevap ya da iki yazı için fazlasıyla yeter)
        public const int MaxDraftLength = 100_000;

        public static int Remaining(TestAttempt attempt, int totalMinutes)
            => Math.Max(0, totalMinutes * 60 - attempt.UsedSeconds);

        // Yarım kalan deneme "Kaldığın yerden devam et" ile açılabilir mi?
        // Listening'in süresini ses kaydı belirler (takılmalar olabilir), bu yüzden onda süre sınırına bakılmaz.
        public static bool IsResumable(TestAttempt attempt, int totalMinutes, ExamSkill skill)
            => attempt.SubmittedAt == null
               && attempt.AbandonedAt == null
               && (skill == ExamSkill.Listening || attempt.UsedSeconds < totalMinutes * 60 + GraceSeconds);

        // Sayfa açıldığında: saymaya şimdiden başla (sayfanın kapalı olduğu süre sayılmaz)
        public static void PageOpened(TestAttempt attempt) => attempt.LastSeenAt = DateTime.UtcNow;

        // Tarayıcı "son kayıttan beri X saniye geçti" der. Bağlantı yokken de sayfa açıksa süre işlemiştir,
        // tarayıcı bunu bağlantı gelince bildirir. Ama son kayıttan beri gerçekte geçen süreden fazlası eklenmez.
        public static void AddActiveTime(TestAttempt attempt, int clientSeconds)
        {
            var now = DateTime.UtcNow;
            var wall = attempt.LastSeenAt == null ? 0 : (now - attempt.LastSeenAt.Value).TotalSeconds;
            attempt.UsedSeconds += (int)Math.Clamp(clientSeconds, 0, Math.Max(0, wall) + 5);
            attempt.LastSeenAt = now;
        }

        // Sonuç sayfasındaki "Süre": yeni denemelerde sayfada geçen süre, eskilerde başlangıç-gönderim farkı
        public static TimeSpan? Duration(TestAttempt attempt)
            => attempt.UsedSeconds > 0 ? TimeSpan.FromSeconds(attempt.UsedSeconds) : attempt.SubmittedAt - attempt.StartedAt;
    }
}
