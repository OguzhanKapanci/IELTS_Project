using IELTS_Project.Data;
using IELTS_Project.Models;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // Günlük yapay zekâ harcama sınırı (appsettings "OpenAI:DailyLimitUsd"; gün Türkiye saatiyle 00:00'da başlar).
    // Her ücretli istekten önce tahmini tutarı ayrılır; tutar sınırı aşacaksa istek OpenAI'ye hiç gitmez.
    // Tutarlar ortalama tahmindir, gerçek fatura OpenAI hesabında görünür.
    public class AiBudget
    {
        public const decimal DefaultLimit = 5m;

        // Dolar cinsinden ortalama maliyet (elle ölçüldü). Model ya da fiyat değişirse güncellenmeli.
        // Bir Speaking sınavı = canlı oturum + puanlama.
        public const decimal WritingTaskCost = 0.035m;
        public const decimal WritingOverallCost = 0.015m; // sınav başına bir kez
        public const decimal SpeakingSessionCost = 0.05m;
        public const decimal SpeakingGradingCost = 0.03m;
        public const decimal StudyPlanCost = 0.03m;

        // Aynı anda gelen iki istek son kalan tutarı birlikte harcamasın
        private readonly SemaphoreSlim _lock = new(1, 1);

        private readonly IServiceScopeFactory _scopes;
        private readonly IConfiguration _config;
        private readonly ILogger<AiBudget> _logger;

        public AiBudget(IServiceScopeFactory scopes, IConfiguration config, ILogger<AiBudget> logger)
        {
            _scopes = scopes;
            _config = config;
            _logger = logger;
        }

        // Ayar yoksa varsayılan sınır geçerlidir (sınırsız değil); 0 yapay zekâyı tamamen durdurur
        public decimal Limit => Math.Max(0, _config.GetValue<decimal?>("OpenAI:DailyLimitUsd") ?? DefaultLimit);

        public static decimal CostOf(AiUsageKind kind) => kind switch
        {
            AiUsageKind.WritingTask => WritingTaskCost,
            AiUsageKind.WritingOverall => WritingOverallCost,
            AiUsageKind.SpeakingSession => SpeakingSessionCost,
            AiUsageKind.SpeakingGrading => SpeakingGradingCost,
            AiUsageKind.StudyPlan => StudyPlanCost,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        public async Task<decimal> SpentTodayAsync(CancellationToken ct = default)
        {
            using var scope = _scopes.CreateScope();
            return await SpentTodayAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), ct);
        }

        // Bu işe bugün yer kalmadı mı? (sayfalarda bilgi vermek için; asıl kontrol ReserveAsync'te)
        public async Task<bool> IsFullAsync(AiUsageKind kind)
            => await SpentTodayAsync() + CostOf(kind) > Limit;

        // Tutarı ayırır ve kaydın numarasını döndürür. Yer yoksa AiBudgetException.
        // force: başlamış bir sınavın yeniden bağlanması gibi yarıda kesilmemesi gereken işler; sınır dolsa da kaydedilir.
        public async Task<int> ReserveAsync(AiUsageKind kind, bool force, CancellationToken ct)
        {
            await _lock.WaitAsync(ct);
            try
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                var spent = await SpentTodayAsync(db, ct);
                if (!force && spent + CostOf(kind) > Limit)
                {
                    _logger.LogWarning("Günlük yapay zekâ sınırı doldu: {Spent} / {Limit} dolar, {Kind} yapılmadı", spent, Limit, kind);
                    throw new AiBudgetException();
                }

                var row = new AiUsage { Kind = kind, Cost = CostOf(kind) };
                db.AiUsages.Add(row);
                await db.SaveChangesAsync(ct);
                return row.Id;
            }
            finally
            {
                _lock.Release();
            }
        }

        // OpenAI isteği reddettiyse ücret alınmaz; ayrılan tutar geri verilir
        public async Task ReleaseAsync(int id)
        {
            using var scope = _scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>()
                .AiUsages.Where(u => u.Id == id).ExecuteDeleteAsync();
        }

        private static async Task<decimal> SpentTodayAsync(AppDbContext db, CancellationToken ct)
        {
            var start = DateTime.UtcNow.AddHours(3).Date.AddHours(-3);
            return await db.AiUsages.Where(u => u.CreatedAt >= start).SumAsync(u => u.Cost, ct);
        }
    }

    // Günlük sınır dolduğu için istek yapılmadı. Hata değildir: iş ertesi gün yapılabilir.
    public class AiBudgetException : Exception
    {
        public AiBudgetException() : base("Günlük yapay zekâ sınırı doldu.") { }
    }
}
