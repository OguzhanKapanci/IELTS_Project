using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    public enum GradingKind { Writing, Speaking, WritingOverall }

    // Kuyruktaki iş: hangi tür ve hangi kayıt (WritingSubmission / SpeakingSubmission Id; WritingOverall için TestAttempt Id)
    public record GradingJob(GradingKind Kind, int Id)
    {
        public static GradingJob Writing(int id) => new(GradingKind.Writing, id);
        public static GradingJob Speaking(int id) => new(GradingKind.Speaking, id);
        public static GradingJob WritingOverall(int attemptId) => new(GradingKind.WritingOverall, attemptId);
    }

    // Değerlendirilecek işlerin sırası. Kullanıcı "Gönder"e basınca iş buraya eklenir,
    // sayfa beklemeden sonuç ekranına geçer; değerlendirme arka planda yapılır.
    public class GradingQueue
    {
        private readonly Channel<GradingJob> _channel = Channel.CreateUnbounded<GradingJob>();

        public void Enqueue(GradingJob job) => _channel.Writer.TryWrite(job);

        public IAsyncEnumerable<GradingJob> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
    }

    // Sıradaki işleri değerlendiren arka plan servisi (Writing ve Speaking).
    // Aynı anda "OpenAI:GradingParallelism" kadar iş yapılır; sürenin neredeyse hepsi OpenAI'nin yanıtını beklemektir.
    public class GradingWorker : BackgroundService
    {
        private const int DefaultParallelism = 8;
        private const int MaxTries = 3;
        private const int MaxRateLimitTries = 8;  // OpenAI "çok sık istek" derse daha uzun süre beklenir
        private static readonly TimeSpan BudgetRetryDelay = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan FinishRetryDelay = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan DuplicateRetryDelay = TimeSpan.FromSeconds(5);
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
        private readonly int _parallelism;

        // Şu an yapılan işler: aynı iş sıraya iki kez girerse ikincisi ilkini bekler (iki kez ücret ödenmez)
        private readonly ConcurrentDictionary<GradingJob, byte> _running = new();

        // Bir sınavın iki görevi aynı anda bitebilir; genel band yalnızca bir kez hesaplansın
        private readonly SemaphoreSlim _finishLock = new(1, 1);

        public GradingWorker(IServiceScopeFactory scopes, GradingQueue queue, IConfiguration config, ILogger<GradingWorker> logger)
        {
            _scopes = scopes;
            _queue = queue;
            _logger = logger;
            _parallelism = Math.Clamp(config.GetValue<int?>("OpenAI:GradingParallelism") ?? DefaultParallelism, 1, 32);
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
                var overall = await db.TestAttempts
                    .Where(a => a.WritingOverallStatus == GradingStatus.Pending && a.Band != null && a.WritingSubmissions.All(w => w.Status == GradingStatus.Graded))
                    .Select(a => a.Id).ToListAsync(stoppingToken);
                writing.ForEach(id => _queue.Enqueue(GradingJob.Writing(id)));
                speaking.ForEach(id => _queue.Enqueue(GradingJob.Speaking(id)));
                overall.ForEach(id => _queue.Enqueue(GradingJob.WritingOverall(id)));

                // İki görev puanlandıktan hemen sonra, genel band yazılamadan kapanmış olabilir: band şimdi hesaplanır
                var withoutBand = await db.TestAttempts
                    .Where(a => a.Band == null && a.WritingSubmissions.Any() && a.WritingSubmissions.All(w => w.Status == GradingStatus.Graded))
                    .Select(a => a.Id).ToListAsync(stoppingToken);
                foreach (var id in withoutBand) await FinishWritingAsync(db, id, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Bekleyen değerlendirmeler yeniden sıraya alınamadı");
            }

            await Task.WhenAll(Enumerable.Range(0, _parallelism).Select(_ => ConsumeAsync(stoppingToken)));
        }

        // Sıradan iş alıp yapan döngü; bunlardan _parallelism tane birlikte çalışır
        private async Task ConsumeAsync(CancellationToken stoppingToken)
        {
            await foreach (var job in _queue.ReadAllAsync(stoppingToken))
            {
                if (!_running.TryAdd(job, 0))
                {
                    _ = RequeueLaterAsync(job, DuplicateRetryDelay, stoppingToken); // ilki bitince bakılır; puanlanmışsa hiçbir şey yapılmaz
                    continue;
                }
                try
                {
                    if (job.Kind == GradingKind.Writing) await GradeWritingAsync(job.Id, stoppingToken);
                    else if (job.Kind == GradingKind.WritingOverall) await GradeWritingOverallAsync(job.Id, stoppingToken);
                    else await GradeSpeakingAsync(job.Id, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (AiBudgetException)
                {
                    // Günlük sınır dolu: kayıt "bekliyor" olarak kalır, yer açılınca (ertesi gün ya da sınır artınca) puanlanır
                    _ = RequeueLaterAsync(job, BudgetRetryDelay, stoppingToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "{Kind} değerlendirmesi {Id} beklenmedik hata verdi", job.Kind, job.Id);
                }
                finally
                {
                    _running.TryRemove(job, out _);
                }
            }
        }

        private async Task RequeueLaterAsync(GradingJob job, TimeSpan delay, CancellationToken ct)
        {
            try
            {
                await Task.Delay(delay, ct);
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
                catch (GradingException ex) when (ex.RateLimited && tries < MaxRateLimitTries)
                {
                    // 10, 20, 40, sonra 60 sn; hepsi aynı anda yeniden denemesin diye birkaç saniye rastgele eklenir
                    var wait = Math.Min(60, 10 * Math.Pow(2, tries - 1)) + Random.Shared.NextDouble() * 5;
                    _logger.LogWarning("{Label}: OpenAI istek sınırı, {Wait:0} sn sonra tekrar denenecek", label, wait);
                    await Task.Delay(TimeSpan.FromSeconds(wait), ct);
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
            if (sub == null || sub.Status == GradingStatus.Failed) return;

            // Görev zaten puanlanmışsa yapay zekâya yeniden gidilmez, yalnızca eksik kalan genel band tamamlanır
            if (sub.Status == GradingStatus.Pending) await GradeTaskAsync(db, grader, sub, ct);

            await _finishLock.WaitAsync(ct);
            try { await FinishWritingAsync(db, sub.TestAttemptId, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Puan kayıtlı ama genel band yazılamadı (ör. veritabanı bağlantısı koptu): biraz sonra yeniden denenir
                _logger.LogWarning(ex, "Writing {Id}: genel band hesaplanamadı, yeniden denenecek", submissionId);
                _ = RequeueLaterAsync(GradingJob.Writing(submissionId), FinishRetryDelay, ct);
            }
            finally { _finishLock.Release(); }
        }

        // Tek bir görevi puanlar ve kaydeder
        private async Task GradeTaskAsync(AppDbContext db, WritingGrader grader, WritingSubmission sub, CancellationToken ct)
        {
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
        }

        // İki görev de değerlendirildiyse denemenin genel bandını hesapla (Task 2 iki kat) ve ortak değerlendirmeyi sıraya al.
        // Band doluysa bu iş diğer görevin ardından zaten yapılmıştır.
        private async Task FinishWritingAsync(AppDbContext db, int attemptId, CancellationToken ct)
        {
            db.ChangeTracker.Clear(); // diğer görevin durumu veritabanından taze okunsun
            var attempt = await db.TestAttempts
                .Include(a => a.WritingSubmissions).ThenInclude(w => w.ExamPassage)
                .FirstAsync(a => a.Id == attemptId, ct);

            if (attempt.Band == null && attempt.WritingSubmissions.All(s => s.Status == GradingStatus.Graded))
            {
                var t1 = attempt.WritingSubmissions.FirstOrDefault(s => s.ExamPassage.Order == 1)?.Band ?? 0;
                var t2 = attempt.WritingSubmissions.FirstOrDefault(s => s.ExamPassage.Order == 2)?.Band ?? 0;
                attempt.Band = BandScoring.WritingOverall(t1, t2);
                var needsOverall = attempt.WritingOverallStatus != GradingStatus.Graded; // hazırsa yeniden yazdırılmaz
                if (needsOverall) attempt.WritingOverallStatus = GradingStatus.Pending;
                await db.SaveChangesAsync(ct);
                if (needsOverall) _queue.Enqueue(GradingJob.WritingOverall(attempt.Id));
            }
        }

        // İki görev puanlandıktan sonra: ikisi için ortak tek "Sonuç ve tavsiye"
        private async Task GradeWritingOverallAsync(int attemptId, CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var grader = scope.ServiceProvider.GetRequiredService<WritingOverallGrader>();

            var attempt = await db.TestAttempts.Include(a => a.ExamTest)
                .Include(a => a.WritingSubmissions).ThenInclude(w => w.ExamPassage)
                .FirstOrDefaultAsync(a => a.Id == attemptId, ct);
            if (attempt == null || attempt.WritingOverallStatus != GradingStatus.Pending) return;

            var tasks = attempt.WritingSubmissions.OrderBy(w => w.ExamPassage.Order).Select(w => new WritingOverallTask(
                w.ExamPassage.Order,
                JsonSerializer.Deserialize<WritingTaskDef>(w.ExamPassage.ContentJson, JsonOptions)!,
                w.Text, w.WordCount, w.Band,
                w.FeedbackJson == null ? null : JsonSerializer.Deserialize<WritingFeedback>(w.FeedbackJson, JsonOptions))).ToList();

            WritingOverallFeedback? result = null;
            if (tasks.All(t => t.WordCount < MinWritingWords))
            {
                result = new WritingOverallFeedback(
                    "İki görevde de çok az yazdığın için genel bir değerlendirme yapılamadı.",
                    new()
                    {
                        "Süre planı: Task 1 için yaklaşık 20, Task 2 için yaklaşık 40 dakika ayır.",
                        "Yazmaya başlamadan önce 3-5 dakikada ana fikirlerini not al, sonra paragraf paragraf ilerle."
                    });
            }
            else
            {
                var time = WritingTime.Check(attempt.UsedSeconds, attempt.ExamTest.TotalMinutes, tasks);
                var tries = 0;
                var (ok, _) = await TryWithRetriesAsync(async () => result = await grader.GradeAsync(tasks, time, ct),
                    () => ++tries, $"Writing genel değerlendirme {attemptId}", ct);
                if (!ok) result = null;
            }

            attempt.WritingOverallJson = result == null ? null : JsonSerializer.Serialize(result, JsonOptions);
            attempt.WritingOverallStatus = result == null ? GradingStatus.Failed : GradingStatus.Graded;
            await db.SaveChangesAsync(ct);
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
