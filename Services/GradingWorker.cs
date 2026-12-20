using System.Text.Json;
using System.Threading.Channels;
using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    public enum GradingKind { Writing, Speaking }

    // Kuyruktaki iş: hangi tür ve hangi kayıt (WritingSubmission / SpeakingSubmission Id)
    public record GradingJob(GradingKind Kind, int Id)
    {
        public static GradingJob Writing(int id) => new(GradingKind.Writing, id);
        public static GradingJob Speaking(int id) => new(GradingKind.Speaking, id);
    }

    // Değerlendirilecek işlerin sırası. Kullanıcı "Gönder"e basınca iş buraya eklenir,
    // sayfa beklemeden sonuç ekranına geçer; değerlendirme arka planda yapılır.
    public class GradingQueue
    {
        private readonly Channel<GradingJob> _channel = Channel.CreateUnbounded<GradingJob>();

        public void Enqueue(GradingJob job) => _channel.Writer.TryWrite(job);

        public IAsyncEnumerable<GradingJob> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
    }

    // Sıradaki işleri tek tek değerlendiren arka plan servisi (Writing ve Speaking)
    public class GradingWorker : BackgroundService
    {
        private const int MaxTries = 3;
        private static readonly TimeSpan BudgetRetryDelay = TimeSpan.FromMinutes(10);
        public const int MinWritingWords = 20;   // bundan kısa yazılar için API'ye para harcama
        public const int MinSpeakingWords = 30;  // aday neredeyse hiç konuşmadıysa da

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly IServiceScopeFactory _scopes;
        private readonly GradingQueue _queue;
        private readonly ILogger<GradingWorker> _logger;

        public GradingWorker(IServiceScopeFactory scopes, GradingQueue queue, ILogger<GradingWorker> logger)
        {
            _scopes = scopes;
            _queue = queue;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Uygulama kapanırken yarım kalan değerlendirmeleri yeniden sıraya al.
            // Burada bir hata olursa (ör. veritabanı geçici olarak erişilemez) bütün site kapanmasın diye yakalanır.
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var writing = await db.WritingSubmissions.Where(w => w.Status == GradingStatus.Pending).Select(w => w.Id).ToListAsync(stoppingToken);
                var speaking = await db.SpeakingSubmissions.Where(s => s.Status == GradingStatus.Pending).Select(s => s.Id).ToListAsync(stoppingToken);
                writing.ForEach(id => _queue.Enqueue(GradingJob.Writing(id)));
                speaking.ForEach(id => _queue.Enqueue(GradingJob.Speaking(id)));
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Bekleyen değerlendirmeler yeniden sıraya alınamadı");
            }

            await foreach (var job in _queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    if (job.Kind == GradingKind.Writing) await GradeWritingAsync(job.Id, stoppingToken);
                    else await GradeSpeakingAsync(job.Id, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (AiBudgetException)
                {
                    // Günlük sınır dolu: kayıt "bekliyor" olarak kalır, yer açılınca (ertesi gün ya da sınır artınca) puanlanır
                    _ = RequeueLaterAsync(job, stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "{Kind} değerlendirmesi {Id} beklenmedik hata verdi", job.Kind, job.Id);
                }
            }
        }

        private async Task RequeueLaterAsync(GradingJob job, CancellationToken ct)
        {
            try
            {
                await Task.Delay(BudgetRetryDelay, ct);
                _queue.Enqueue(job);
            }
            catch (OperationCanceledException) { } // uygulama kapanıyor; açılışta bekleyenler yeniden sıraya alınır
        }

        // OpenAI çağrısını gerekirse birkaç kez dener. Başarılıysa true, kalıcı hatada false (hata mesajı errorOut'a).
        private async Task<(bool Ok, string? Error)> TryWithRetriesAsync(Func<Task> call, Func<int> nextTry, string label, CancellationToken ct)
        {
            while (true)
            {
                var tries = nextTry();
                try
                {
                    await call();
                    return (true, null);
                }
                catch (GradingException ex) when (ex.Retryable && tries < MaxTries)
                {
                    _logger.LogWarning("{Label} tekrar denenecek: {Message}", label, ex.Message);
                    await Task.Delay(TimeSpan.FromSeconds(5 * tries), ct);
                }
                catch (GradingException ex)
                {
                    _logger.LogWarning("{Label} değerlendirilemedi: {Message}", label, ex.Message);
                    return (false, ex.Message.Length > 500 ? ex.Message[..500] : ex.Message);
                }
            }
        }

        // ---------------- Writing ----------------
        private async Task GradeWritingAsync(int submissionId, CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var grader = scope.ServiceProvider.GetRequiredService<WritingGrader>();

            var sub = await db.WritingSubmissions.Include(w => w.ExamPassage).FirstOrDefaultAsync(w => w.Id == submissionId, ct);
            if (sub == null || sub.Status != GradingStatus.Pending) return;

            var def = JsonSerializer.Deserialize<WritingTaskDef>(sub.ExamPassage.ContentJson, JsonOptions)!;

            if (sub.WordCount < MinWritingWords)
            {
                var empty = new CriterionFeedback(0, "Yazı çok kısa olduğu için değerlendirilemedi.");
                SaveWriting(sub, new WritingFeedback(empty, empty, empty, empty,
                    $"Bu görev için yalnızca {sub.WordCount} kelime yazdın. Görevin değerlendirilebilmesi için en az {def.MinWords} kelimelik bir yanıt yazmalısın.",
                    new(), new() { $"En az {def.MinWords} kelime yazmayı hedefle ve süreni buna göre planla." }, new()));
            }
            else
            {
                WritingFeedback? feedback = null;
                var (ok, error) = await TryWithRetriesAsync(
                    async () => feedback = await grader.GradeAsync(sub.ExamPassage.Order, def, sub.Text, sub.WordCount, ct),
                    () => ++sub.GradingTries, $"Writing {sub.Id}", ct);

                if (ok) SaveWriting(sub, feedback!);
                else { sub.Status = GradingStatus.Failed; sub.Error = error; }
            }

            await db.SaveChangesAsync(ct);

            // İki görev de değerlendirildiyse denemenin genel bandını hesapla (Task 2 iki kat)
            var attempt = await db.TestAttempts
                .Include(a => a.WritingSubmissions).ThenInclude(w => w.ExamPassage)
                .FirstAsync(a => a.Id == sub.TestAttemptId, ct);

            if (attempt.WritingSubmissions.All(s => s.Status == GradingStatus.Graded))
            {
                var t1 = attempt.WritingSubmissions.FirstOrDefault(s => s.ExamPassage.Order == 1)?.Band ?? 0;
                var t2 = attempt.WritingSubmissions.FirstOrDefault(s => s.ExamPassage.Order == 2)?.Band ?? 0;
                attempt.Band = BandScoring.WritingOverall(t1, t2);
                await db.SaveChangesAsync(ct);
            }
        }

        private static void SaveWriting(WritingSubmission sub, WritingFeedback f)
        {
            sub.TaskBand = f.Task.Band;
            sub.CoherenceBand = f.Coherence.Band;
            sub.LexicalBand = f.Lexical.Band;
            sub.GrammarBand = f.Grammar.Band;
            sub.Band = BandScoring.WritingTaskBand(f.Task.Band, f.Coherence.Band, f.Lexical.Band, f.Grammar.Band, f.LengthPenalty);
            sub.FeedbackJson = JsonSerializer.Serialize(f, JsonOptions);
            sub.Status = GradingStatus.Graded;
            sub.Error = null;
            sub.GradedAt = DateTime.UtcNow;
        }

        // ---------------- Speaking ----------------
        private async Task GradeSpeakingAsync(int submissionId, CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var grader = scope.ServiceProvider.GetRequiredService<SpeakingGrader>();

            var sub = await db.SpeakingSubmissions.Include(s => s.TestAttempt).FirstOrDefaultAsync(s => s.Id == submissionId, ct);
            if (sub == null || sub.Status != GradingStatus.Pending) return;

            var transcript = JsonSerializer.Deserialize<List<TranscriptEntry>>(sub.TranscriptJson, JsonOptions) ?? new();
            var timing = sub.TimingJson == null ? null : JsonSerializer.Deserialize<SpeakingTiming>(sub.TimingJson, JsonOptions);

            SpeakingFeedback? feedback = null;
            if (sub.CandidateWordCount < MinSpeakingWords)
            {
                var empty = new CriterionFeedback(0, "Konuşma çok kısa olduğu için değerlendirilemedi.");
                feedback = new SpeakingFeedback(empty, empty, empty, empty,
                    "Bu sınavda çok az konuştun, bu yüzden değerlendirme yapılamadı. Değerlendirme yapılabilmesi için soruları cümlelerle, açıklayarak cevaplaman gerekiyor.",
                    new(), new() { "Mikrofonunun açık olduğundan emin ol ve her soruya en az iki üç cümleyle cevap ver." }, new());
            }
            else
            {
                var (ok, error) = await TryWithRetriesAsync(
                    async () => feedback = await grader.GradeAsync(transcript, sub.DurationSeconds, timing, ct),
                    () => ++sub.GradingTries, $"Speaking {sub.Id}", ct);

                if (!ok)
                {
                    sub.Status = GradingStatus.Failed;
                    sub.Error = error;
                    await db.SaveChangesAsync(ct);
                    return;
                }

                // Az ya da boş cümleli cevaplar: Akıcılık ve ilgili partın bandından sabit kesinti (model kendisi puan kırmaz)
                feedback = SpeakingLength.Apply(feedback!);
            }

            var (overall, f) = SpeakingLength.Overall(feedback!, transcript);
            sub.FluencyBand = f.Fluency.Band;
            sub.LexicalBand = f.Lexical.Band;
            sub.GrammarBand = f.Grammar.Band;
            sub.PronunciationBand = f.Pronunciation.Band;
            sub.Band = overall;
            sub.FeedbackJson = JsonSerializer.Serialize(f, JsonOptions);
            sub.Status = GradingStatus.Graded;
            sub.Error = null;
            sub.GradedAt = DateTime.UtcNow;
            sub.TestAttempt.Band = sub.Band;
            await db.SaveChangesAsync(ct);
        }
    }
}
