namespace IELTS_Project.Models
{
    // Veritabanında sayı olarak saklanır; değerleri değiştirme (mevcut kullanıcıların planı bozulur)
    public enum MembershipPlan
    {
        Free = 0,
        Five = 1,
        Ten = 2,
        Unlimited = 3
    }

    // Bir planın kuralları. null = sınır yok.
    public sealed record PlanRules(
        MembershipPlan Plan,
        string Name,
        string Summary,
        int Months,                 // satın alınınca kaç ay geçerli (ücretsiz plan: 0, süresiz)
        int? MaxTestNumber,         // her bölümde ilk kaç test açık (Test 1 … Test N)
        int? MaxRunsPerTest,        // bir test en fazla kaç kez çözülebilir
        bool MockCountsPerTest,     // tam denemede çözülen bölüm o testin hakkından düşer mü
        int? MaxMocks,              // kaç tam deneme açılabilir
        int StudyPlans,             // çalışma planı hakkı (StudyPlanPeriod başına); 0 = yok
        TimeSpan StudyPlanPeriod,
        int? VocabPerDay)           // kelime defterine günde en fazla kaç kelime; 0 = defter kapalı.
                                    // Şu an her planda sınırsız: anlamlar kendi sözlüğümüzden gelir, masrafı yok
    {
        public bool HasStudyPlan => StudyPlans > 0;
        public bool HasVocabulary => VocabPerDay != 0;
    }

    public static class Plans
    {
        public static readonly PlanRules Free = new(
            MembershipPlan.Free, "Ücretsiz", "Her bölümün Test 1'i ve bir tam deneme",
            Months: 0, MaxTestNumber: 1, MaxRunsPerTest: 1, MockCountsPerTest: false, MaxMocks: 1,
            StudyPlans: 0, StudyPlanPeriod: TimeSpan.FromDays(7), VocabPerDay: null);

        public static readonly PlanRules Five = new(
            MembershipPlan.Five, "5'li paket", "Her bölümde ilk 5 test",
            Months: 1, MaxTestNumber: 5, MaxRunsPerTest: 2, MockCountsPerTest: true, MaxMocks: null,
            StudyPlans: 1, StudyPlanPeriod: TimeSpan.FromDays(7), VocabPerDay: null);

        public static readonly PlanRules Ten = new(
            MembershipPlan.Ten, "10'lu paket", "Her bölümde ilk 10 test",
            Months: 2, MaxTestNumber: 10, MaxRunsPerTest: 2, MockCountsPerTest: true, MaxMocks: null,
            StudyPlans: 2, StudyPlanPeriod: TimeSpan.FromDays(7), VocabPerDay: null);

        public static readonly PlanRules Unlimited = new(
            MembershipPlan.Unlimited, "Sınırsız", "Bütün testler, istediğin kadar",
            Months: 3, MaxTestNumber: null, MaxRunsPerTest: null, MockCountsPerTest: true, MaxMocks: null,
            StudyPlans: 1, StudyPlanPeriod: TimeSpan.FromDays(1), VocabPerDay: null);

        // Yönetici hesabı: satılan bir plan değil, hiçbir yerde sınır yok (Planlar sayfasında listelenmez)
        public static readonly PlanRules Admin = Unlimited with
        {
            Name = "Yönetici (sınırsız)", StudyPlans = int.MaxValue
        };

        public static readonly PlanRules[] All = { Free, Five, Ten, Unlimited };

        // Bir üst paket (Sınırsız'da yok)
        public static PlanRules? Next(MembershipPlan plan) => plan switch
        {
            MembershipPlan.Free => Five,
            MembershipPlan.Five => Ten,
            MembershipPlan.Ten => Unlimited,
            _ => null
        };

        public static PlanRules For(MembershipPlan plan) => plan switch
        {
            MembershipPlan.Five => Five,
            MembershipPlan.Ten => Ten,
            MembershipPlan.Unlimited => Unlimited,
            _ => Free
        };
    }
}
