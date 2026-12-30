using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using IELTS_Project.Data;
using IELTS_Project.Models;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // Hata kaydı üç parçadır:
    //   ErrorLogProvider  uygulamanın loglarını dinler, hataları (ve sitenin kendi uyarılarını) kuyruğa koyar
    //   ErrorLogQueue     istek beklemesin diye aradaki kuyruk; dolarsa yeni kayıt atılır, site yavaşlamaz
    //   ErrorLogWriter    kuyruktakileri arka planda veritabanına yazar, eskileri siler
    // Yönetim > Hatalar sayfası bunları gösterir.
    public class ErrorLogQueue
    {
        private readonly Channel<ErrorLog> _channel = Channel.CreateBounded<ErrorLog>(
            new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropWrite });

        public void Add(ErrorLog entry) => _channel.Writer.TryWrite(entry);

        public IAsyncEnumerable<ErrorLog> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
    }

    public sealed class ErrorLogProvider : ILoggerProvider
    {
        // Kaydedilmeyenler:
        // - EF: aynı hata isteğin hatası olarak zaten gelir; ayrıca yazıcının kendi hatası sonsuz döngü kurmasın
        // - Antiforgery: süresi geçmiş formlar ve botlar, sitenin hatası değil
        // - ErrorLogWriter: kendi hatasını kendine yazamaz
        // - BrowserToolsForwarder: Visual Studio'nun sayfa yenileme aracı, yayındaki sitede yok
        private static readonly string[] Ignored =
        {
            "Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore.Antiforgery", typeof(ErrorLogWriter).FullName!
        };

        // Bu sınıfın uyarısı e-postanın alıcısını ve şifre sıfırlama bağlantısını içerir; asla saklanmaz
        private static readonly string EmailCategory = typeof(EmailSender).FullName!;

        private readonly ErrorLogQueue _queue;
        private readonly IHttpContextAccessor _http;

        public ErrorLogProvider(ErrorLogQueue queue, IHttpContextAccessor http)
        {
            _queue = queue;
            _http = http;
        }

        public ILogger CreateLogger(string category)
        {
            if (Ignored.Any(category.StartsWith) || category.EndsWith("BrowserToolsForwarder")) return Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
            var ownCode = category.StartsWith("IELTS_Project.") && category != EmailCategory;
            return new Logger(this, category, ownCode ? LogLevel.Warning : LogLevel.Error);
        }

        public void Dispose() { }

        private sealed class Logger(ErrorLogProvider owner, string category, LogLevel min) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => level >= min && level != LogLevel.None;

            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
            {
                // Kullanıcı sayfadan çıktığı için yarıda kalan ya da bozuk gelen istek sitenin hatası değildir
                if (!IsEnabled(level) || ex is OperationCanceledException or BadHttpRequestException) return;

                // Sabit metin ("{Id} değerlendirilemedi"): numarası farklı olan aynı hatalar tek satırda toplansın
                var template = (state as IEnumerable<KeyValuePair<string, object?>>)?
                    .FirstOrDefault(p => p.Key == "{OriginalFormat}").Value as string ?? "";
                // Yakalanmamış hatalarda asıl bilgi hatanın kendisindedir, log cümlesi hep aynıdır
                var message = ex != null && !category.StartsWith("IELTS_Project.")
                    ? $"{ex.GetType().Name}: {ex.Message}"
                    : format(state, null) + (ex == null ? "" : $" ({ex.GetType().Name}: {ex.Message})");

                var http = owner._http.HttpContext;
                // Yakalanmamış hatada istek o sırada hata sayfasına çevrilmiş olur; asıl adres bu özellikte durur
                var path = http?.Features.Get<IExceptionHandlerPathFeature>()?.Path ?? http?.Request.Path.Value;
                var now = DateTime.UtcNow;
                owner._queue.Add(new ErrorLog
                {
                    Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                        $"{level >= LogLevel.Error}|{category}|{template}|{ex?.GetType().FullName}|{Place(ex)}"))),
                    IsError = level >= LogLevel.Error,
                    Source = Cut(category[(category.LastIndexOf('.') + 1)..], ErrorLog.MaxSource)!,
                    Message = Cut(Clean(message), ErrorLog.MaxMessage)!,
                    // Adresin soru işaretinden sonrası (e-posta, sıfırlama anahtarı olabilir) kaydedilmez
                    Path = http == null ? null : Cut(Clean($"{http.Request.Method} {path}"), ErrorLog.MaxPath),
                    Detail = ex == null ? null : Cut(Clean(ex.ToString()), ErrorLog.MaxDetail),
                    Count = 1,
                    FirstAt = now,
                    LastAt = now
                });
            }
        }

        // Hatanın çıktığı yer: varsa sitenin kendi kodundaki ilk satır
        private static string Place(Exception? ex)
        {
            var lines = ex?.StackTrace?.Split('\n') ?? Array.Empty<string>();
            return (lines.FirstOrDefault(l => l.Contains("IELTS_Project.")) ?? lines.FirstOrDefault() ?? "").Trim();
        }

        // Hata metnine karışmış olabilecek e-posta adresi ve API anahtarı silinir
        public static string Clean(string text)
        {
            text = Regex.Replace(text, @"[^\s@<>""'(),;:]+@[^\s@<>""'(),;:]+", "[e-posta]");
            return Regex.Replace(text, @"\b(sk|ek)[-_][A-Za-z0-9_\-*]{6,}", "[anahtar]");
        }

        private static string? Cut(string? text, int max) => text?.Length > max ? text[..max] : text;
    }

    public class ErrorLogWriter : BackgroundService
    {
        private static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

        private readonly ErrorLogQueue _queue;
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<ErrorLogWriter> _logger;

        public ErrorLogWriter(ErrorLogQueue queue, IServiceScopeFactory scopes, ILogger<ErrorLogWriter> logger)
        {
            _queue = queue;
            _scopes = scopes;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await foreach (var entry in _queue.ReadAllAsync(stoppingToken))
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    await SaveAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), entry, stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    // Veritabanı kapalıysa buraya düşer; hata yine sunucunun kendi logunda (Azure: Log stream) görünür
                    _logger.LogWarning("Hata kaydı veritabanına yazılamadı: {Message}", ex.Message);
                }
            }
        }

        private static async Task SaveAsync(AppDbContext db, ErrorLog entry, CancellationToken ct)
        {
            var updated = await db.ErrorLogs.Where(e => e.Fingerprint == entry.Fingerprint)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(e => e.Count, e => e.Count + 1)
                    .SetProperty(e => e.LastAt, entry.LastAt)
                    .SetProperty(e => e.Message, entry.Message)
                    .SetProperty(e => e.Path, entry.Path)
                    .SetProperty(e => e.Detail, entry.Detail), ct);
            if (updated > 0) return;

            db.ErrorLogs.Add(entry);
            await db.SaveChangesAsync(ct);

            // 30 gündür tekrarlamayan hatalar silinir
            var old = DateTime.UtcNow - KeepFor;
            await db.ErrorLogs.Where(e => e.LastAt < old).ExecuteDeleteAsync(ct);
        }
    }
}
