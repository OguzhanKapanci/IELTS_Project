using System.Net;
using System.Net.Mail;

namespace IELTS_Project.Services
{
    // E-posta gönderir (şu an sadece şifre sıfırlama). Standart SMTP: Gmail, Brevo vb. hepsiyle çalışır,
    // servis değiştirmek için sadece ayarlar değişir.
    //
    // Ayarlar:
    //   appsettings.json -> Email:Host, Email:Port, Email:FromName   (gizli değil)
    //   dotnet user-secrets -> Email:SmtpUser, Email:SmtpPassword    (asla koda/GitHub'a yazılmaz)
    //
    // Gmail: SmtpUser = Gmail adresin, SmtpPassword = Google hesabında oluşturulan 16 harflik "uygulama şifresi".
    // Kullanıcı adı/şifre girilmemişse e-posta gönderilmez; içerik (bağlantı dahil) loga yazılır.
    // Bu sadece geliştirme içindir: canlı ortamda ayarlar mutlaka girilmeli.
    public class EmailSender
    {
        private readonly IConfiguration _config;
        private readonly ILogger<EmailSender> _logger;

        public EmailSender(IConfiguration config, ILogger<EmailSender> logger)
        {
            _config = config;
            _logger = logger;
        }

        public bool IsConfigured =>
            !string.IsNullOrWhiteSpace(_config["Email:SmtpUser"]) && !string.IsNullOrWhiteSpace(_config["Email:SmtpPassword"]);

        public async Task SendAsync(string to, string subject, string htmlBody, string textBody, CancellationToken ct = default)
        {
            if (!IsConfigured)
            {
                _logger.LogWarning("E-posta ayarları yok (Email:SmtpUser / Email:SmtpPassword); e-posta GÖNDERİLMEDİ.\nAlıcı: {To}\nKonu: {Subject}\n{Body}",
                    to, subject, textBody);
                return;
            }

            var user = _config["Email:SmtpUser"]!;
            var host = _config["Email:Host"] ?? "smtp.gmail.com";
            var port = int.TryParse(_config["Email:Port"], out var p) ? p : 587;
            // Gmail, gönderen adresin giriş yapılan hesapla aynı olmasını ister
            var from = new MailAddress(_config["Email:FromAddress"] ?? user, _config["Email:FromName"] ?? "IELTS Practice");

            using var message = new MailMessage { From = from, Subject = subject, Body = textBody, IsBodyHtml = false };
            message.To.Add(to);
            message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(htmlBody, null, "text/html"));

            using var client = new SmtpClient(host, port)
            {
                EnableSsl = true, // 587: STARTTLS
                DeliveryMethod = SmtpDeliveryMethod.Network,
                UseDefaultCredentials = false,
                Credentials = new NetworkCredential(user, _config["Email:SmtpPassword"])
            };

            await client.SendMailAsync(message, ct);
            _logger.LogInformation("E-posta gönderildi: {Subject} -> {To}", subject, to);
        }
    }
}
