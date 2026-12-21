using System.Net;
using System.Security.Cryptography;
using System.Text;
using IELTS_Project.Data;
using IELTS_Project.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace IELTS_Project.Services
{
    // E-postayla kayıt iki adımdır: bilgiler alınır ve adrese 6 haneli kod gönderilir; kod doğru girilince hesap açılır.
    // Google ile girişte kod istenmez, adresi Google doğrular.
    public class RegistrationService
    {
        public const int CodeMinutes = 10;
        public const int MaxAttempts = 5;          // bir kod için yanlış deneme
        public const int MaxSends = 5;             // bir kayıt için gönderilen kod
        public const int MaxSendsPerMailbox = 8;   // bir kutuya 24 saatte (başkasının kutusunu doldurmaya karşı)
        public const int MaxStartsPerIp = 20;      // bir IP'den saatte (okul gibi ortak ağlar için geniş)
        public static readonly TimeSpan ResendWait = TimeSpan.FromMinutes(1);
        public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);   // kaydın tamamlanması için toplam süre

        private readonly AppDbContext _db;
        private readonly UserManager<ApplicationUser> _users;
        private readonly EmailSender _email;
        private readonly IMemoryCache _cache;
        private readonly IWebHostEnvironment _env;
        private readonly ILogger<RegistrationService> _logger;

        public RegistrationService(AppDbContext db, UserManager<ApplicationUser> users, EmailSender email, IMemoryCache cache,
            IWebHostEnvironment env, ILogger<RegistrationService> logger)
        {
            _db = db;
            _users = users;
            _email = email;
            _cache = cache;
            _env = env;
            _logger = logger;
        }

        // Bilgiler uygunsa kodu gönderir ve kaydın numarasını döndürür; değilse nedenleri
        public async Task<(Guid? Id, List<string> Errors)> StartAsync(RegisterViewModel model, string? ip)
        {
            var user = NewUser(model.Email.Trim(), model.FullName.Trim());

            // Hesap açılırken uygulanacak kuralların aynısı (şifre, e-posta kullanımda mı); kod boşuna gönderilmesin
            var errors = new List<string>();
            foreach (var v in _users.UserValidators) errors.AddRange((await v.ValidateAsync(_users, user)).Errors.Select(e => e.Description));
            foreach (var v in _users.PasswordValidators) errors.AddRange((await v.ValidateAsync(_users, user, model.Password)).Errors.Select(e => e.Description));
            if (errors.Count > 0) return (null, errors.Distinct().ToList());

            var now = DateTime.UtcNow;
            var key = Mailbox.KeyOf(user.Email!);
            var dayAgo = now.AddDays(-1);
            var sent = await _db.PendingRegistrations.Where(p => p.MailboxKey == key && p.CreatedAt > dayAgo).SumAsync(p => p.SendCount);
            if (sent >= MaxSendsPerMailbox || !AllowIp(ip))
                return (null, new() { "Çok fazla kayıt denemesi yapıldı. Daha sonra tekrar dene ya da Google ile giriş yap." });

            var code = NewCode();
            var pending = new PendingRegistration
            {
                Id = Guid.NewGuid(),
                Email = user.Email!,
                MailboxKey = key,
                FullName = user.FullName,
                PasswordHash = _users.PasswordHasher.HashPassword(user, model.Password),
                SendCount = 1,
                CreatedAt = now,
                LastSentAt = now
            };
            pending.CodeHash = Hash(pending.Id, code);
            _db.PendingRegistrations.Add(pending);
            await _db.SaveChangesAsync();

            return await SendAsync(pending.Email, pending.FullName, code)
                ? (pending.Id, errors)
                : (null, new() { "Kod gönderilemedi. Biraz sonra tekrar dene ya da Google ile giriş yap." });
        }

        // Süresi geçmemiş kayıt; yoksa null
        public Task<PendingRegistration?> FindAsync(Guid id)
        {
            var since = DateTime.UtcNow - Lifetime;
            return _db.PendingRegistrations.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id && p.CreatedAt > since);
        }

        // Kod doğruysa hesabı açar. Hata metni null ise kullanıcı döner.
        public async Task<(ApplicationUser? User, string? Error)> ConfirmAsync(PendingRegistration pending, string? code)
        {
            code = new string((code ?? "").Where(char.IsAsciiDigit).ToArray());
            if (code.Length != 6) return (null, "E-postadaki 6 haneli kodu yaz.");

            // Deneme hakkı önce düşer: aynı anda gönderilen istekler sınırı aşamaz. Satır yeniden okunur, bu sırada yeni kod gitmiş olabilir.
            var oldest = DateTime.UtcNow.AddMinutes(-CodeMinutes);
            var counted = await _db.PendingRegistrations
                .Where(p => p.Id == pending.Id && p.CodeHash == pending.CodeHash && p.Attempts < MaxAttempts && p.LastSentAt > oldest)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Attempts, p => p.Attempts + 1));
            if (counted == 0) return (null, "Bu kod artık geçerli değil. Yeni kod iste.");

            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(pending.Id, code)), Encoding.ASCII.GetBytes(pending.CodeHash)))
            {
                var left = MaxAttempts - pending.Attempts - 1;
                return (null, left > 0 ? $"Kod yanlış. {left} deneme hakkın kaldı." : "Kod yanlış ve deneme hakkın bitti. Yeni kod iste.");
            }

            // Kaydı silen istek hesabı açar; düğmeye iki kez basılırsa ikincisi burada durur
            if (await _db.PendingRegistrations.Where(p => p.Id == pending.Id).ExecuteDeleteAsync() == 0)
                return (null, "Bu kayıt zaten tamamlandı. Giriş yapabilirsin.");

            var user = NewUser(pending.Email, pending.FullName);
            user.EmailConfirmed = true;
            user.PasswordHash = pending.PasswordHash;
            try
            {
                var result = await _users.CreateAsync(user);
                return result.Succeeded ? (user, null) : (null, result.Errors.First().Description);
            }
            catch (DbUpdateException)
            {
                // Aynı kutuyla iki kayıt aynı anda tamamlandı; veritabanı ikincisini kabul etmez
                return (null, "Bu e-posta kutusuyla açılmış bir hesap zaten var. O hesapla giriş yapabilirsin.");
            }
        }

        // Yeni kod gönderir; eskisi geçersiz olur. Başarılıysa null, değilse nedeni.
        public async Task<string?> ResendAsync(PendingRegistration pending)
        {
            if (pending.SendCount >= MaxSends) return "En fazla kod sayısına ulaştın. Daha sonra yeniden kayıt ol ya da Google ile giriş yap.";

            var now = DateTime.UtcNow;
            var before = now - ResendWait;
            var code = NewCode();
            var hash = Hash(pending.Id, code);
            var updated = await _db.PendingRegistrations
                .Where(p => p.Id == pending.Id && p.SendCount < MaxSends && p.LastSentAt <= before)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.CodeHash, hash)
                    .SetProperty(p => p.Attempts, 0)
                    .SetProperty(p => p.SendCount, p => p.SendCount + 1)
                    .SetProperty(p => p.LastSentAt, now));
            if (updated == 0) return "Yeni kod istemek için 1 dakika bekle.";

            return await SendAsync(pending.Email, pending.FullName, code) ? null : "Kod gönderilemedi. Biraz sonra tekrar dene.";
        }

        private static ApplicationUser NewUser(string email, string fullName) => new()
        {
            UserName = email,
            Email = email,
            FullName = fullName,
            CreatedAt = DateTime.UtcNow
        };

        private bool AllowIp(string? ip)
        {
            if (ip == null) return true;
            var counter = _cache.GetOrCreate("register-ip:" + ip, e =>
            {
                e.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
                return new int[1];
            })!;
            return Interlocked.Increment(ref counter[0]) <= MaxStartsPerIp;
        }

        private static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

        private static string Hash(Guid id, string code) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes($"{id:N}:{code}")));

        private async Task<bool> SendAsync(string to, string fullName, string code)
        {
            // Geliştirmede e-posta ayarı yoksa kod VS'nin çıktı penceresine yazılır (EmailSender). Yayında bu kabul edilmez.
            if (!_email.IsConfigured && !_env.IsDevelopment())
            {
                _logger.LogError("E-posta ayarları yok; kayıt kodu gönderilemiyor");
                return false;
            }

            try
            {
                var (html, text) = CodeEmail(fullName, code);
                await _email.SendAsync(to, "IELTS Practice: kayıt kodun", html, text);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Kayıt kodu gönderilemedi");
                return false;
            }
        }

        private static (string Html, string Text) CodeEmail(string fullName, string code)
        {
            var text = $"""
                Merhaba {fullName},

                IELTS Practice hesabını açmak için kodun: {code}

                Kod {CodeMinutes} dakika geçerlidir. Kodu kimseyle paylaşma.
                Bu kaydı sen başlatmadıysan bu e-postayı görmezden gelebilirsin; hesap açılmaz.
                """;

            var html = $"""
                <div style="font-family:Georgia,serif;max-width:520px;margin:0 auto;padding:24px;color:#1e180d;background:#fffcf8;border:1px solid #eadcc6;border-radius:10px">
                  <p style="font-size:20px;margin:0 0 16px"><strong>IELTS</strong> <em style="color:#8f5a4c">Practice</em></p>
                  <p style="font-family:Arial,sans-serif;font-size:15px;line-height:1.6">Merhaba {WebUtility.HtmlEncode(fullName)},</p>
                  <p style="font-family:Arial,sans-serif;font-size:15px;line-height:1.6">Hesabını açmak için bu kodu sitedeki kutuya yaz:</p>
                  <p style="margin:24px 0;font-family:Arial,sans-serif;font-size:30px;font-weight:bold;letter-spacing:6px">{code}</p>
                  <p style="font-family:Arial,sans-serif;font-size:13px;line-height:1.6;color:#5e5245">Kod {CodeMinutes} dakika geçerlidir. Kodu kimseyle paylaşma. Bu kaydı sen başlatmadıysan bu e-postayı görmezden gelebilirsin; hesap açılmaz.</p>
                </div>
                """;

            return (html, text);
        }
    }

    // Tamamlanmayan kayıtları ve süresi dolan ücretsiz hak izlerini siler (saatte bir; bilgi gereksiz yere durmasın)
    public class RegistrationCleanup : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<RegistrationCleanup> _logger;

        public RegistrationCleanup(IServiceScopeFactory scopes, ILogger<RegistrationCleanup> logger)
        {
            _scopes = scopes;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            do
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    // Bir kutuya 24 saatte gönderilen kodlar sayıldığı için satır 24 saat durur
                    var old = DateTime.UtcNow.AddDays(-1);
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    await db.PendingRegistrations.Where(p => p.CreatedAt < old).ExecuteDeleteAsync(stoppingToken);

                    var expired = DateTime.UtcNow.AddDays(-FreeRightsMemory.KeepDays);
                    await db.UsedFreeRights.Where(r => r.CreatedAt < expired).ExecuteDeleteAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Tamamlanmayan kayıtlar ya da eski izler silinemedi");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
    }
}
