using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Gizli anahtarlar (OpenAI, Gmail) user-secrets'ta. .NET bunları sadece Development'ta okur;
// arkadaşlara paylaşırken uygulama bu bilgisayarda "Production" modunda çalıştığı için orada da oku.
if (!builder.Environment.IsDevelopment())
    builder.Configuration.AddUserSecrets(typeof(Program).Assembly, optional: true);

// 1. SQL Server ve DbContext ayarı
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// 2. Identity kullanıcı yönetimi ayarları
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    // Şifre kuralları: en az 8 karakter ve en az bir harf (harf kontrolü LetterPasswordValidator'da)
    options.Password.RequiredLength = PasswordRules.MinLength;
    options.Password.RequireDigit = false;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequireUppercase = false;
    options.Password.RequireLowercase = false;

    // 5 yanlış şifre denemesinden sonra hesap 15 dakika kilitlenir (şifre tahminine karşı)
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    options.Lockout.AllowedForNewUsers = true;

    options.User.RequireUniqueEmail = true;
})
.AddEntityFrameworkStores<AppDbContext>()
.AddDefaultTokenProviders()
.AddErrorDescriber<TurkishIdentityErrorDescriber>()
.AddPasswordValidator<LetterPasswordValidator>()
.AddUserValidator<MailboxValidator>();

// Şifre sıfırlama bağlantısı 1 saat geçerli (varsayılan 1 gün)
builder.Services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.FromHours(1));

// E-posta (şifre sıfırlama). Gmail kullanıcı adı ve uygulama şifresi user-secrets'ta: Email:SmtpUser, Email:SmtpPassword
builder.Services.AddSingleton<EmailSender>();
builder.Services.AddScoped<RegistrationService>();          // kayıtta e-posta kodu
builder.Services.AddHostedService<RegistrationCleanup>();   // yarıda kalan kayıtları siler
builder.Services.AddMemoryCache(); // aynı adrese art arda sıfırlama e-postası gönderilmesini sınırlamak için

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";              // giriş yapmamış kullanıcı korumalı sayfaya girerse
    options.AccessDeniedPath = "/Account/AccessDenied"; // giriş yapmış ama yetkisi olmayan sayfaya girerse
});

// Silinen ya da şifresi değişen hesabın açık oturumları en geç 1 dakikada kapanır (varsayılan 30 dakika)
builder.Services.Configure<SecurityStampValidatorOptions>(options =>
{
    options.ValidationInterval = TimeSpan.FromMinutes(1);
    options.OnRefreshingPrincipal = context =>
    {
        AdminAccess.KeepSignInMethod(context.CurrentPrincipal, context.NewPrincipal);
        return Task.CompletedTask;
    };
});

// Google ile giriş: sadece anahtarlar girildiyse açılır (dotnet user-secrets'ta, koda yazılmaz)
//   Authentication:Google:ClientId, Authentication:Google:ClientSecret
var googleId = builder.Configuration["Authentication:Google:ClientId"];
var googleSecret = builder.Configuration["Authentication:Google:ClientSecret"];
if (!string.IsNullOrWhiteSpace(googleId) && !string.IsNullOrWhiteSpace(googleSecret))
{
    builder.Services.AddAuthentication().AddGoogle(options =>
    {
        options.ClientId = googleId;
        options.ClientSecret = googleSecret;
    });
}

// 3. Sınav içeriğini JSON dosyalarından veritabanına aktaran servis
builder.Services.AddScoped<ExamImportService>();

// 4. OpenAI (anahtar user-secrets'ta): Writing/Speaking puanlaması, Speaking canlı oturumu
//    ve puanlamayı arka planda yapan kuyruk
builder.Services.AddSingleton<AiBudget>();         // günlük yapay zekâ harcama sınırı
builder.Services.AddHttpClient<OpenAIClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["OpenAI:BaseUrl"] ?? "https://api.openai.com/"); // BaseUrl: yalnızca sahte sunucuyla deneme için
    client.Timeout = TimeSpan.FromMinutes(3);
});
builder.Services.AddScoped<WritingGrader>();
builder.Services.AddScoped<WritingOverallGrader>();
builder.Services.AddScoped<SpeakingGrader>();
builder.Services.AddScoped<MembershipService>();   // üyelik planları ve hakları
builder.Services.AddScoped<ProgressService>();     // İlerleme paneli
builder.Services.AddScoped<StudyPlanGenerator>();  // yapay zekâ çalışma planı
builder.Services.AddScoped<VocabularyService>();   // kelime defteri
builder.Services.AddSingleton<GlossaryService>();  // kelime defteri sözlüğü (SeedData/Glossary)
builder.Services.AddScoped<WordListImporter>();    // hazır kelime listeleri
builder.Services.AddScoped<WordGameService>();     // kelime oyunu
builder.Services.AddScoped<PasaparolaService>();   // pasaparola
builder.Services.AddScoped<FeedbackService>();     // soru ve görüşler
builder.Services.AddSingleton<AdminAccess>();      // hangi hesap yönetici (Admin:Email)
builder.Services.AddScoped<FreeRightsMemory>();    // silinen hesapta kullanılmış ücretsiz haklar
builder.Services.AddScoped<AccountDeletion>();     // hesap silme (kullanıcı ve yönetici)
builder.Services.AddScoped<AdminService>();        // yönetim sayfası
builder.Services.AddScoped<ContentFixService>();   // yönetim: test düzeltme ve gizleme
builder.Services.AddScoped<AnnouncementService>(); // site duyuruları
builder.Services.AddSingleton<GradingQueue>();
builder.Services.AddHostedService<GradingWorker>();

// Hata kaydı: hatalar veritabanına yazılır, Yönetim > Hatalar sayfasında görünür
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<ErrorLogQueue>();
builder.Services.AddSingleton<ILoggerProvider, ErrorLogProvider>();
builder.Services.AddHostedService<ErrorLogWriter>();

// Azure'da uygulama https portunu kendisi göremez; http ile gelen ziyaretçi 443'e yönlendirilsin
var onAzure = ProxyHeaders.OnAzure(builder.Configuration);
if (onAzure) builder.Services.AddHttpsRedirection(options => options.HttpsPort = 443);

builder.Services.AddControllersWithViews();

var app = builder.Build();

// Geliştirme aracı: Writing puanlamasını örnek yazılarla karşılaştır, sonra çık (bkz. Services/WritingCalibration.cs)
if (args.Length >= 2 && args[0] == "--calibrate-writing")
{
    await WritingCalibration.RunAsync(app.Services, args[1], args.Length >= 3 ? args[2] : null);
    return;
}

// Geliştirme aracı: Speaking puanlamasını örnek sınavlarla karşılaştır, sonra çık (bkz. Services/SpeakingCalibration.cs)
if (args.Length >= 2 && args[0] == "--calibrate-speaking")
{
    await SpeakingCalibration.RunAsync(app.Services, args[1], args.Length >= 3 ? args[2] : null);
    return;
}

// 4. Uygulama açılırken: bekleyen migration'ları uygula, SeedData'daki sınavları yükle.
//    SeedData klasörü wwwroot dışında, çünkü içinde cevap anahtarları var (tarayıcıdan erişilmemeli).
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();

    if (!FreeRightsMemory.IsConfigured(app.Configuration))
        app.Logger.LogError("AccountTrace:Key ayarı yok ya da 32 karakterden kısa; hesabını silip dönenlerin ücretsiz hakları yenilenir");

    // Kutu kuralından önce açılmış hesaplar: her kutunun ilk hesabı kutuyu tutar, varsa diğerleri olduğu gibi kalır
    var noKey = await db.Users.Where(u => u.MailboxKey == null && u.Email != null).OrderBy(u => u.CreatedAt).ToListAsync();
    if (noKey.Count > 0)
    {
        var taken = (await db.Users.Where(u => u.MailboxKey != null).Select(u => u.MailboxKey!).ToListAsync()).ToHashSet();
        foreach (var u in noKey)
            if (taken.Add(Mailbox.KeyOf(u.Email!))) u.MailboxKey = Mailbox.KeyOf(u.Email!);
        await db.SaveChangesAsync();
    }

    var importer = scope.ServiceProvider.GetRequiredService<ExamImportService>();
    await importer.ImportFolderAsync(Path.Combine(app.Environment.ContentRootPath, "SeedData", "Reading"));
    await importer.ImportFolderAsync(Path.Combine(app.Environment.ContentRootPath, "SeedData", "Listening"));
    await importer.ImportFolderAsync(Path.Combine(app.Environment.ContentRootPath, "SeedData", "Writing"));
    await importer.ImportFolderAsync(Path.Combine(app.Environment.ContentRootPath, "SeedData", "Speaking"));

    // Hazır kelime listeleri (IELTS sık kelimeler, Oxford seçkisi, Speaking konu kelimeleri)
    var words = scope.ServiceProvider.GetRequiredService<WordListImporter>();
    await words.ImportFolderAsync(Path.Combine(app.Environment.ContentRootPath, "SeedData", "WordLists"));

    // Geliştirmede her üyelik planından bir test hesabı (appsettings.Development.json, repoya girmez)
    if (app.Environment.IsDevelopment())
        await DevAccountSeeder.RunAsync(scope.ServiceProvider, app.Configuration, app.Logger);
}

// Bir aracının (Azure, Cloudflare Tunnel, Dev Tunnels) arkasında: ziyaretçi https ile gelir, uygulamaya http ile ulaşır.
// Asıl protokol ve IP aracının başlıklarından okunur (Google girişi doğru https adresini göstersin, gereksiz
// yönlendirme olmasın). Hangi başlığa güvenileceği: Services/ProxyHeaders.cs. Diğer her şeyden önce çalışmalı.
app.UseForwardedHeaders(ProxyHeaders.Options(onAzure));

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();

// 5. Kimlik doğrulama middleware (sıralama önemli: önce Authentication, sonra Authorization)
app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();
