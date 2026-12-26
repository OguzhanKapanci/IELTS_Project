using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // Yönetim sayfasının verileri: kullanıcılar, günlük kullanım, tahmini yapay zekâ maliyeti ve elle plan verme.
    // Writing metinleri ve Speaking dökümleri burada gösterilmez; yönetici yalnızca sayıları ve puanları görür.
    public class AdminService
    {
        public const int PageSize = 25;
        public const int DayCount = 30;
        public const int MaxMonths = 12;

        private readonly AppDbContext _db;
        private readonly MembershipService _membership;
        private readonly AdminAccess _access;
        private readonly AiBudget _budget;
        private readonly ILogger<AdminService> _logger;

        public AdminService(AppDbContext db, MembershipService membership, AdminAccess access, AiBudget budget, ILogger<AdminService> logger)
        {
            _budget = budget;
            _db = db;
            _membership = membership;
            _access = access;
            _logger = logger;
        }

        public static decimal Cost(int writingTasks, int speaking, int studyPlans)
            => writingTasks * (AiBudget.WritingTaskCost + AiBudget.WritingOverallCost / 2) // iki göreve bir genel değerlendirme
             + speaking * (AiBudget.SpeakingSessionCost + AiBudget.SpeakingGradingCost)
             + studyPlans * AiBudget.StudyPlanCost;

        // Çok kısa cevaplar yapay zekâya gönderilmez, o yüzden sayılmaz (GradingWorker)
        private IQueryable<WritingSubmission> AiWriting => _db.WritingSubmissions.Where(w => w.WordCount >= GradingWorker.MinWritingWords);
        private IQueryable<SpeakingSubmission> AiSpeaking => _db.SpeakingSubmissions.Where(s => s.CandidateWordCount >= GradingWorker.MinSpeakingWords);

        public async Task<AdminOverviewVm> OverviewAsync(string? search, MembershipPlan? plan, int page)
        {
            var now = DateTime.UtcNow;
            var weekAgo = now.AddDays(-7);
            search = string.IsNullOrWhiteSpace(search) ? null : search.Trim();

            var vm = new AdminOverviewVm
            {
                Search = search,
                Plan = plan,
                Page = Math.Max(1, page),
                TotalUsers = await _db.Users.CountAsync(),
                PaidUsers = await _db.Users.CountAsync(u => u.Plan != MembershipPlan.Free && u.PlanExpiresAt > now),
                ActiveUsers = await _db.TestAttempts.Where(a => a.StartedAt >= weekAgo).Select(a => a.UserId).Distinct().CountAsync(),
                Days = await DaysAsync(now),
                AiSpentToday = await _budget.SpentTodayAsync(),
                AiDailyLimit = _budget.Limit,
                ErrorsToday = await _db.ErrorLogs.CountAsync(e => e.IsError && e.LastAt >= now.AddDays(-1))
            };

            var users = _db.Users.AsNoTracking();
            if (search != null) users = users.Where(u => u.FullName.Contains(search) || u.Email!.Contains(search));
            // Süresi dolan paket ücretsiz sayılır (MembershipService.PlanOf ile aynı kural)
            if (plan == MembershipPlan.Free)
                users = users.Where(u => u.Plan == MembershipPlan.Free || u.PlanExpiresAt == null || u.PlanExpiresAt <= now);
            else if (plan != null)
                users = users.Where(u => (u.Plan == plan || (plan == MembershipPlan.Ten && u.Plan == MembershipPlan.Five)) && u.PlanExpiresAt > now);

            vm.MatchCount = await users.CountAsync();
            var rows = await RowsAsync(users.OrderByDescending(u => u.CreatedAt).ThenBy(u => u.Id)
                .Skip((vm.Page - 1) * PageSize).Take(PageSize + 1), now);
            vm.HasNext = rows.Count > PageSize;
            vm.Users = rows.Take(PageSize).ToList();
            return vm;
        }

        public async Task<ErrorLogVm> ErrorsAsync(int page)
        {
            page = Math.Max(1, page);
            var items = await _db.ErrorLogs.AsNoTracking().OrderByDescending(e => e.LastAt).ThenByDescending(e => e.Id)
                .Skip((page - 1) * PageSize).Take(PageSize + 1).ToListAsync();
            return new ErrorLogVm
            {
                Items = items.Take(PageSize).ToList(),
                HasNext = items.Count > PageSize,
                Page = page,
                TotalCount = await _db.ErrorLogs.CountAsync()
            };
        }

        public Task DeleteErrorAsync(int id) => _db.ErrorLogs.Where(e => e.Id == id).ExecuteDeleteAsync();

        private async Task<List<AdminUserRow>> RowsAsync(IQueryable<ApplicationUser> users, DateTime now)
        {
            var rows = await users.Select(u => new
            {
                User = u,
                Tests = _db.TestAttempts.Count(a => a.UserId == u.Id && a.SubmittedAt != null),
                Last = _db.TestAttempts.Where(a => a.UserId == u.Id).Max(a => (DateTime?)(a.LastSeenAt ?? a.SubmittedAt ?? a.StartedAt)),
                Writing = AiWriting.Count(w => w.TestAttempt.UserId == u.Id),
                Speaking = AiSpeaking.Count(s => s.TestAttempt.UserId == u.Id),
                StudyPlans = _db.StudyPlans.Count(p => p.UserId == u.Id)
            }).ToListAsync();

            return rows.Select(r =>
            {
                var plan = _membership.PlanOf(r.User, now);
                return new AdminUserRow(r.User.Id, r.User.FullName, r.User.Email, r.User.CreatedAt,
                    plan.Rules.Name, plan.ExpiresAt, r.Tests, r.Last,
                    Cost(r.Writing, r.Speaking, r.StudyPlans));
            }).ToList();
        }

        // Günler Türkiye saatine göre (UTC+3)
        private async Task<List<AdminDay>> DaysAsync(DateTime now)
        {
            var today = now.AddHours(3).Date;
            var since = today.AddDays(-(DayCount - 1)).AddHours(-3);

            var users = await CountByDayAsync(_db.Users.Where(u => u.CreatedAt >= since).Select(u => u.CreatedAt));
            var tests = await CountByDayAsync(_db.TestAttempts.Where(a => a.SubmittedAt >= since).Select(a => a.SubmittedAt!.Value));
            var writing = await CountByDayAsync(AiWriting.Where(w => w.CreatedAt >= since).Select(w => w.CreatedAt));
            var speaking = await CountByDayAsync(AiSpeaking.Where(s => s.CreatedAt >= since).Select(s => s.CreatedAt));
            var plans = await CountByDayAsync(_db.StudyPlans.Where(p => p.CreatedAt >= since).Select(p => p.CreatedAt));

            return Enumerable.Range(0, DayCount).Select(i => today.AddDays(-i))
                .Select(d => new AdminDay(d, users.GetValueOrDefault(d), tests.GetValueOrDefault(d),
                    writing.GetValueOrDefault(d), speaking.GetValueOrDefault(d), plans.GetValueOrDefault(d)))
                .ToList();
        }

        private static Task<Dictionary<DateTime, int>> CountByDayAsync(IQueryable<DateTime> times)
            => times.GroupBy(t => t.AddHours(3).Date)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count);

        public async Task<AdminUserVm?> UserAsync(string id)
        {
            var now = DateTime.UtcNow;
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id);
            if (user == null) return null;

            var submitted = _db.TestAttempts.Where(a => a.UserId == id && a.SubmittedAt != null);
            return new AdminUserVm
            {
                User = (await RowsAsync(_db.Users.AsNoTracking().Where(u => u.Id == id), now)).Single(),
                IsAdmin = _access.IsAdmin(user),
                CurrentPlan = _membership.PlanOf(user, now).Rules.Plan,
                TestsBySkill = await submitted.GroupBy(a => a.ExamTest.Skill)
                    .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count),
                AllTime = await UsageAsync(id, DateTime.MinValue),
                Last30Days = await UsageAsync(id, now.AddDays(-DayCount)),
                Recent = await submitted.OrderByDescending(a => a.SubmittedAt).Take(20)
                    .Select(a => new AdminAttemptRow(a.ExamTest.Title, a.SubmittedAt!.Value, a.Score, a.TotalQuestions, a.Band, a.MockExamId != null))
                    .ToListAsync()
            };
        }

        private async Task<AdminUsage> UsageAsync(string userId, DateTime since) => new(
            await AiWriting.CountAsync(w => w.TestAttempt.UserId == userId && w.CreatedAt >= since),
            await AiSpeaking.CountAsync(s => s.TestAttempt.UserId == userId && s.CreatedAt >= since),
            await _db.StudyPlans.CountAsync(p => p.UserId == userId && p.CreatedAt >= since));

        // Planı bugünden başlatır: süre ve test hakları baştan sayılır. Ücretsiz seçilirse paket hemen biter.
        public async Task<string?> SetPlanAsync(string id, MembershipPlan plan, int months, string adminId)
        {
            if (!Enum.IsDefined(plan)) return "Geçerli bir plan seç.";
            if (plan != MembershipPlan.Free && months is < 1 or > MaxMonths) return $"Süre 1 ile {MaxMonths} ay arasında olmalı.";

            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);
            if (user == null) return "Kullanıcı bulunamadı.";

            var now = DateTime.UtcNow;
            user.Plan = plan;
            user.PlanStartedAt = plan == MembershipPlan.Free ? null : now;
            user.PlanExpiresAt = plan == MembershipPlan.Free ? null : now.AddMonths(months);
            await _db.SaveChangesAsync();

            _logger.LogInformation("Plan elle değiştirildi: kullanıcı {UserId}, plan {Plan}, {Months} ay, yönetici {AdminId}", id, plan, months, adminId);
            return null;
        }
    }
}
