using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// 1. SQL Server ve DbContext ayarı
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// 2. Identity kullanıcı yönetimi ayarları
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    // Şifre kuralları
    options.Password.RequireDigit = false;
    options.Password.RequiredLength = 6;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequireUppercase = false;
    options.Password.RequireLowercase = false;

    options.User.RequireUniqueEmail = true;
})
.AddEntityFrameworkStores<AppDbContext>()
.AddDefaultTokenProviders();

// Giriş yapmamış kullanıcı korumalı sayfaya girerse buraya yönlendirilir
builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
});

// 3. Sınav içeriğini JSON dosyalarından veritabanına aktaran servis
builder.Services.AddScoped<ExamImportService>();

// 4. OpenAI (anahtar user-secrets'ta): Writing/Speaking puanlaması, Speaking canlı oturumu
//    ve puanlamayı arka planda yapan kuyruk
builder.Services.AddHttpClient<OpenAIClient>(client =>
{
    client.BaseAddress = new Uri("https://api.openai.com/");
    client.Timeout = TimeSpan.FromMinutes(3);
});
builder.Services.AddScoped<WritingGrader>();
builder.Services.AddScoped<SpeakingGrader>();
builder.Services.AddSingleton<GradingQueue>();
builder.Services.AddHostedService<GradingWorker>();

builder.Services.AddControllersWithViews();

var app = builder.Build();

// 4. Uygulama açılırken: bekleyen migration'ları uygula, SeedData'daki sınavları yükle.
//    SeedData klasörü wwwroot dışında, çünkü içinde cevap anahtarları var (tarayıcıdan erişilmemeli).
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();

    var importer = scope.ServiceProvider.GetRequiredService<ExamImportService>();
    await importer.ImportFolderAsync(Path.Combine(app.Environment.ContentRootPath, "SeedData", "Reading"));
    await importer.ImportFolderAsync(Path.Combine(app.Environment.ContentRootPath, "SeedData", "Listening"));
    await importer.ImportFolderAsync(Path.Combine(app.Environment.ContentRootPath, "SeedData", "Writing"));
    await importer.ImportFolderAsync(Path.Combine(app.Environment.ContentRootPath, "SeedData", "Speaking"));
}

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
