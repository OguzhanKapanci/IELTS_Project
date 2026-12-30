using IELTS_Project.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Data
{
    public class AppDbContext : IdentityDbContext<ApplicationUser>
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
        {
        }

        public DbSet<ExamTest> ExamTests => Set<ExamTest>();
        public DbSet<ExamPassage> ExamPassages => Set<ExamPassage>();
        public DbSet<QuestionGroup> QuestionGroups => Set<QuestionGroup>();
        public DbSet<Question> Questions => Set<Question>();
        public DbSet<TestAttempt> TestAttempts => Set<TestAttempt>();
        public DbSet<AttemptAnswer> AttemptAnswers => Set<AttemptAnswer>();
        public DbSet<WritingSubmission> WritingSubmissions => Set<WritingSubmission>();
        public DbSet<SpeakingSubmission> SpeakingSubmissions => Set<SpeakingSubmission>();
        public DbSet<MockExam> MockExams => Set<MockExam>();
        public DbSet<StudyPlan> StudyPlans => Set<StudyPlan>();
        public DbSet<VocabularyEntry> VocabularyEntries => Set<VocabularyEntry>();
        public DbSet<WordListItem> WordListItems => Set<WordListItem>();
        public DbSet<WordGameProgress> WordGameProgress => Set<WordGameProgress>();
        public DbSet<WordFavorite> WordFavorites => Set<WordFavorite>();
        public DbSet<PasaparolaResult> PasaparolaResults => Set<PasaparolaResult>();
        public DbSet<Feedback> Feedbacks => Set<Feedback>();
        public DbSet<AiUsage> AiUsages => Set<AiUsage>();
        public DbSet<ErrorLog> ErrorLogs => Set<ErrorLog>();
        public DbSet<ContentFix> ContentFixes => Set<ContentFix>();
        public DbSet<SiteAnnouncement> SiteAnnouncements => Set<SiteAnnouncement>();
        public DbSet<PendingRegistration> PendingRegistrations => Set<PendingRegistration>();
        public DbSet<UsedFreeRight> UsedFreeRights => Set<UsedFreeRight>();

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            // Kelime defteri: bir kullanıcının defterinde aynı kelime bir kez
            builder.Entity<VocabularyEntry>().HasIndex(v => new { v.UserId, v.TermKey }).IsUnique();
            builder.Entity<VocabularyEntry>().HasIndex(v => new { v.UserId, v.NextReviewAt });
            builder.Entity<VocabularyEntry>().Property(v => v.SourceSkill).HasConversion<string>().HasMaxLength(20);

            // Hazır kelime listeleri: bir listede (ve Speaking'de bir konuda) aynı kelime bir kez
            builder.Entity<WordListItem>().Property(w => w.Kind).HasConversion<string>().HasMaxLength(20);
            builder.Entity<WordListItem>().HasIndex(w => new { w.Kind, w.Topic, w.TermKey }).IsUnique();

            // Kelime oyunu: kullanıcı başına kelime bir kez
            builder.Entity<WordGameProgress>().HasIndex(p => new { p.UserId, p.TermKey }).IsUnique();

            // Pasaparola: kullanıcının her turda tek bir en iyi sonucu
            builder.Entity<PasaparolaResult>().HasIndex(r => new { r.UserId, r.Round }).IsUnique();

            // Favoriler: kullanıcı başına kelime bir kez
            builder.Entity<WordFavorite>().HasIndex(f => new { f.UserId, f.TermKey }).IsUnique();

            // Soru ve görüşler: kullanıcı kendi listesini, yönetici bekleyenleri çeker
            builder.Entity<Feedback>().Property(f => f.Kind).HasConversion<string>().HasMaxLength(20);
            builder.Entity<Feedback>().HasIndex(f => new { f.UserId, f.CreatedAt });
            builder.Entity<Feedback>().HasIndex(f => new { f.HandledAt, f.CreatedAt });

            // Yapay zekâ harcaması: günün toplamı tarihe göre çekilir
            builder.Entity<AiUsage>().Property(u => u.Kind).HasConversion<string>().HasMaxLength(20);
            builder.Entity<AiUsage>().HasIndex(u => u.CreatedAt);

            // Bir posta kutusuyla tek hesap (boş olanlar sayılmaz: kuraldan önce açılmış mükerrer hesaplar)
            builder.Entity<ApplicationUser>().Property(u => u.MailboxKey).HasMaxLength(256);
            builder.Entity<ApplicationUser>().HasIndex(u => u.MailboxKey).IsUnique();

            // Kodu henüz girilmemiş kayıtlar
            builder.Entity<PendingRegistration>(e =>
            {
                e.Property(p => p.Id).ValueGeneratedNever();
                e.Property(p => p.Email).HasMaxLength(256);
                e.Property(p => p.MailboxKey).HasMaxLength(256);
                e.Property(p => p.FullName).HasMaxLength(100);
                e.Property(p => p.CodeHash).HasMaxLength(64);
                e.HasIndex(p => new { p.MailboxKey, p.CreatedAt });
            });

            // Silinen hesaplarda kullanılmış ücretsiz haklar
            builder.Entity<UsedFreeRight>(e =>
            {
                e.Property(r => r.MailboxHash).HasMaxLength(64);
                e.HasIndex(r => new { r.MailboxHash, r.ExamTestId }).IsUnique();
            });

            // Hata kaydı: aynı hata tek satır
            builder.Entity<ErrorLog>(e =>
            {
                e.Property(x => x.Fingerprint).HasMaxLength(64);
                e.HasIndex(x => x.Fingerprint).IsUnique();
                e.HasIndex(x => x.LastAt);
                e.Property(x => x.Source).HasMaxLength(ErrorLog.MaxSource);
                e.Property(x => x.Message).HasMaxLength(ErrorLog.MaxMessage);
                e.Property(x => x.Path).HasMaxLength(ErrorLog.MaxPath);
            });

            // Yönetim panelinden yapılan düzeltmeler: bir bölümün aynı yeri için tek kayıt
            builder.Entity<ContentFix>().Property(f => f.Path).HasMaxLength(ContentFix.MaxPath);
            builder.Entity<ContentFix>().HasIndex(f => new { f.ExamPassageId, f.Path }).IsUnique();
            builder.Entity<SiteAnnouncement>().Property(a => a.Text).HasMaxLength(SiteAnnouncement.MaxText);

            // Tam deneme: kullanıcı silinince denemeleri zaten siliniyor; ikinci bir silme yolu açmamak için Restrict
            builder.Entity<TestAttempt>()
                .HasOne(a => a.MockExam)
                .WithMany(m => m.Attempts)
                .HasForeignKey(a => a.MockExamId)
                .OnDelete(DeleteBehavior.Restrict);

            // Speaking: bir denemede tek bir konuşma kaydı
            builder.Entity<SpeakingSubmission>().Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
            builder.Entity<SpeakingSubmission>()
                .HasOne(s => s.TestAttempt)
                .WithOne(a => a.SpeakingSubmission)
                .HasForeignKey<SpeakingSubmission>(s => s.TestAttemptId);

            // Writing: bir denemede her görev için tek bir metin
            builder.Entity<WritingSubmission>().Property(w => w.Status).HasConversion<string>().HasMaxLength(20);
            builder.Entity<WritingSubmission>().HasIndex(w => new { w.TestAttemptId, w.ExamPassageId }).IsUnique();
            builder.Entity<WritingSubmission>()
                .HasOne(w => w.ExamPassage)
                .WithMany()
                .HasForeignKey(w => w.ExamPassageId)
                .OnDelete(DeleteBehavior.Restrict); // görev silinirse geçmiş yazılar otomatik silinmesin

            // Enum'lar veritabanında okunabilir metin olarak saklansın
            builder.Entity<ExamTest>().Property(t => t.Skill).HasConversion<string>().HasMaxLength(20);
            builder.Entity<QuestionGroup>().Property(g => g.Type).HasConversion<string>().HasMaxLength(40);

            // Aynı başlıkla iki test olmasın (import tekrar çalışınca çift kayıt oluşmasın)
            builder.Entity<ExamTest>().HasIndex(t => t.Title).IsUnique();

            // Bir testte aynı sıra numaralı iki passage olmasın
            builder.Entity<ExamPassage>().HasIndex(p => new { p.ExamTestId, p.Order }).IsUnique();

            // Bir grupta aynı numaralı iki soru olmasın
            builder.Entity<Question>().HasIndex(q => new { q.QuestionGroupId, q.Number }).IsUnique();

            // Bir denemede aynı soruya iki cevap kaydı olmasın
            builder.Entity<AttemptAnswer>().HasIndex(a => new { a.TestAttemptId, a.QuestionId }).IsUnique();

            // SQL Server'da "multiple cascade paths" hatasını önlemek için:
            // Soru silinirse geçmiş cevaplar otomatik silinmesin, test silinirse denemeler otomatik silinmesin.
            builder.Entity<AttemptAnswer>()
                .HasOne(a => a.Question)
                .WithMany()
                .HasForeignKey(a => a.QuestionId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<TestAttempt>()
                .HasOne(a => a.ExamTest)
                .WithMany()
                .HasForeignKey(a => a.ExamTestId)
                .OnDelete(DeleteBehavior.Restrict);
        }
    }
}