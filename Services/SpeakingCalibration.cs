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
                    // Sitedeki hesabın aynısı: gelişim kesintisi, bölüm bölüm dört kriter, cevapsız soru 0, bölümlerin ortalaması
                    var (band, f) = SpeakingLength.Overall(SpeakingLength.Apply(raw), s.Transcript);

                    Console.WriteLine($"== {s.Name}: beklenen {s.Expected:0.0} · verilen {band:0.0}");
                    Console.WriteLine($"   FC {f.Fluency.Band:0.0}  LR {f.Lexical.Band:0.0}  GRA {f.Grammar.Band:0.0}  P {f.Pronunciation.Band:0.0}");
                    foreach (var p in f.Parts ?? new())
                    {
                        Console.WriteLine($"   Part {p.Part}: {p.Band:0.0} (FC {p.Fluency:0.0} LR {p.Lexical:0.0} GRA {p.Grammar:0.0} P {p.Pronunciation:0.0}; " +
                                          $"{p.Answered}/{p.Asked} soru)  [{p.Development}] {p.DevelopmentNote}");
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
