using System.Text.Json;
using IELTS_Project.ViewModels;

namespace IELTS_Project.Services
{
    // Writing değerlendiricisini, puanı bilinen örnek yazılarla karşılaştırır (geliştirme aracı).
    //
    // Çalıştırma (proje klasöründe):
    //   dotnet run -- --calibrate-writing <klasör> [dosya adı parçası: yalnızca o örnek, yorumlarıyla]
    //
    // Klasördeki her .json dosyası bir örnek:
    //   { "name": "...", "task": 1, "expected": 6.0,
    //     "minWords": 150, "prompt": ["..."], "chart": { ...SeedData/Writing ile aynı... } | null,
    //     "text": "öğrencinin yazısı" }
    public static class WritingCalibration
    {
        private record Sample(string Name, int Task, double Expected, int MinWords, List<string> Prompt, ChartDef? Chart, string Text);

        private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

        public static async Task RunAsync(IServiceProvider services, string folder, string? only = null)
        {
            var files = Directory.GetFiles(folder, "*.json").OrderBy(f => f)
                .Where(f => only == null || Path.GetFileName(f).Contains(only)).ToList();
            Console.WriteLine($"{files.Count} örnek bulundu: {folder}\n");

            var diffs = new List<double>();
            foreach (var file in files)
            {
                var s = JsonSerializer.Deserialize<Sample>(await File.ReadAllTextAsync(file), ReadOptions)!;
                using var scope = services.CreateScope();
                var grader = scope.ServiceProvider.GetRequiredService<WritingGrader>();

                var def = new WritingTaskDef(s.MinWords, s.Task == 1 ? 20 : 40, s.Prompt, s.Chart);
                var words = Controllers.WritingController.CountWords(s.Text);

                try
                {
                    var f = await grader.GradeAsync(s.Task, def, s.Text, words, CancellationToken.None);
                    var band = BandScoring.WritingTaskBand(f.Task.Band, f.Coherence.Band, f.Lexical.Band, f.Grammar.Band, f.LengthPenalty);
                    diffs.Add(band - s.Expected);
                    Console.WriteLine($"{s.Name,-28} beklenen {s.Expected,4:0.0}  verilen {band,4:0.0}  (fark {band - s.Expected,4:+0.0;-0.0;0.0})" +
                                      $"   TA/TR {f.Task.Band}  CC {f.Coherence.Band}  LR {f.Lexical.Band}  GRA {f.Grammar.Band}  · {words} kelime");
                    if (only != null)
                        foreach (var (name, c) in new[] { ("TA/TR", f.Task), ("CC", f.Coherence), ("LR", f.Lexical), ("GRA", f.Grammar) })
                            Console.WriteLine($"   {name} {c.Band}: {c.Comment}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"{s.Name,-28} HATA: {ex.Message}");
                }
            }

            if (diffs.Count > 0)
                Console.WriteLine($"\nOrtalama mutlak fark: {diffs.Average(Math.Abs):0.00} band · ortalama sapma: {diffs.Average():+0.00;-0.00;0.00}");
        }
    }
}
