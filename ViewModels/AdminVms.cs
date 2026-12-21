using IELTS_Project.Models;

namespace IELTS_Project.ViewModels
{
    // Bir günün özeti (Türkiye saatiyle)
    public sealed record AdminDay(DateTime Day, int NewUsers, int Tests, int Writing, int Speaking, int StudyPlans)
    {
        public decimal Cost => Services.AdminService.Cost(Writing, Speaking, StudyPlans);
    }

    public sealed record AdminUserRow(string Id, string FullName, string? Email, DateTime CreatedAt,
        string PlanName, DateTime? PlanExpiresAt, int Tests, DateTime? LastActivity, decimal Cost);

    // Yapay zekâ kullanımı ve tahmini maliyeti. Writing görev başına sayılır (bir sınavda iki görev var).
    public sealed record AdminUsage(int Writing, int Speaking, int StudyPlans)
    {
        public decimal WritingCost => Services.AdminService.Cost(Writing, 0, 0);
        public decimal SpeakingCost => Services.AdminService.Cost(0, Speaking, 0);
        public decimal StudyPlanCost => Services.AdminService.Cost(0, 0, StudyPlans);
        public decimal Cost => Services.AdminService.Cost(Writing, Speaking, StudyPlans);
    }

    public class AdminOverviewVm
    {
        public int TotalUsers { get; set; }
        public int PaidUsers { get; set; }
        public int ActiveUsers { get; set; }          // son 7 günde test başlatan
        public List<AdminDay> Days { get; set; } = new();   // son 30 gün, yeniden eskiye

        public decimal AiSpentToday { get; set; }     // günlük sınırın sayacı (AiBudget)
        public decimal AiDailyLimit { get; set; }
        public int ErrorsToday { get; set; }          // son 24 saatte görülen farklı hata

        public List<AdminUserRow> Users { get; set; } = new();
        public string? Search { get; set; }
        public MembershipPlan? Plan { get; set; }
        public int Page { get; set; }
        public bool HasNext { get; set; }
        public int MatchCount { get; set; }
    }

    public sealed record AdminAttemptRow(string Title, DateTime SubmittedAt, int? Score, int TotalQuestions, double? Band, bool Mock);

    public class AdminUserVm
    {
        public AdminUserRow User { get; set; } = null!;
        public bool IsAdmin { get; set; }
        public MembershipPlan CurrentPlan { get; set; }
        public Dictionary<ExamSkill, int> TestsBySkill { get; set; } = new();
        public AdminUsage AllTime { get; set; } = null!;
        public AdminUsage Last30Days { get; set; } = null!;
        public List<AdminAttemptRow> Recent { get; set; } = new();
    }
}
