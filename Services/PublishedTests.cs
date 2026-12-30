using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.ViewModels;

namespace IELTS_Project.Services
{
    // Hangi testler yayında: bölümleri onaylanmış ve yönetici gizlememiş
    public static class PublishedTests
    {
        public const string HiddenText = "Bu test şu an düzeltiliyor, kısa süre sonra yeniden açılacak.";

        public static IQueryable<ExamTest> Published(this IQueryable<ExamTest> tests) =>
            tests.Where(t => t.HiddenAt == null && t.Passages.Any() && t.Passages.All(p => p.IsApproved));

        // Test listesi: gizlenen testi yalnızca onu çözmüş ya da yarım bırakmış kullanıcı görmeye devam eder,
        // yoksa yarım kalan denemesine ve eski sonucuna ulaşamazdı
        public static IQueryable<ExamTest> ListedFor(this IQueryable<ExamTest> tests, AppDbContext db, string? userId) =>
            tests.Where(t => t.Passages.Any() && t.Passages.All(p => p.IsApproved)
                && (t.HiddenAt == null || (userId != null && db.TestAttempts.Any(a =>
                    a.ExamTestId == t.Id && a.UserId == userId && a.MockExamId == null))));

        // Gizli testte ne sonuç ne de devam edilecek deneme varsa satırın bir işi yok
        public static List<TestListItemVm> WithoutUnusedHidden(this List<TestListItemVm> tests) =>
            tests.Where(t => !t.Hidden || t.AttemptCount > 0 || t.HasUnfinished).ToList();
    }
}
