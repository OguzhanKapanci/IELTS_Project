using System.Text.Json;
using IELTS_Project.ViewModels;

namespace IELTS_Project.Services
{
    // Speaking değerlendiricisini, seviyesi bilinen örnek sınavlarla karşılaştırır (geliştirme aracı).
    //
    // Çalıştırma (proje klasöründe):
    //   dotnet run -- --calibrate-speaking <klasör> [dosya adı parçası: yalnızca o örnek, yorumlarıyla]
    //
    // Klasördeki her .json dosyası bir örnek:
    //   { "name": "...", "expected": 6.0, "durationSeconds": 780,
    //     "timing": { ...sınav sayfasının gönderdiği süre verisi... },
    //     "transcript": [ { "role": "examiner"|"candidate", "part": 1, "text": "..." }, ... ] }
    public static class SpeakingCalibration
    {
        private record Sample(string Name, double Expected, int DurationSeconds, SpeakingTiming? Timing, List<TranscriptEntry> Transcript);

        private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

        public static async Task RunAsync(IServiceProvider services, string folder, string? only = null)
        {
            var files = Directory.GetFiles(folder, "*.json").OrderBy(f => f)
                .Where(f => only == null || Path.GetFileName(f).Contains(only)).ToList();
            Console.WriteLine($"{files.Count} örnek bulundu: {folder}\n");

            foreach (var file in files)
            {
                var s = JsonSerializer.Deserialize<Sample>(await File.ReadAllTextAsync(file), ReadOptions)!;
                using var scope = services.CreateScope();
                var grader = scope.ServiceProvider.GetRequiredService<SpeakingGrader>();

                try
                {
                    var raw = await grader.GradeAsync(s.Transcript, s.DurationSeconds, s.Timing, CancellationToken.None);
                    var f = SpeakingLength.Apply(raw);
                    var rawBand = BandScoring.SpeakingOverall(raw.Fluency.Band, raw.Lexical.Band, raw.Grammar.Band, raw.Pronunciation.Band);
                    var band = BandScoring.SpeakingOverall(f.Fluency.Band, f.Lexical.Band, f.Grammar.Band, f.Pronunciation.Band);

                    Console.WriteLine($"== {s.Name}: beklenen {s.Expected:0.0} · verilen {band:0.0} (gelişim kesintisi olmadan {rawBand:0.0})");
                    Console.WriteLine($"   FC {raw.Fluency.Band:0.0}{(f.LengthPenalty > 0 ? $" -> {f.Fluency.Band:0.0} (kesinti {f.LengthPenalty:0.0})" : "")}" +
                                      $"  LR {f.Lexical.Band:0.0}  GRA {f.Grammar.Band:0.0}  P {f.Pronunciation.Band:0.0}");
                    foreach (var p in f.Parts ?? new())
                    {
                        var before = raw.Parts?.FirstOrDefault(x => x.Part == p.Part)?.Band;
                        Console.WriteLine($"   Part {p.Part}: {p.Band:0.0}{(before != null && before != p.Band ? $" (kesintiden önce {before:0.0})" : "")}  [{p.Development}] {p.DevelopmentNote}");
                        if (only != null)
                        {
                            foreach (var g in p.Good) Console.WriteLine($"      + {g}");
                            foreach (var b in p.Bad) Console.WriteLine($"      - {b}");
                        }
                    }
                    if (only != null)
                    {
                        foreach (var (name, c) in new[] { ("FC", f.Fluency), ("LR", f.Lexical), ("GRA", f.Grammar), ("P", f.Pronunciation) })
                            Console.WriteLine($"   {name}: {c.Comment}");
                        Console.WriteLine($"   Özet: {f.Summary}");
                        Console.WriteLine($"   Sonuç: {f.Conclusion}");
                        foreach (var i in f.Improvements) Console.WriteLine($"   > {i}");
                        foreach (var m in f.ModelAnswers ?? new())
                        {
                            Console.WriteLine($"   ÖRNEK P{m.Part} [{m.Question}]");
                            Console.WriteLine($"      önce: {m.Original}");
                            Console.WriteLine($"      sonra: {m.Improved}");
                            Console.WriteLine($"      not: {m.Note}");
                        }
                        foreach (var g in f.GoodPhrases ?? new()) Console.WriteLine($"   İYİ: {g.Phrase} - {g.Note}");
                        foreach (var u in f.Upgrades ?? new()) Console.WriteLine($"   YÜKSELT: {u.Used} -> {u.Better} - {u.Note}");
                        foreach (var r in f.RepeatedPhrases ?? new()) Console.WriteLine($"   TEKRAR: {r.Phrase} - {r.Advice}");
                    }
                    Console.WriteLine();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"{s.Name} HATA: {ex.Message}\n");
                }
            }
        }
    }
}
