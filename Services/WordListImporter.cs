using IELTS_Project.Data;
using IELTS_Project.Models;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // Hazır kelime listelerini SeedData/WordLists içindeki .txt dosyalarından yükler (sütunlar | ile ayrılır).
    // Dosya her açılışta veritabanıyla eşitlenir: yeni kelime eklenir, değişen güncellenir, dosyadan silinen silinir.
    //
    // Dosya biçimi: ilk satır başlık, sonra her satırda bir kelime. Sütunlar başlıktaki adlarıyla bulunur:
    //   topic (sadece speaking.txt) | term | pos | level | meaning | synonyms | example | example_tr
    // Boş satırlar ve # ile başlayan satırlar atlanır.
    public class WordListImporter
    {
        private static readonly (WordListKind Kind, string File)[] Files =
        {
            (WordListKind.Ielts, "ielts.txt"),
            (WordListKind.Oxford, "oxford.txt"),
            (WordListKind.Speaking, "speaking.txt")
        };

        private readonly AppDbContext _db;
        private readonly ILogger<WordListImporter> _logger;

        public WordListImporter(AppDbContext db, ILogger<WordListImporter> logger)
        {
            _db = db;
            _logger = logger;
        }

        public async Task ImportFolderAsync(string folder)
        {
            foreach (var (kind, file) in Files)
            {
                var path = Path.Combine(folder, file);
                if (!File.Exists(path)) continue;
                try
                {
                    await SyncAsync(kind, Parse(kind, await File.ReadAllLinesAsync(path)));
                }
                catch (Exception ex)
                {
                    // Bozuk bir liste dosyası uygulamanın açılmasını engellemesin
                    _logger.LogError(ex, "Kelime listesi yüklenemedi: {File}", file);
                }
            }
        }

        private List<WordListItem> Parse(WordListKind kind, string[] lines)
        {
            var items = new List<WordListItem>();
            var seen = new HashSet<string>();
            Dictionary<string, int>? cols = null;

            for (var n = 0; n < lines.Length; n++)
            {
                var line = lines[n];
                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
                var cells = line.Split('|');

                if (cols == null)
                {
                    cols = cells.Select((c, i) => (c.Trim().ToLowerInvariant(), i))
                        .ToDictionary(x => x.Item1, x => x.i);
                    continue;
                }

                string? Get(string name, int max)
                {
                    if (!cols.TryGetValue(name, out var i) || i >= cells.Length) return null;
                    var v = cells[i].Trim();
                    return v.Length == 0 ? null : v.Length > max ? v[..max] : v;
                }

                var term = Get("term", 80);
                var meaning = Get("meaning", 200);
                var topic = kind == WordListKind.Speaking ? Get("topic", 60) : null;
                if (term == null || meaning == null || (kind == WordListKind.Speaking && topic == null))
                {
                    _logger.LogWarning("Kelime listesi {Kind}, satır {Line}: kelime, anlam ya da konu eksik", kind, n + 1);
                    continue;
                }

                var key = VocabularyService.KeyOf(term);
                if (!seen.Add($"{topic}|{key}")) continue;   // aynı kelime iki kez yazılmışsa ilki geçerli

                items.Add(new WordListItem
                {
                    Kind = kind,
                    Topic = topic,
                    Term = term,
                    TermKey = key,
                    Meaning = meaning,
                    PartOfSpeech = Get("pos", 40),
                    Level = Get("level", 4)?.ToUpperInvariant(),
                    Synonyms = Get("synonyms", 200),
                    Example = Get("example", 300),
                    ExampleTr = Get("example_tr", 300),
                    Order = items.Count
                });
            }
            return items;
        }

        private async Task SyncAsync(WordListKind kind, List<WordListItem> items)
        {
            var existing = await _db.WordListItems.Where(w => w.Kind == kind).ToListAsync();
            var byKey = existing.ToDictionary(w => $"{w.Topic}|{w.TermKey}");
            var keep = new HashSet<string>();

            foreach (var it in items)
            {
                var k = $"{it.Topic}|{it.TermKey}";
                keep.Add(k);
                if (byKey.TryGetValue(k, out var w))
                {
                    w.Term = it.Term;
                    w.Meaning = it.Meaning;
                    w.PartOfSpeech = it.PartOfSpeech;
                    w.Level = it.Level;
                    w.Synonyms = it.Synonyms;
                    w.Example = it.Example;
                    w.ExampleTr = it.ExampleTr;
                    w.Order = it.Order;
                }
                else
                {
                    _db.WordListItems.Add(it);
                }
            }

            _db.WordListItems.RemoveRange(existing.Where(w => !keep.Contains($"{w.Topic}|{w.TermKey}")));
            await _db.SaveChangesAsync();
        }
    }
}
