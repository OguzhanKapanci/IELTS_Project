using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IELTS_Project.Models;

namespace IELTS_Project.Services
{
    // Bir sınav dosyasında panelden değiştirilebilen tek bir yer
    public sealed record ContentField(string Path, Func<JsonNode?> Get, Action<JsonNode?> Set, string? Context = null)
    {
        public string Text => Get()?.GetValue<string>() ?? "";
    }

    // Cevap anahtarı tek parça düzeltilir: cevap değişirken eski yazımlar listede unutulmasın
    public sealed record AnswerKey(string Answer, List<string>? Accepted);

    // Yönetim panelindeki düzeltmeleri SeedData dosyasının içeriğine uygular.
    // Değiştirilebilen yerler ve adları (ContentFix.Path):
    //   title · p{i} paragraf · s{i} Listening konuşma satırı · t.… Writing/Speaking metni
    //   g{sıra}.instructions · g{sıra}.box.{harf} · g{sıra}.layout.… · g{sıra}.key (Choose TWO: doğru harfler)
    //   q{no}.text · q{no}.opt.{harf} · q{no}.key (cevap ve kabul edilen yazımlar)
    public static class ContentPatcher
    {
        public static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        // Düzeltmeleri uygular, uygulanamayanları (dosya sonradan değişmiş) döner.
        // Yeni değer dosyaya zaten işlendiyse yapılacak bir şey yoktur; uygulanmış sayılır.
        public static List<ContentFix> Apply(JsonNode root, IEnumerable<ContentFix> fixes)
        {
            var fields = Fields(root);
            var stale = new List<ContentFix>();
            var todo = new List<(ContentField Field, JsonNode? Value)>();

            // Önce hepsi değişmemiş dosyayla karşılaştırılır, sonra uygulanır
            foreach (var fix in fixes)
            {
                if (!fields.TryGetValue(fix.Path, out var field) || !SameContext(fix.Context, field.Context))
                {
                    stale.Add(fix);
                    continue;
                }
                var current = field.Get();
                var fresh = JsonNode.Parse(fix.NewJson);
                if (JsonNode.DeepEquals(current, fresh)) continue;
                if (JsonNode.DeepEquals(current, JsonNode.Parse(fix.OldJson))) todo.Add((field, fresh));
                else stale.Add(fix);
            }
            foreach (var (field, value) in todo) field.Set(value);
            return stale;
        }

        public static Dictionary<string, ContentField> Fields(JsonNode root)
        {
            var fields = new Dictionary<string, ContentField>();

            void Add(string path, JsonObject owner, string name)
            {
                if (owner[name] is JsonValue v && v.GetValueKind() == JsonValueKind.String)
                    fields[path] = new(path, () => owner[name], value => owner[name] = value?.DeepClone());
            }

            var passage = root["passage"]!.AsObject();
            Add("title", passage, "title");

            if (passage["paragraphs"] is JsonArray paragraphs)
                for (var i = 0; i < paragraphs.Count; i++)
                {
                    var p = paragraphs[i]!.AsObject();
                    fields[$"p{i}"] = new($"p{i}", () => p["text"], value => SetParagraph(p, value!.GetValue<string>()));
                }

            if (root["script"] is JsonArray script)
                for (var i = 0; i < script.Count; i++)
                    if (script[i] is JsonObject line && line["s"] != null) Add($"s{i}", line, "text");

            if (root["task"] is JsonObject task) AddStrings(fields, "t", task);

            foreach (var node in root["questionGroups"] as JsonArray ?? new())
            {
                var g = node!.AsObject();
                var gp = "g" + g["order"]!.GetValue<int>();
                var questions = g["questions"]!.AsArray().Select(q => q!.AsObject()).ToList();
                Add(gp + ".instructions", g, "instructions");
                foreach (var o in g["optionList"] as JsonArray ?? new())
                    Add($"{gp}.box.{o!["key"]!.GetValue<string>()}", o.AsObject(), "text");
                if (g["layout"] is JsonObject layout) AddStrings(fields, gp + ".layout", layout);

                var several = IsChooseMultiple(g);
                foreach (var q in questions)
                {
                    var qp = "q" + q["number"]!.GetValue<int>();
                    Add(qp + ".text", q, "text");
                    foreach (var o in q["options"] as JsonArray ?? new())
                        Add($"{qp}.opt.{o!["key"]!.GetValue<string>()}", o.AsObject(), "text");
                    if (!several) fields[qp + ".key"] = new(qp + ".key", () => GetKey(q), value => SetKey(q, value), ContextOf(q));
                }
                if (several)
                    fields[gp + ".key"] = new(gp + ".key",
                        () => new JsonArray(questions.Select(q => (JsonNode?)q["answer"]!.GetValue<string>()).ToArray()),
                        value =>
                        {
                            var letters = value!.AsArray();
                            for (var i = 0; i < questions.Count; i++) questions[i]["answer"] = letters[i]!.GetValue<string>();
                        },
                        ContextOf(questions[0]) + " " + string.Join(" ", (g["optionList"] as JsonArray ?? new()).Select(o => o!["text"])));
            }
            return fields;
        }

        public static bool IsChooseMultiple(JsonObject group) =>
            string.Equals(group["type"]!.GetValue<string>().Replace("_", ""), nameof(QuestionType.ChooseMultiple), StringComparison.OrdinalIgnoreCase);

        public static AnswerKey KeyOf(JsonNode? value) => value.Deserialize<AnswerKey>(Json)!;

        private static JsonNode GetKey(JsonObject q) => JsonSerializer.SerializeToNode(
            new AnswerKey(q["answer"]!.GetValue<string>(), q["acceptedAnswers"].Deserialize<List<string>>(Json)), Json)!;

        private static void SetKey(JsonObject q, JsonNode? value)
        {
            var key = KeyOf(value);
            q["answer"] = key.Answer;
            q["acceptedAnswers"] = JsonSerializer.SerializeToNode(key.Accepted, Json);
        }

        private static string ContextOf(JsonObject q) =>
            string.Join(" ", (q["options"] as JsonArray ?? new()).Select(o => o!["text"]!.GetValue<string>()).Prepend(q["text"]!.GetValue<string>()));

        // Aynı soru mu: kelimelerinin en az yarısı ortak (yazım düzeltmesi soruyu değiştirmez, yeniden yazma değiştirir)
        private static bool SameContext(string? saved, string? current)
        {
            if (saved == null || current == null || saved == current) return true;
            var a = Words(saved);
            var b = Words(current);
            return a.Intersect(b).Count() * 2 >= a.Union(b).Count();
        }

        private static HashSet<string> Words(string s) =>
            Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{Nd}]+").Select(m => m.Value).ToHashSet();

        // Görünen metin olmayan alanlar: grafik türü, görsel adresi, görevlinin adı (sesi ona bağlı)
        private static readonly HashSet<string> NotText = new() { "type", "src", "image", "examinerName" };

        // Bir düzen ya da görev nesnesinin içindeki bütün metinler; adı, JSON'daki yeridir ("t.part1.topics.0.intro")
        private static void AddStrings(Dictionary<string, ContentField> fields, string path, JsonNode owner)
        {
            void Visit(string name, JsonNode? child, Action<JsonNode?> set, Func<JsonNode?> get)
            {
                if (child is JsonObject or JsonArray) AddStrings(fields, $"{path}.{name}", child);
                else if (child is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.GetValue<string>().Length > 0)
                    fields[$"{path}.{name}"] = new($"{path}.{name}", get, value => set(value?.DeepClone()));
            }

            if (owner is JsonObject obj)
            {
                foreach (var (name, child) in obj.ToList())
                    if (!NotText.Contains(name)) Visit(name, child, v => obj[name] = v, () => obj[name]);
            }
            else if (owner is JsonArray array)
            {
                for (var i = 0; i < array.Count; i++)
                {
                    var index = i;
                    Visit(i.ToString(), array[i], v => array[index] = v, () => array[index]);
                }
            }
        }

        // ---- Paragraf düzeltilince "Metindeki cevaplar" işaretleri ----
        // İşaretler cümleyi olduğu gibi tutar ("s"); paragraf değişince cümlenin yeni hali bulunup yazılır, yoksa vurgu kaybolur.
        private static void SetParagraph(JsonObject paragraph, string text)
        {
            var old = paragraph["text"]!.GetValue<string>();
            paragraph["text"] = text;
            foreach (var mark in paragraph["answers"] as JsonArray ?? new())
            {
                if (mark?["s"]?.GetValue<string>() is not string s || text.Contains(s, StringComparison.Ordinal)) continue;
                var start = old.IndexOf(s, StringComparison.Ordinal);
                if (start >= 0 && MovedPart(old, text, start, start + s.Length) is string moved) mark["s"] = moved;
            }
        }

        // old[start..end] parçasının yeni metindeki karşılığı (kelime kelime hizalayarak)
        public static string? MovedPart(string old, string text, int start, int end)
        {
            var a = Regex.Matches(old, @"\S+");
            var b = Regex.Matches(text, @"\S+");
            if (a.Count == 0 || b.Count == 0) return null;

            // En uzun ortak kelime dizisi
            var lcs = new int[a.Count + 1, b.Count + 1];
            for (var i = a.Count - 1; i >= 0; i--)
                for (var j = b.Count - 1; j >= 0; j--)
                    lcs[i, j] = a[i].Value == b[j].Value ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            var match = Enumerable.Repeat(-1, a.Count).ToArray();
            for (int i = 0, j = 0; i < a.Count && j < b.Count;)
            {
                if (a[i].Value == b[j].Value) match[i++] = j++;
                else if (lcs[i + 1, j] >= lcs[i, j + 1]) i++;
                else j++;
            }

            var first = Enumerable.Range(0, a.Count).First(i => a[i].Index + a[i].Length > start);
            var last = Enumerable.Range(0, a.Count).Last(i => a[i].Index < end);

            // Değişen kelime: önündeki ve arkasındaki değişmemiş kelimelerin arasında kalan yere denk gelir
            int Previous(int i) { while (--i >= 0) if (match[i] >= 0) return match[i]; return -1; }
            int Next(int i) { while (++i < a.Count) if (match[i] >= 0) return match[i]; return b.Count; }
            int PreviousIndex(int i) { while (--i >= 0) if (match[i] >= 0) return i; return -1; }
            int NextIndex(int i) { while (++i < a.Count) if (match[i] >= 0) return i; return a.Count; }

            var from = match[first] >= 0 ? match[first]
                : Math.Min(Previous(first) + (first - PreviousIndex(first)), Next(first));
            var to = match[last] >= 0 ? match[last]
                : Math.Max(Next(last) - (NextIndex(last) - last), Previous(last));
            if (from < 0 || to < from || to >= b.Count) return null;

            var newStart = b[from].Index + Math.Min(Math.Max(0, start - a[first].Index), b[from].Length - 1);
            var newEnd = b[to].Index + b[to].Length - Math.Min(Math.Max(0, a[last].Index + a[last].Length - end), b[to].Length - 1);
            return newEnd > newStart ? text[newStart..newEnd] : null;
        }
    }
}
