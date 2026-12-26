using IELTS_Project.Models;

namespace IELTS_Project.ViewModels
{
    public class PlansVm
    {
        public List<PlanCardVm> Plans { get; set; } = new();

        // Giriş yapmış kullanıcı için
        public MembershipPlan? Current { get; set; }
        public string? CurrentName { get; set; }   // satılmayan planda (Sınırsız, yönetici) kart yok, ad yine görünür
        public DateTime? ExpiresAt { get; set; }
        public bool PaidExpired { get; set; }

        // İlerleme sayfasından gelindiyse önerilen üst paket (?oner=Twenty)
        public MembershipPlan? Suggested { get; set; }
    }

    // Kart metinleri doğrudan plan kurallarından üretilir: kural değişince sayfa da değişir
    public class PlanCardVm
    {
        public MembershipPlan Plan { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string Duration { get; set; } = string.Empty;
        public string? TestCount { get; set; }   // dört bölümün toplamı; sınırsız planda yok
        public string Tagline { get; set; } = string.Empty;
        public List<(string Icon, string Text, bool Included)> Features { get; set; } = new();

        public static PlanCardVm From(PlanRules r)
        {
            var tests = r.MaxTestNumber switch
            {
                null => "Bütün testler (Listening, Reading, Writing, Speaking)",
                1 => "Her bölümün Test 1'i",
                int n => $"Her bölümde Test 1–{n}"
            };
            var runs = r.MaxRunsPerTest switch
            {
                null => "Her testi istediğin kadar çöz",
                1 => "Her test 1 kez",
                int n => $"Her test en fazla {n} kez (tam deneme dahil)"
            };
            var mocks = r.MaxMocks switch
            {
                null => "Tam deneme sınavı",
                1 => "1 tam deneme sınavı",
                int n => $"{n} tam deneme sınavı"
            };
            var plan = r.HasStudyPlan
                ? $"Yapay zekâ çalışma planı: {(r.StudyPlanPeriod.TotalDays >= 7 ? "haftada" : "günde")} {r.StudyPlans}"
                : "Yapay zekâ çalışma planı";
            var vocab = r.VocabPerDay switch
            {
                0 => "Kelime defteri",
                null => "Kelime defteri, kelime listeleri ve kelime oyunları",
                int n => $"Kelime defteri: günde {n} kelime; kelime listeleri ve oyunlar"
            };

            return new PlanCardVm
            {
                Plan = r.Plan,
                Name = r.Name,
                Summary = r.Summary,
                Duration = r.Months == 0 ? "Süresiz" : $"{r.Months} ay",
                TestCount = r.MaxTestNumber is int max ? $"{max * 4} bölüm testi" : null,
                Tagline = r.Plan switch
                {
                    MembershipPlan.Free => "Sınavı tanı",
                    MembershipPlan.Ten => "Düzenli pratik",
                    MembershipPlan.Twenty => "Kapsamlı hazırlık",
                    _ => "Eksiksiz hazırlık"
                },
                Features =
                {
                    ("tests", tests, true),
                    ("repeat", runs, true),
                    ("mock", mocks, true),
                    ("ai", "Writing ve Speaking için ayrıntılı yapay zekâ değerlendirmesi", true),
                    ("plan", plan, r.HasStudyPlan),
                    ("vocab", vocab, r.HasVocabulary)
                }
            };
        }
    }
}
