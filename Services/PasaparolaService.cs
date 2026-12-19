using System.Collections.Concurrent;
using IELTS_Project.Data;
using IELTS_Project.Models;
using IELTS_Project.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // Pasaparola: A'dan Z'ye (X hariç) her harf için Türkçe ipucu verilir, İngilizce kelime yazılır.
    // Turlar SeedData/WordLists/pasaparola.txt dosyasındadır; ipuçları kelime listelerinden (veritabanı) gelir.
    public class PasaparolaService
    {
        public const int Seconds = 180;

        private sealed record Entry(int Round, string Letter, string Term, string? Meaning, string[] Also);

        private static readonly ConcurrentDictionary<string, List<Entry>> Cache = new();

        private readonly AppDbContext _db;
        private readonly List<Entry> _entries;
        private readonly ILogger<PasaparolaService> _logger;

        public PasaparolaService(AppDbContext db, IWebHostEnvironment env, ILogger<PasaparolaService> logger)
        {
            _db = db;
            _logger = logger;
            _entries = Cache.GetOrAdd(Path.Combine(env.ContentRootPath, "SeedData", "WordLists", "pasaparola.txt"), Load);
        }

        private static List<Entry> Load(string path)
        {
            if (!File.Exists(path)) return new();
            return File.ReadAllLines(path)
                .Where(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith('#'))
                .Skip(1)   // sütun başlıkları
                .Select(l => l.Split('|').Select(c => c.Trim()).ToArray())
                .Where(c => c.Length >= 5 && int.TryParse(c[0], out _))
                .Select(c => new Entry(int.Parse(c[0]), c[1], c[2], c[3].Length == 0 ? null : c[3],
                    c[4].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
                .ToList();
        }

        private List<int> Rounds => _entries.Select(e => e.Round).Distinct().OrderBy(r => r).ToList();

        public async Task<List<PasaparolaRoundVm>> RoundsAsync(string userId)
        {
            var best = await _db.PasaparolaResults.AsNoTracking().Where(r => r.UserId == userId).ToDictionaryAsync(r => r.Round);
            var rounds = Rounds;
            return rounds.Select((r, i) =>
            {
                var level = i * 10 / rounds.Count;
                return new PasaparolaRoundVm(r, level < 3 ? "Kolay" : level < 7 ? "Orta" : "Zor",
                    _entries.Count(e => e.Round == r), best.GetValueOrDefault(r));
            }).ToList();
        }

        public async Task<PasaparolaGameVm?> RoundAsync(int round)
        {
            var entries = _entries.Where(e => e.Round == round).OrderBy(e => e.Letter, StringComparer.Ordinal).ToList();
            if (entries.Count == 0) return null;

            // Aynı kelime birden çok listedeyse Speaking > IELTS > Oxford (kelime oyunuyla aynı sıra)
            static int Rank(WordListKind k) => k == WordListKind.Speaking ? 0 : k == WordListKind.Ielts ? 1 : 2;
            var keys = entries.Select(e => VocabularyService.KeyOf(e.Term)).ToList();
            var words = (await _db.WordListItems.AsNoTracking().Where(w => keys.Contains(w.TermKey)).ToListAsync())
                .GroupBy(w => w.TermKey).ToDictionary(g => g.Key, g => g.OrderBy(w => Rank(w.Kind)).ThenBy(w => w.Order).First());

            var questions = new List<PasaparolaQuestion>();
            foreach (var e in entries)
            {
                var word = words.GetValueOrDefault(VocabularyService.KeyOf(e.Term));
                var clue = e.Meaning ?? word?.Meaning;
                if (clue == null)
                {
                    _logger.LogWarning("Pasaparola tur {Round}, {Letter}: \"{Term}\" için anlam yok", round, e.Letter, e.Term);
                    continue;
                }
                questions.Add(new PasaparolaQuestion(e.Letter, clue, e.Term, e.Also));
            }

            var rounds = Rounds;
            var next = rounds.FirstOrDefault(r => r > round);
            return new PasaparolaGameVm { Round = round, NextRound = next == 0 ? null : next, Seconds = Seconds, Questions = questions };
        }

        // Sonucu kaydeder; daha çok doğru, eşitse daha kısa süre "en iyi" sayılır. Geçersiz sonuçta null.
        public async Task<PasaparolaResult?> SaveAsync(string userId, int round, int correct, int seconds)
        {
            var count = _entries.Count(e => e.Round == round);
            if (count == 0 || correct < 0 || correct > count || seconds < 0 || seconds > Seconds) return null;

            var r = await _db.PasaparolaResults.FirstOrDefaultAsync(x => x.UserId == userId && x.Round == round);
            if (r == null)
            {
                r = new PasaparolaResult { UserId = userId, Round = round, BestCorrect = correct, BestSeconds = seconds };
                _db.PasaparolaResults.Add(r);
            }
            else if (correct > r.BestCorrect || (correct == r.BestCorrect && seconds < r.BestSeconds))
            {
                r.BestCorrect = correct;
                r.BestSeconds = seconds;
            }
            r.Plays++;
            r.LastPlayedAt = DateTime.UtcNow;

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Aynı sonuç iki kez gönderildi (benzersiz indeks): ilki sayıldı
            }
            return r;
        }
    }
}
