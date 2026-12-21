using System.Security.Cryptography;
using System.Text;
using IELTS_Project.Data;
using IELTS_Project.Models;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // Hesap silinirken kullanılmış ücretsiz hakları hatırlar; aynı kutuyla dönen kişi kaldığı yerden devam eder.
    // Adres yerine HMAC özeti tutulur: veritabanını ele geçiren biri, ayarlardaki anahtar olmadan adresleri deneyerek bulamaz.
    // Ayar: AccountTrace:Key (en az 32 karakter, rastgele). Değişirse eski izler eşleşmez, haklar yenilenir.
    public class FreeRightsMemory
    {
        public const int KeepDays = 365;

        private readonly AppDbContext _db;
        private readonly byte[]? _key;

        public FreeRightsMemory(AppDbContext db, IConfiguration config)
        {
            _db = db;
            _key = IsConfigured(config) ? Encoding.UTF8.GetBytes(config["AccountTrace:Key"]!) : null;
        }

        public static bool IsConfigured(IConfiguration config) => config["AccountTrace:Key"]?.Trim().Length >= 32;

        // Bu kutunun önceki hesaplarında kullanılmış haklar: test numarası (ya da UsedFreeRight.MockExam) -> kaç kez
        public async Task<Dictionary<int, int>> LoadAsync(ApplicationUser user)
        {
            if (HashOf(user) is not string hash) return new();
            var since = DateTime.UtcNow.AddDays(-KeepDays);
            return await _db.UsedFreeRights
                .Where(r => r.MailboxHash == hash && r.CreatedAt > since)
                .ToDictionaryAsync(r => r.ExamTestId, r => r.Count);
        }

        // Hesap silinmeden hemen önce, aynı işlem (transaction) içinde çağrılır
        public async Task RememberAsync(ApplicationUser user, IReadOnlyDictionary<int, int> used)
        {
            if (HashOf(user) is not string hash) return;
            var rows = await _db.UsedFreeRights.Where(r => r.MailboxHash == hash).ToDictionaryAsync(r => r.ExamTestId);
            foreach (var (testId, count) in used)
            {
                if (count <= 0) continue;
                if (rows.TryGetValue(testId, out var row)) row.Count += count;
                else _db.UsedFreeRights.Add(new UsedFreeRight { MailboxHash = hash, ExamTestId = testId, Count = count, CreatedAt = DateTime.UtcNow });
            }
            await _db.SaveChangesAsync();
        }

        private string? HashOf(ApplicationUser user)
            => _key == null || string.IsNullOrEmpty(user.Email) ? null
                : Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(Mailbox.KeyOf(user.Email))));
    }
}
