using System.Text.Json;
using System.Threading.Channels;
using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // Değerlendirilecek yazıların sırası. Kullanıcı "Gönder"e basınca yazılar buraya eklenir,
    // sayfa beklemeden sonuç ekranına geçer; değerlendirme arka planda yapılır.
    public class WritingGradingQueue
    {
        private readonly Channel<int> _channel = Channel.CreateUnbounded<int>();

        public void Enqueue(int submissionId) => _channel.Writer.TryWrite(submissionId);

        public IAsyncEnumerable<int> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
    }

    // Sıradaki yazıları tek tek değerlendiren arka plan servisi
    public class WritingGradingWorker : BackgroundService
    {
        private const int MaxTries = 3;
        private const int MinWordsToGrade = 20; // bundan kısa yazılar için API'ye para harcama

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly IServiceScopeFactory _scopes;
        private readonly WritingGradingQueue _queue;
        private readonly ILogger<WritingGradingWorker> _logger;

        public WritingGradingWorker(IServiceScopeFactory scopes, WritingGradingQueue queue, ILogger<WritingGradingWorker> logger)
        {
            _scopes = scopes;
            _queue = queue;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Uygulama kapanırken yarım kalan değerlendirmeleri yeniden sıraya al
            using (var scope = _scopes.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var pending = await db.WritingSubmissions
                    .Where(w => w.Status == GradingStatus.Pending)
                    .Select(w => w.Id)
                    .ToListAsync(stoppingToken);
                pending.ForEach(_queue.Enqueue);
            }

            await foreach (var id in _queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await GradeAsync(id, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Writing değerlendirmesi {Id} beklenmedik hata verdi", id);
                }
            }
        }

        private async Task GradeAsync(int submissionId, CancellationToken ct)
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var grader = scope.ServiceProvider.GetRequiredService<WritingGrader>();

            var sub = await db.WritingSubmissions
                .Include(w => w.ExamPassage)
                .FirstOrDefaultAsync(w => w.Id == submissionId, ct);

            if (sub == null || sub.Status != GradingStatus.Pending) return;

            var def = JsonSerializer.Deserialize<WritingTaskDef>(sub.ExamPassage.ContentJson, JsonOptions)!;

            if (sub.WordCount < MinWordsToGrade)
            {
                // Boş ya da çok kısa yazı: değerlendirme yapılmaz, band 0
                var empty = new CriterionFeedback(0, "Yazı çok kısa olduğu için değerlendirilemedi.");
                Save(sub, new WritingFeedback(empty, empty, empty, empty,
                    $"Bu görev için yalnızca {sub.WordCount} kelime yazdın. Görevin değerlendirilebilmesi için en az {def.MinWords} kelimelik bir yanıt yazmalısın.",
                    new(), new() { $"En az {def.MinWords} kelime yazmayı hedefle ve süreni buna göre planla." }, new()));
            }
            else
            {
                while (true)
                {
                    sub.GradingTries++;
                    try
                    {
                        var feedback = await grader.GradeAsync(sub.ExamPassage.Order, def, sub.Text, sub.WordCount, ct);
                        Save(sub, feedback);
                        break;
                    }
                    catch (WritingGradingException ex) when (ex.Retryable && sub.GradingTries < MaxTries)
                    {
                        _logger.LogWarning("Writing {Id} değerlendirmesi tekrar denenecek: {Message}", sub.Id, ex.Message);
                        await Task.Delay(TimeSpan.FromSeconds(5 * sub.GradingTries), ct);
                    }
                    catch (WritingGradingException ex)
                    {
                        _logger.LogWarning("Writing {Id} değerlendirilemedi: {Message}", sub.Id, ex.Message);
                        sub.Status = GradingStatus.Failed;
                        sub.Error = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
                        break;
                    }
                }
            }

            await db.SaveChangesAsync(ct);
            await UpdateAttemptBandAsync(db, sub.TestAttemptId, ct);
        }

        private static void Save(WritingSubmission sub, WritingFeedback f)
        {
            sub.TaskBand = f.Task.Band;
            sub.CoherenceBand = f.Coherence.Band;
            sub.LexicalBand = f.Lexical.Band;
            sub.GrammarBand = f.Grammar.Band;
            sub.Band = BandScoring.WritingTaskBand(f.Task.Band, f.Coherence.Band, f.Lexical.Band, f.Grammar.Band);
            sub.FeedbackJson = JsonSerializer.Serialize(f, JsonOptions);
            sub.Status = GradingStatus.Graded;
            sub.Error = null;
            sub.GradedAt = DateTime.UtcNow;
        }

        // İki görev de değerlendirildiyse denemenin genel bandını hesapla
        private static async Task UpdateAttemptBandAsync(AppDbContext db, int attemptId, CancellationToken ct)
        {
            var attempt = await db.TestAttempts
                .Include(a => a.WritingSubmissions).ThenInclude(w => w.ExamPassage)
                .FirstAsync(a => a.Id == attemptId, ct);

            var subs = attempt.WritingSubmissions;
            if (subs.Any(s => s.Status != GradingStatus.Graded)) return;

            var t1 = subs.FirstOrDefault(s => s.ExamPassage.Order == 1)?.Band ?? 0;
            var t2 = subs.FirstOrDefault(s => s.ExamPassage.Order == 2)?.Band ?? 0;
            attempt.Band = BandScoring.WritingOverall(t1, t2);
            await db.SaveChangesAsync(ct);
        }
    }
}
