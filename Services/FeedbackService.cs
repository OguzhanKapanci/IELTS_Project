using IELTS_Project.Data;
using IELTS_Project.Models;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // Soru ve görüşler. Kullanıcı yalnızca kendi mesajlarını görür; yönetici hepsini okur ve yanıtlar.
    public class FeedbackService
    {
        public const int DailyLimit = 5;
        public const int PageSize = 30;

        private readonly AppDbContext _db;

        public FeedbackService(AppDbContext db)
        {
            _db = db;
        }

        public static string KindName(FeedbackKind kind) => kind == FeedbackKind.Question ? "Soru" : "Görüş";

        // ---------------- Kullanıcı ----------------

        public Task<List<Feedback>> MineAsync(string userId)
            => _db.Feedbacks.AsNoTracking().Where(f => f.UserId == userId)
                .OrderByDescending(f => f.CreatedAt).Take(50).ToListAsync();

        // Son 24 saatte sınır dolduysa kaydetmez, false döner
        public async Task<bool> AddAsync(string userId, FeedbackInput input)
        {
            var since = DateTime.UtcNow.AddDays(-1);
            if (await _db.Feedbacks.CountAsync(f => f.UserId == userId && f.CreatedAt > since) >= DailyLimit) return false;

            _db.Feedbacks.Add(new Feedback
            {
                UserId = userId,
                Kind = input.Kind!.Value,
                Message = input.Message.Trim()
            });
            await _db.SaveChangesAsync();
            return true;
        }

        public Task MarkRepliesSeenAsync(string userId)
            => _db.Feedbacks.Where(f => f.UserId == userId && f.RepliedAt != null && f.ReplySeenAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.ReplySeenAt, DateTime.UtcNow));

        public Task<int> NewReplyCountAsync(string userId)
            => _db.Feedbacks.CountAsync(f => f.UserId == userId && f.RepliedAt != null && f.ReplySeenAt == null);

        // ---------------- Yönetici ----------------

        public Task<int> WaitingCountAsync() => _db.Feedbacks.CountAsync(f => f.HandledAt == null);

        public async Task<FeedbackAdminVm> ListAsync(bool showAll, FeedbackKind? kind, int page)
        {
            page = Math.Max(1, page);
            var query = _db.Feedbacks.AsNoTracking().Include(f => f.User).AsQueryable();
            if (!showAll) query = query.Where(f => f.HandledAt == null);
            if (kind != null) query = query.Where(f => f.Kind == kind);

            var items = await query.OrderByDescending(f => f.CreatedAt).ThenByDescending(f => f.Id)
                .Skip((page - 1) * PageSize).Take(PageSize + 1).ToListAsync();

            return new FeedbackAdminVm
            {
                Items = items.Take(PageSize).ToList(),
                HasNext = items.Count > PageSize,
                ShowAll = showAll,
                Kind = kind,
                Page = page,
                WaitingCount = await WaitingCountAsync(),
                TotalCount = await _db.Feedbacks.CountAsync()
            };
        }

        // Boş yanıt: yalnızca okundu işaretler
        public async Task HandleAsync(int id, string? reply)
        {
            var item = await _db.Feedbacks.FindAsync(id);
            if (item == null) return;

            item.HandledAt ??= DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(reply))
            {
                item.Reply = reply.Trim();
                item.RepliedAt = DateTime.UtcNow;
                item.ReplySeenAt = null;
            }
            await _db.SaveChangesAsync();
        }
    }
}
