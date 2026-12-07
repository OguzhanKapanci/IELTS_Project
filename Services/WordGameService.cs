using IELTS_Project.Data;
using IELTS_Project.Models;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // Kelime oyunu: İngilizce kelime sorulur, 4 Türkçe şıktan doğrusu 20 saniyede seçilir.
    // Sorular kullanıcının defterindeki (anlamı gelmiş) kelimelerden ve tüm hazır listelerden karışık gelir.
    // Bir kelime toplam RetireAfter kez doğru bilinince artık sorulmaz; anlamı diğer sorularda yanlış şık olarak çıkmaya devam eder.
    public class WordGameService
    {
        public const int RetireAfter = 3;
        public const int QuestionsPerRound = 10;
        public const int SecondsPerQuestion = 20;

        private readonly AppDbContext _db;

        public WordGameService(AppDbContext db) => _db = db;

        // Oyundaki bir kelime (defterden ya da bir listeden)
        public record WordCard(string TermKey, string Term, string Meaning, string? PartOfSpeech, string? Level,
            string Source, string? Example, string? ExampleTr);

        public record GameQuestion(string Key, string Term, string? PartOfSpeech, string? Level, string Source,
            List<string> Options, int Answer, int Correct, string? Example, string? ExampleTr);

        public record GameStats(int Total, int Retired, int InProgress);

        // Kullanıcının oyunda karşılaşabileceği tüm kelimeler. Aynı kelime birden çok yerdeyse:
        // defter > Speaking > IELTS > Oxford (ilk bulunanın anlamı kullanılır).
        private async Task<List<WordCard>> PoolAsync(string userId)
        {
            var notebook = await _db.VocabularyEntries
                .Where(v => v.UserId == userId && v.Meaning != null)
                .Select(v => new WordCard(v.TermKey, v.Term, v.Meaning!, v.PartOfSpeech, null, "Defterim", v.Example, v.ExampleTr))
                .ToListAsync();

            var lists = await _db.WordListItems
                .Select(w => new { w.Kind, w.Topic, w.TermKey, w.Term, w.Meaning, w.PartOfSpeech, w.Level, w.Example, w.ExampleTr })
                .ToListAsync();

            var cards = new List<WordCard>(notebook);
            foreach (var kind in new[] { WordListKind.Speaking, WordListKind.Ielts, WordListKind.Oxford })
                cards.AddRange(lists.Where(w => w.Kind == kind).Select(w => new WordCard(w.TermKey, w.Term, w.Meaning, w.PartOfSpeech,
                    w.Level, SourceName(w.Kind, w.Topic), w.Example, w.ExampleTr)));

            return cards.GroupBy(c => c.TermKey).Select(g => g.First()).ToList();
        }

        public static string SourceName(WordListKind kind, string? topic) => kind switch
        {
            WordListKind.Speaking => "Speaking · " + topic,
            WordListKind.Ielts => "IELTS kelimeleri",
            _ => "Oxford listesi"
        };

        public async Task<GameStats> StatsAsync(string userId)
        {
            var pool = await PoolAsync(userId);
            var keys = pool.Select(c => c.TermKey).ToHashSet();
            var progress = await _db.WordGameProgress.Where(p => p.UserId == userId).ToListAsync();
            var retired = progress.Count(p => p.RetiredAt != null && keys.Contains(p.TermKey));
            var started = progress.Count(p => p.RetiredAt == null && p.Correct > 0 && keys.Contains(p.TermKey));
            return new GameStats(keys.Count, retired, started);
        }

        public async Task<List<GameQuestion>> RoundAsync(string userId)
        {
            var pool = await PoolAsync(userId);
            var progress = await _db.WordGameProgress.Where(p => p.UserId == userId)
                .ToDictionaryAsync(p => p.TermKey);

            var open = pool.Where(c => !(progress.TryGetValue(c.TermKey, out var p) && p.RetiredAt != null)).ToList();
            if (open.Count == 0) return new();

            // Yarısına kadar: daha önce doğru bilinmiş ama henüz bitmemiş kelimeler (bitirmeye yaklaşsın), gerisi rastgele.
            // Son 10 dakikada sorulanlar mümkünse tekrar gelmesin.
            var recent = DateTime.UtcNow.AddMinutes(-10);
            bool Fresh(WordCard c) => !(progress.TryGetValue(c.TermKey, out var p) && p.LastAnsweredAt > recent);

            var started = open.Where(c => progress.TryGetValue(c.TermKey, out var p) && p.Correct > 0 && Fresh(c))
                .OrderBy(_ => Random.Shared.Next()).Take(QuestionsPerRound / 2).ToList();
            var picked = started.Concat(open.Where(c => Fresh(c) && !started.Contains(c)).OrderBy(_ => Random.Shared.Next()))
                .Take(QuestionsPerRound).ToList();
            if (picked.Count < QuestionsPerRound)
                picked.AddRange(open.Except(picked).OrderBy(_ => Random.Shared.Next()).Take(QuestionsPerRound - picked.Count));
            picked = picked.OrderBy(_ => Random.Shared.Next()).ToList();

            return picked.Select(c =>
            {
                var options = Distractors(c, pool).Append(c.Meaning).OrderBy(_ => Random.Shared.Next()).ToList();
                return new GameQuestion(c.TermKey, c.Term, c.PartOfSpeech, c.Level, c.Source, options, options.IndexOf(c.Meaning),
                    progress.TryGetValue(c.TermKey, out var p) ? p.Correct : 0, c.Example, c.ExampleTr);
            }).ToList();
        }

        // Anlamın parçaları: "azaltmak, düşürmek" -> {azaltmak, düşürmek}. İki anlam bir parçayı paylaşıyorsa
        // (eş anlamlı kelimeler) ikisi aynı soruda şık olmaz, yoksa iki doğru cevap olurdu.
        private static HashSet<string> Parts(string meaning) => meaning
            .Split(new[] { ',', ';', '/', '(' , ')' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToLowerInvariant()).Where(s => s.Length > 1).ToHashSet();

        private static string? PosKey(string? pos) => pos?.Trim().ToLowerInvariant().Split(' ', ',', '/').FirstOrDefault();

        private static List<string> Distractors(WordCard answer, List<WordCard> pool)
        {
            var taken = Parts(answer.Meaning);
            var chosen = new List<string>();

            bool Usable(WordCard c)
            {
                if (c.TermKey == answer.TermKey) return false;
                var parts = Parts(c.Meaning);
                return parts.Count > 0 && !parts.Overlaps(taken);
            }

            void Take(IEnumerable<WordCard> source)
            {
                foreach (var c in source.OrderBy(_ => Random.Shared.Next()))
                {
                    if (chosen.Count == 3) return;
                    if (!Usable(c)) continue;
                    chosen.Add(c.Meaning);
                    taken.UnionWith(Parts(c.Meaning));
                }
            }

            // Önce aynı türden (fiile fiil, sıfata sıfat) şıklar: tahminle bulmak zorlaşır
            var pos = PosKey(answer.PartOfSpeech);
            if (pos != null) Take(pool.Where(c => PosKey(c.PartOfSpeech) == pos));
            Take(pool);
            return chosen;
        }

        // Cevabı kaydeder. Dönen: (toplam doğru sayısı, kelime oyundan çıktı mı). Kelime havuzda yoksa null.
        public async Task<(int Correct, bool Retired)?> AnswerAsync(string userId, string termKey, bool correct)
        {
            termKey = VocabularyService.KeyOf(termKey);
            var known = await _db.WordListItems.AnyAsync(w => w.TermKey == termKey)
                || await _db.VocabularyEntries.AnyAsync(v => v.UserId == userId && v.TermKey == termKey && v.Meaning != null);
            if (!known) return null;

            var p = await _db.WordGameProgress.FirstOrDefaultAsync(x => x.UserId == userId && x.TermKey == termKey);
            if (p == null)
            {
                p = new WordGameProgress { UserId = userId, TermKey = termKey };
                _db.WordGameProgress.Add(p);
            }

            if (p.RetiredAt == null)
            {
                if (correct) p.Correct++;
                else p.Wrong++;
                if (p.Correct >= RetireAfter) p.RetiredAt = DateTime.UtcNow;
            }
            p.LastAnsweredAt = DateTime.UtcNow;

            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Aynı cevap iki kez gönderildi (benzersiz indeks): ilki sayıldı
            }
            return (p.Correct, p.RetiredAt != null);
        }

        // Liste sayfalarında her kelimenin oyundaki durumu
        public async Task<Dictionary<string, int>> CorrectCountsAsync(string userId) =>
            await _db.WordGameProgress.Where(p => p.UserId == userId)
                .ToDictionaryAsync(p => p.TermKey, p => p.Correct);
    }
}
