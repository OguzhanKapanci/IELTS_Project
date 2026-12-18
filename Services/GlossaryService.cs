using System.Text.RegularExpressions;

namespace IELTS_Project.Services
{
    // Kelime defterinin sözlüğü (SeedData/Glossary). Yapay zekâ kullanılmaz: öğrencinin seçtiği kelimenin
    // ya da öbeğin anlamı bu dosyalardan gelir. Dosyalar küçük olduğu için açılışta belleğe bir kez okunur.
    //   words.txt             : metindeki biçim | sözlük hali | anlam
    //   phrases.txt           : öbeğin sözlük hali | anlam (carry out -> carried out da eşleşir)
    //   reading_overrides.txt : metin | kelime | o metindeki anlam
    public class GlossaryService
    {
        public record Option(string Term, string Meaning, bool IsPhrase);

        private readonly Dictionary<string, (string Lemma, string Meaning)> _words = new();
        private readonly List<(string[] Tokens, string Base, string Meaning)> _phrases = new();
        private readonly Dictionary<(string Passage, string Form), string> _overrides = new();

        private static readonly Regex TokenRe = new(@"[A-Za-z]+(?:['\-][A-Za-z]+)*", RegexOptions.Compiled);
        private static readonly Dictionary<string, string> BeForms = new()
        {
            ["is"] = "be", ["are"] = "be", ["was"] = "be", ["were"] = "be", ["been"] = "be", ["being"] = "be", ["am"] = "be"
        };

        public GlossaryService(IWebHostEnvironment env)
        {
            var dir = Path.Combine(env.ContentRootPath, "SeedData", "Glossary");
            foreach (var cols in Rows(Path.Combine(dir, "words.txt"), 3))
                _words[cols[0]] = (cols[1].Length > 0 ? cols[1] : cols[0], cols[2]);
            foreach (var cols in Rows(Path.Combine(dir, "phrases.txt"), 2))
                _phrases.Add((cols[0].Split(' '), cols[0], cols[1]));
            foreach (var cols in Rows(Path.Combine(dir, "reading_overrides.txt"), 3))
                _overrides[(cols[0], cols[1])] = cols[2];
        }

        private static IEnumerable<string[]> Rows(string path, int count)
        {
            if (!File.Exists(path)) yield break;
            foreach (var line in File.ReadLines(path))
            {
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var cols = line.Split('|');
                if (cols.Length == count) yield return cols.Select(c => c.Trim()).ToArray();
            }
        }

        // "Academic Reading Test 7" + 2. bölüm -> "test07_passage2" (SeedData/Reading dosya adı)
        public static string? PassageKey(string testTitle, int passageOrder)
        {
            var m = Regex.Match(testTitle, @"(\d+)\s*$");
            return m.Success && passageOrder > 0 ? $"test{int.Parse(m.Groups[1].Value):00}_passage{passageOrder}" : null;
        }

        private static List<string> Tokens(string text) =>
            TokenRe.Matches(text.Replace('’', '\'')).Select(m => m.Value.ToLowerInvariant()).ToList();

        private string Lemma(string form) =>
            BeForms.TryGetValue(form, out var be) ? be : _words.TryGetValue(form, out var w) ? w.Lemma : form;

        private string? WordMeaning(string form, string? passage)
        {
            if (passage != null && _overrides.TryGetValue((passage, form), out var o)) return o;
            return _words.TryGetValue(form, out var w) && w.Meaning.Length > 0 ? w.Meaning : null;
        }

        // Seçilen metin için seçenekler. context: seçimin geçtiği cümle (öbekler yalnızca orada aranır).
        //  - Tek kelime: kelimenin kendisi + o cümlede bu kelimeyi içeren öbekler (wordOnly ise sadece kelime)
        //  - Birden çok kelime: o cümlede geçen ve seçimle aynı olan bir öbek (sözlük hali de kabul edilir); yoksa boş
        public List<Option> Lookup(string selected, string? context, string? passage, bool wordOnly = false)
        {
            var sel = Tokens(selected);
            var options = new List<Option>();
            if (sel.Count == 0) return options;

            var ctx = Tokens(context ?? "");
            var ctxLemmas = ctx.Select(Lemma).ToList();
            var selLemmas = sel.Select(Lemma).ToList();

            // Bağlam cümlesinde geçen öbekler: (metindeki hali, sözlük hali, anlam, kapsadığı sözcük indeksleri)
            var found = new List<(string Text, string Base, string Meaning, int Start, int Length)>();
            foreach (var (tokens, @base, meaning) in _phrases)
                for (var i = 0; i + tokens.Length <= ctx.Count; i++)
                    if (Enumerable.Range(0, tokens.Length).All(k => ctxLemmas[i + k] == tokens[k] || ctx[i + k] == tokens[k]))
                        found.Add((string.Join(' ', ctx.Skip(i).Take(tokens.Length)), @base, meaning, i, tokens.Length));
            // Daha uzun bir öbeğin içinde kalan kısa öbekler gösterilmez (as well -> as well as)
            found = found.Where(f => !found.Any(o => o.Length > f.Length && o.Start <= f.Start && f.Start + f.Length <= o.Start + o.Length)).ToList();

            if (sel.Count == 1)
            {
                var meaning = WordMeaning(sel[0], passage);
                if (meaning != null) options.Add(new Option(sel[0], meaning, false));
                if (!wordOnly)
                    foreach (var f in found.Where(f => ctx.Skip(f.Start).Take(f.Length).Contains(sel[0])))
                        if (!options.Any(o => o.Term == f.Base)) options.Add(new Option(f.Base, f.Meaning, true));
                return options;
            }

            foreach (var f in found)
            {
                var text = ctx.Skip(f.Start).Take(f.Length).ToList();
                if (text.SequenceEqual(sel) || f.Base.Split(' ').SequenceEqual(selLemmas) || f.Base.Split(' ').SequenceEqual(sel))
                    return new List<Option> { new(f.Base, f.Meaning, true) };
            }
            return options;
        }

        // Metin bilgisi olmadan genel anlam (eski kayıtları doldurmak için): kelime ya da öbeğin sözlük hali
        public string? GeneralMeaning(string term)
        {
            var t = Tokens(term);
            if (t.Count == 1) return WordMeaning(t[0], null);
            var key = string.Join(' ', t.Select(Lemma));
            return _phrases.FirstOrDefault(p => p.Base == key || p.Base == string.Join(' ', t)).Meaning;
        }
    }
}
