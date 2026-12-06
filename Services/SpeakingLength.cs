using IELTS_Project.ViewModels;

namespace IELTS_Project.Services
{
    // Cevapların ne kadar geliştirildiği: süre değil, cümle sayısı ve cümlelerin doluluğu.
    //
    // Hedef: Part 1 cevap başına 4–5 içerikli cümle, Part 3 ~6 içerikli cümle,
    // Part 2 kartın her maddesine 5–6 cümle. İçerikli cümle: sebep, örnek, ayrıntı, karşılaştırma ya da sonuç ekler.
    // Süre önemli değildir: 25 saniyede 5 içerikli cümle çok iyidir. Süre sınırı (35 / 45 sn) sadece üst sınırdır.
    //
    // Yapay zekâ her part için ortalama cevaba bakarak bir seviye verir ve her part için öğüt yazar (her zaman gösterilir):
    //   full / simple / overlong / thin  sadece uyarı, puan kesilmez
    //   very_thin  ortalama 1–2 cümle ya da boş cevaplar: o part için 1 puan
    // Tek bir sorudaki 1–2 cümlelik cevap, diğerleri gelişmişse sadece uyarıdır.
    // Toplam Akıcılık ve Tutarlılık bandından düşülür (en fazla 1,5); ilgili partın bandından da 1 düşülür.
    // Konuşma hızı ve duraksamalar modele kanıt olarak verilir; kullanıcıya sayı olarak gösterilmez.
    public static class SpeakingLength
    {
        public const double MaxPenalty = 1.5;

        public static readonly string[] Levels = { "full", "simple", "overlong", "thin", "very_thin" };

        public static double PartPenalty(string? development) => development switch
        {
            "very_thin" => 1.0,
            _ => 0
        };

        // Gelişim kesintisini Akıcılık bandına ve ilgili partın bandına uygula
        public static SpeakingFeedback Apply(SpeakingFeedback f)
        {
            var parts = f.Parts ?? new();
            var total = Math.Min(MaxPenalty, parts.Sum(p => PartPenalty(p.Development)));

            var adjusted = parts.Select(p =>
            {
                var cut = PartPenalty(p.Development);
                return cut > 0 ? p with { Band = Math.Max(0, BandScoring.RoundHalf(p.Band - cut)) } : p;
            }).ToList();

            if (total <= 0) return f with { Parts = adjusted };

            var before = f.Fluency.Band;
            return f with
            {
                Fluency = f.Fluency with { Band = Math.Max(0, before - total) },
                LengthPenalty = total,
                FluencyBeforePenalty = before,
                Parts = adjusted
            };
        }

        // Modele verilecek ölçümler: süre, konuşma hızı, uzun duraksamalar (kullanıcıya gösterilmez)
        public static string Describe(SpeakingTiming? t, List<TranscriptEntry> transcript)
        {
            if (t == null) return "MEASURED SPEAKING DATA: not available.";

            string Answers(int part) => string.Join(", ",
                t.Answers?.Where(a => a.Part == part).Select(a =>
                    $"{a.Seconds}s" + (a.Pauses > 0 ? $" ({a.Pauses} long pause{(a.Pauses > 1 ? "s" : "")})" : "") + (a.Cut ? " [reached the time limit]" : ""))
                ?? Enumerable.Empty<string>());

            string Wpm(int part, int seconds)
            {
                var w = transcript.Where(e => e.Role == "candidate" && e.Part == part)
                    .Sum(e => Controllers.WritingController.CountWords(e.Text));
                return seconds >= 10 && w > 0 ? $"{Math.Round(w * 60.0 / seconds)} words per minute" : "speech rate unknown";
            }

            var lines = new List<string> { "MEASURED SPEAKING DATA (measured from the audio, may be slightly affected by background noise):" };

            var p1 = t.Answers?.Where(a => a.Part == 1).ToList() ?? new();
            lines.Add(p1.Count == 0 ? "Part 1: no answers measured" :
                $"Part 1 (time limit {SpeakingSessionBuilder.Part1AnswerCap} s per answer): {Answers(1)}; overall {Wpm(1, p1.Sum(a => a.Seconds))}; {p1.Sum(a => a.Pauses)} long pauses in total");

            if (t.Part2TalkSeconds is int talk)
            {
                var spoken = talk + (t.Part2FollowUpSeconds ?? 0);
                lines.Add($"Part 2 long turn (up to 2 min): {talk} s, {t.Part2Pauses} long pauses; {Wpm(2, spoken)}" +
                          (t.Part2FollowUp ? $"; a rounding-off question was asked because the long turn ended early (answered for {t.Part2FollowUpSeconds ?? 0} s)" : ""));
            }
            else lines.Add("Part 2: not reached");

            var p3 = t.Answers?.Where(a => a.Part == 3).ToList() ?? new();
            lines.Add(p3.Count == 0 ? "Part 3: no answers measured" :
                $"Part 3 (time limit {SpeakingSessionBuilder.Part3AnswerCap} s per answer): {Answers(3)}; overall {Wpm(3, p3.Sum(a => a.Seconds))}; {p3.Sum(a => a.Pauses)} long pauses in total");

            lines.Add("A long pause is a silence of 2 seconds or more in the middle of an answer (silence after the candidate finished is not counted).");
            return string.Join("\n", lines);
        }
    }
}
