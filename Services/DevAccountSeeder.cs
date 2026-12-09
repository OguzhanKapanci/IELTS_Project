using IELTS_Project.Models;
using Microsoft.AspNetCore.Identity;

namespace IELTS_Project.Services
{
    // Yalnızca geliştirmede: appsettings.Development.json'daki "DevTestAccounts" listesindeki
    // test kullanıcılarını oluşturur ve planlarını ayarlar (her plandan bir hesap ile sayfaları denemek için).
    // O dosya repoya girmez; yayındaki sitede bu kod hiç çalışmaz (Program.cs sadece Development'ta çağırır).
    // Var olan kullanıcının şifresine dokunulmaz, sadece planı ayarlanır.
    public static class DevAccountSeeder
    {
        private sealed class Account
        {
            public string? Email { get; set; }
            public string? Password { get; set; }   // sadece yeni hesap oluştururken gerekir
            public string? Plan { get; set; }
        }

        public static async Task RunAsync(IServiceProvider services, IConfiguration config, ILogger logger)
        {
            var accounts = config.GetSection("DevTestAccounts").Get<List<Account>>() ?? new();
            if (accounts.Count == 0) return;

            var users = services.GetRequiredService<UserManager<ApplicationUser>>();

            foreach (var a in accounts)
            {
                if (string.IsNullOrWhiteSpace(a.Email) || !Enum.TryParse<MembershipPlan>(a.Plan, true, out var plan))
                    continue;

                var user = await users.FindByEmailAsync(a.Email);
                if (user == null)
                {
                    if (string.IsNullOrWhiteSpace(a.Password)) continue;
                    user = new ApplicationUser
                    {
                        UserName = a.Email,
                        Email = a.Email,
                        EmailConfirmed = true,
                        FullName = "Test " + Plans.For(plan).Name
                    };
                    var created = await users.CreateAsync(user, a.Password);
                    if (!created.Succeeded)
                    {
                        logger.LogWarning("Test hesabı oluşturulamadı ({Plan}): {Errors}", plan,
                            string.Join(", ", created.Errors.Select(e => e.Description)));
                        continue;
                    }
                }

                // Planı ayarla; ücretli planın süresi dolduysa yenile
                var now = DateTime.UtcNow;
                if (user.Plan != plan || (plan != MembershipPlan.Free && !(user.PlanExpiresAt > now)))
                {
                    user.Plan = plan;
                    user.PlanStartedAt = plan == MembershipPlan.Free ? null : now;
                    user.PlanExpiresAt = plan == MembershipPlan.Free ? null : now.AddMonths(Plans.For(plan).Months);
                    await users.UpdateAsync(user);
                }
            }
        }
    }
}
