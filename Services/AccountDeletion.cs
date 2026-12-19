using IELTS_Project.Data;
using IELTS_Project.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // Hesabı ve bütün çalışmalarını kalıcı olarak siler. Kullanıcının kendi silmesi ve yöneticinin silmesi aynı yolu kullanır.
    public class AccountDeletion
    {
        private readonly AppDbContext _db;
        private readonly UserManager<ApplicationUser> _users;
        private readonly ILogger<AccountDeletion> _logger;

        public AccountDeletion(AppDbContext db, UserManager<ApplicationUser> users, ILogger<AccountDeletion> logger)
        {
            _db = db;
            _users = users;
            _logger = logger;
        }

        public async Task<bool> DeleteAsync(ApplicationUser user)
        {
            // Önce denemeler, sonra tam denemeler (aralarındaki ilişki Restrict). Cevaplar, yazılar ve konuşmalar
            // denemeyle; kelime defteri, planlar ve mesajlar kullanıcıyla birlikte veritabanında silinir.
            await using var tx = await _db.Database.BeginTransactionAsync();
            await _db.TestAttempts.Where(a => a.UserId == user.Id).ExecuteDeleteAsync();
            await _db.MockExams.Where(m => m.UserId == user.Id).ExecuteDeleteAsync();

            var result = await _users.DeleteAsync(user);
            if (!result.Succeeded)
            {
                await tx.RollbackAsync();
                _logger.LogError("Hesap silinemedi: {Errors}", string.Join("; ", result.Errors.Select(e => e.Code)));
                return false;
            }
            await tx.CommitAsync();
            return true;
        }
    }
}
