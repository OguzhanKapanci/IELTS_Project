using IELTS_Project.Data;
using IELTS_Project.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace IELTS_Project.Services
{
    // Site duyuruları (/Duyurular). Yeni duyuru sayısı her sayfanın menüsünde olduğu için bellekte tutulur, veritabanına nadiren gidilir.
    public class AnnouncementService
    {
        private const string CacheKey = "site-announcement";

        private readonly AppDbContext _db;
        private readonly IMemoryCache _cache;
        private readonly ILogger<AnnouncementService> _logger;

        public AnnouncementService(AppDbContext db, IMemoryCache cache, ILogger<AnnouncementService> logger)
        {
            _db = db;
            _cache = cache;
            _logger = logger;
        }

        // Yayındaki duyurular, yeniden eskiye
        public async Task<List<SiteAnnouncement>> CurrentAsync()
        {
            if (!_cache.TryGetValue(CacheKey, out List<SiteAnnouncement>? all) || all == null)
            {
                try
                {
                    all = await LoadAsync();
                }
                catch (Exception ex)
                {
                    // Duyuru okunamadı diye sayfa (özellikle hata sayfası) açılmaz olmasın
                    _logger.LogWarning(ex, "Duyurular okunamadı");
                    all = new();
                }
                _cache.Set(CacheKey, all, TimeSpan.FromMinutes(5));
            }
            return all.Where(a => !(a.EndsAt <= DateTime.UtcNow)).ToList();
        }

        private Task<List<SiteAnnouncement>> LoadAsync() =>
            _db.SiteAnnouncements.AsNoTracking().OrderByDescending(a => a.Id).ToListAsync();

        // days null ise kaldırılana kadar durur. Süresi bitmiş duyurular bu sırada silinir.
        public async Task AddAsync(string text, int? days)
        {
            var now = DateTime.UtcNow;
            await _db.SiteAnnouncements.Where(a => a.EndsAt <= now).ExecuteDeleteAsync();
            _db.SiteAnnouncements.Add(new SiteAnnouncement { Text = text, CreatedAt = now, EndsAt = days == null ? null : now.AddDays(days.Value) });
            await _db.SaveChangesAsync();
            _cache.Remove(CacheKey);
        }

        public async Task RemoveAsync(int id)
        {
            await _db.SiteAnnouncements.Where(a => a.Id == id).ExecuteDeleteAsync();
            _cache.Remove(CacheKey);
        }

        // Kullanıcının henüz açmadığı duyurular (kullanıcı menü için zaten yüklenmiş olur, ek sorgu yapılmaz)
        public async Task<int> NewCountAsync(ApplicationUser user) =>
            (await CurrentAsync()).Count(a => a.Id > user.SeenAnnouncementId);

        public async Task MarkSeenAsync(string userId, List<SiteAnnouncement> shown)
        {
            if (shown.Count == 0) return;
            var last = shown.Max(a => a.Id);
            await _db.Users.Where(u => u.Id == userId && u.SeenAnnouncementId < last)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.SeenAnnouncementId, last));
        }
    }
}
