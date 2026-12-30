using System.Collections.Concurrent;
using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // Kullanıcının o anki planı: süresi dolan ücretli plan ücretsize döner.
    // PeriodStart: hakların sayılmaya başladığı an (ücretli planda planın başladığı gün, ücretsizde hesabın başı).
    public sealed record UserPlan(PlanRules Rules, DateTime PeriodStart, DateTime? ExpiresAt, bool PaidExpired);

    public sealed record TestAccess(bool Allowed, int? RunsLeft, string? Reason);

    // Üyelik kuralları tek yerde. Bütün kontroller sunucuda yapılır; sayfalardaki kilitler sadece bilgi içindir.
    //  - Test hakkı: bir testin her yeni başlatılışı bir hak kullanır ("Baştan başla" dahil). Yarım kalan denemeye
    //    devam etmek hak kullanmaz. Speaking'de görevliye hiç bağlanılmamış deneme hak saymaz.
    //  - Ücretsiz haklar posta kutusu başınadır: hesabını silip dönen kişinin kullandığı haklar geri gelmez (FreeRightsMemory).
    //  - Tam deneme: ücretli planlarda bölümler o testin hakkından düşer; ücretsiz planda ayrı, tek bir tam deneme hakkı var.
    public class MembershipService
    {
        // Tam denemede bir bölüm en fazla kaç kez başlatılabilir (ilk başlatma + bir kez baştan başlatma)
        public const int MaxAttemptsPerMockStep = 2;

        private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new();

        private readonly AppDbContext _db;
        private readonly AdminAccess _access;
        private readonly FreeRightsMemory _memory;

        public MembershipService(AppDbContext db, AdminAccess access, FreeRightsMemory memory)
        {
            _db = db;
            _access = access;
            _memory = memory;
        }

        // Aynı kullanıcının iki isteği (ör. düğmeye iki kez basma) hakları aynı anda sayıp ikisi de geçmesin
        public static async Task<IDisposable> LockAsync(string userId)
        {
            var gate = Locks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync();
            return new Releaser(gate);
        }

        private sealed class Releaser : IDisposable
        {
            private SemaphoreSlim? _gate;
            public Releaser(SemaphoreSlim gate) => _gate = gate;
            public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
        }

        // Yöneticinin planı süresiz ve sınırsızdır; diğerlerinde kayıtlı plan geçerlidir
        public UserPlan PlanOf(ApplicationUser user, DateTime now)
        {
            if (_access.IsAdmin(user)) return new UserPlan(Plans.Admin, DateTime.MinValue, null, false);

            if (user.Plan != MembershipPlan.Free && user.PlanExpiresAt > now)
                return new UserPlan(Plans.For(user.Plan), user.PlanStartedAt ?? DateTime.MinValue, user.PlanExpiresAt, false);

            return new UserPlan(Plans.Free, DateTime.MinValue, null, user.Plan != MembershipPlan.Free);
        }

        public async Task<UserPlan> GetAsync(string userId)
        {
            var user = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == userId);
            return PlanOf(user, DateTime.UtcNow);
        }

        // Hak sayılan denemeler (bu dönemde)
        private IQueryable<TestAttempt> CountedRuns(string userId, UserPlan plan)
        {
            var start = plan.PeriodStart;
            var withMock = plan.Rules.MockCountsPerTest;
            return _db.TestAttempts.Where(a =>
                a.UserId == userId
                && a.StartedAt >= start
                && (withMock || a.MockExamId == null)
                && !(a.ExamTest.Skill == ExamSkill.Speaking && a.SubmittedAt == null && a.RealtimeSessions == 0));
        }

        private static string? NumberLock(PlanRules rules, string title)
        {
            if (rules.MaxTestNumber is not int max || TestTitleOrder.Number(title) <= max) return null;
            return max == 1
                ? "Ücretsiz planda her bölümün sadece Test 1'i açık."
                : $"{rules.Name} ile her bölümün ilk {max} testi açık.";
        }

        // Kaç hak kullanıldı; Before: bunun kaçı aynı kutunun silinmiş hesabında
        private readonly record struct Usage(int Total, int Before);

        private async Task<Dictionary<int, Usage>> UsageAsync(string userId, UserPlan plan, List<int> testIds)
        {
            var now = await CountedRuns(userId, plan)
                .Where(a => testIds.Contains(a.ExamTestId))
                .GroupBy(a => a.ExamTestId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count);
            var before = await UsedBeforeAsync(userId, plan);
            return testIds.Distinct().ToDictionary(id => id,
                id => new Usage(now.GetValueOrDefault(id) + before.GetValueOrDefault(id), before.GetValueOrDefault(id)));
        }

        // Silinmiş hesaptan gelen haklar yalnızca ücretsiz planda sayılır; satın alınan paket hep tam verilir
        private async Task<Dictionary<int, int>> UsedBeforeAsync(string userId, UserPlan plan)
            => plan.Rules.Plan == MembershipPlan.Free
                ? await _memory.LoadAsync(await _db.Users.AsNoTracking().FirstAsync(u => u.Id == userId))
                : new();

        // Hesap silinirken: bu hesapta kullanılmış ücretsiz haklar (test başına, bir de tam deneme)
        public async Task<Dictionary<int, int>> FreeRightsUsedAsync(string userId)
        {
            var free = new UserPlan(Plans.Free, DateTime.MinValue, null, false);
            var used = await CountedRuns(userId, free)
                .GroupBy(a => a.ExamTestId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count);
            used[UsedFreeRight.MockExam] = await _db.MockExams.CountAsync(m => m.UserId == userId);
            return used;
        }

        private static TestAccess Access(PlanRules rules, string title, Usage used)
        {
            var locked = NumberLock(rules, title);
            if (locked != null) return new TestAccess(false, null, locked);
            if (rules.MaxRunsPerTest is not int max) return new TestAccess(true, null, null);

            var left = Math.Max(0, max - used.Total);
            return left > 0
                ? new TestAccess(true, left, null)
                : new TestAccess(false, 0, used.Before > 0
                    ? "Bu testin ücretsiz hakkını sildiğin hesapta kullandın."
                    : max == 1
                    ? "Bu testi çözdün; planındaki hakkın doldu."
                    : $"Bu testi {max} kez çözdün; planındaki hakkın doldu.");
        }

        // Yeni bir deneme başlatılabilir mi (devam etmek için çağrılmaz)
        public async Task<TestAccess> TestAccessAsync(string userId, ExamTest test)
        {
            var plan = await GetAsync(userId);
            var used = plan.Rules.MaxRunsPerTest == null ? default
                : (await UsageAsync(userId, plan, new() { test.Id }))[test.Id];
            return Access(plan.Rules, test.Title, used);
        }

        // Çalışma planı için: her testin açık olup olmadığı ve kalan hakkı (null = sınırsız)
        public async Task<Dictionary<int, TestAccess>> AccessMapAsync(string userId, IEnumerable<(int Id, string Title)> tests)
        {
            var list = tests.ToList();
            var plan = await GetAsync(userId);
            var ids = list.Select(t => t.Id).ToList();
            var used = plan.Rules.MaxRunsPerTest == null ? new Dictionary<int, Usage>()
                : await UsageAsync(userId, plan, ids);
            return list.ToDictionary(t => t.Id, t => Access(plan.Rules, t.Title, used.GetValueOrDefault(t.Id)));
        }

        // Test listesi: kilitli testler ve kalan haklar
        public async Task DecorateAsync(string userId, IEnumerable<TestListItemVm> tests)
        {
            var list = tests.ToList();
            var plan = await GetAsync(userId);
            var used = await UsageAsync(userId, plan, list.Select(t => t.TestId).ToList());

            foreach (var t in list)
            {
                var access = Access(plan.Rules, t.Title, used.GetValueOrDefault(t.TestId));
                t.Locked = !access.Allowed;
                t.LockReason = access.Reason;
                t.RunsLeft = access.RunsLeft;
            }
        }

        // Tam denemede bu bölüm için seçilebilecek testler
        public async Task<List<ExamTest>> MockEligibleAsync(string userId, List<ExamTest> tests)
        {
            var plan = await GetAsync(userId);
            var open = tests.Where(t => NumberLock(plan.Rules, t.Title) == null).ToList();
            if (!plan.Rules.MockCountsPerTest || plan.Rules.MaxRunsPerTest is not int max) return open;

            var used = await UsageAsync(userId, plan, open.Select(t => t.Id).ToList());
            return open.Where(t => used[t.Id].Total < max).ToList();
        }

        // Planın açtığı en az bir test var mı (hak bitmiş olabilir). Yoksa o testler geçici olarak gizlenmiştir.
        public async Task<bool> PlanOpensAnyAsync(string userId, IEnumerable<ExamTest> tests)
        {
            var rules = (await GetAsync(userId)).Rules;
            return tests.Any(t => NumberLock(rules, t.Title) == null);
        }

        public static string FixingText(ExamSkill skill) =>
            $"{skill} bölümünde planının açtığı test şu an düzeltiliyor. Biraz sonra tekrar dene.";

        // Yeni tam deneme açılabilir mi; açılamıyorsa nedeni
        public async Task<string?> MockBlockedReasonAsync(string userId)
        {
            var plan = await GetAsync(userId);
            if (plan.Rules.MaxMocks is int maxMocks)
            {
                var start = plan.PeriodStart;
                var mocks = await _db.MockExams.CountAsync(m => m.UserId == userId && m.StartedAt >= start);
                var before = (await UsedBeforeAsync(userId, plan)).GetValueOrDefault(UsedFreeRight.MockExam);
                if (mocks < maxMocks && mocks + before >= maxMocks)
                    return "Ücretsiz tam deneme hakkını sildiğin hesapta kullandın.";
                if (mocks >= maxMocks)
                    return $"Planındaki {maxMocks} tam deneme hakkını kullandın.";
            }

            foreach (var skill in MockSteps.Order)
            {
                var tests = await _db.ExamTests.Published()
                    .Where(t => t.Skill == skill)
                    .ToListAsync();
                if ((await MockEligibleAsync(userId, tests)).Count == 0)
                    return tests.All(t => NumberLock(plan.Rules, t.Title) != null) ? FixingText(skill)
                        : plan.Rules.MaxRunsPerTest is int runs
                        ? $"{skill} bölümündeki bütün testlerde çözme hakkın bitti. Her testi en fazla {runs} kez çözebilirsin; tam denemede çözdüklerin de bu hakka sayılır. Bu yüzden yeni tam deneme açılamıyor."
                        : $"Tam deneme için her bölümde çözme hakkın olan bir test gerekiyor; {skill} bölümünde kalmadı.";
            }
            return null;
        }

        // Türkiye saatiyle bugün (günlük sınırlar gece yarısı yenilenir)
        private static DateTime TurkeyToday => DateTime.UtcNow.AddHours(3).Date;

        // Kelime defterine bir kelime ekleme hakkı kullanır. Hak yoksa nedeni döner.
        public async Task<string?> UseVocabularyAddAsync(string userId)
        {
            var plan = await GetAsync(userId);
            var limit = plan.Rules.VocabPerDay;
            if (limit == 0) return "Kelime defteri ücretsiz planda yok. Planlar sayfasından bir paket seçebilirsin.";
            if (limit == null) return null;

            var today = TurkeyToday;
            // Tek SQL komutuyla artır: aynı anda gelen iki istek sınırı aşamasın
            var done = await _db.Users
                .Where(u => u.Id == userId && u.VocabAddDay == today && u.VocabAddCount < limit)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.VocabAddCount, u => u.VocabAddCount + 1));
            if (done == 0)
                done = await _db.Users
                    .Where(u => u.Id == userId && (u.VocabAddDay == null || u.VocabAddDay != today))
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.VocabAddDay, today).SetProperty(u => u.VocabAddCount, 1));
            // Günün ilk iki isteği aynı anda geldiyse ikincisi gün değişmiş hâli görür: bir kez daha artırmayı dene
            if (done == 0)
                done = await _db.Users
                    .Where(u => u.Id == userId && u.VocabAddDay == today && u.VocabAddCount < limit)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.VocabAddCount, u => u.VocabAddCount + 1));

            return done > 0 ? null : $"Bugünkü {limit} kelimelik hakkın doldu. Yarın yeniden ekleyebilirsin.";
        }

        public async Task<(int Used, int Limit)?> VocabularyTodayAsync(string userId)
        {
            var user = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == userId);
            var plan = PlanOf(user, DateTime.UtcNow);
            if (plan.Rules.VocabPerDay is not int limit) return null;
            return (user.VocabAddDay == TurkeyToday ? user.VocabAddCount : 0, limit);
        }

        // Çalışma planı hakkı: bu dönemde kaç plan oluşturuldu, hak dolduysa ne zaman açılır
        // PeriodStart: paket başladığı an. Paket yükseltilince eski paketteki planlar yeni hakkı tüketmez.
        public async Task<(PlanRules Rules, int Used, DateTime? NextAt, DateTime PeriodStart)> StudyPlanQuotaAsync(string userId)
        {
            var plan = await GetAsync(userId);
            if (!plan.Rules.HasStudyPlan) return (plan.Rules, 0, null, plan.PeriodStart);

            var since = DateTime.UtcNow - plan.Rules.StudyPlanPeriod;
            if (plan.PeriodStart > since) since = plan.PeriodStart;
            var recent = await _db.StudyPlans
                .Where(p => p.UserId == userId && p.CreatedAt >= since)
                .OrderBy(p => p.CreatedAt)
                .Select(p => p.CreatedAt)
                .ToListAsync();

            DateTime? next = recent.Count >= plan.Rules.StudyPlans
                ? recent[recent.Count - plan.Rules.StudyPlans] + plan.Rules.StudyPlanPeriod
                : null;
            return (plan.Rules, recent.Count, next, plan.PeriodStart);
        }
    }
}
