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
    // O bölümün Akıcılık ve Tutarlılık bandından 1 düşülür (eski kayıtlarda: genel Akıcılık'tan en fazla 1,5 ve bölüm bandından 1).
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

            // Yeni biçim: kesinti sadece o bölümün Akıcılık bandından düşülür; genel kriterler bölümlerden hesaplanır
            if (parts.Any(p => p.Fluency != null))
                return f with
                {
                    Parts = parts.Select(p => PartPenalty(p.Development) is var cut && cut > 0 && p.Fluency is double fl
                        ? p with { Fluency = Math.Max(0, fl - cut) } : p).ToList()
                };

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

        // Puanlama (kullanıcının kararı, 2026-12-09):
        //   Her bölüm (Part 1, 2, 3) dört kritere göre ayrı puanlanır (model, sadece o bölümde verilen cevaplara bakar).
        //   Bölümün kalite bandı = dört kriterden (telaffuz yarım ağırlıkla) hesaplanan band.
        //   Cevaplanmayan her soru 0'dır: bölüm bandı = kalite bandı × cevaplanan / sorulan.
        //     Cevapsız soru: aday hiç konuşmadı (15 sn sonra geçildi), sadece Türkçe konuştu
        //     ya da dört kez tekrar istedi ve görevli "Let's move on" dedi.
        //     Part 2: konu kartı konuşması tek soru sayılır (kapanış sorusu sayılmaz). Ulaşılmayan bölüm 0'dır.
        //   Genel band = üç bölüm bandının ortalaması.
        //   Sayfadaki dört genel kriter = her kriterin üç bölümdeki (cevapsız sorular 0 sayılarak) ortalaması.
        public record PartCount(int Asked, int Answered);

        public static Dictionary<int, PartCount> CountAnswers(List<TranscriptEntry> transcript)
        {
            var result = new Dictionary<int, PartCount>();
            foreach (var n in new[] { 1, 3 })
            {
                int asked = 0, answered = 0;
                var open = false;          // son sorulan soru henüz cevaplanmadı mı
                var counted = false;       // son soru bir söz yüzünden cevaplandı sayıldı mı
                foreach (var e in transcript.Where(e => e.Part == n))
                {
                    if (e.Role == "examiner")
                    {
                        var t = e.Text.Trim();
                        // Tekrar ya da "geçelim": ondan önceki söz cevap değil, tekrar isteğiydi
                        if (IsRepeat(t) || t.StartsWith(SpeakingSessionBuilder.Phrases.MoveOn, StringComparison.OrdinalIgnoreCase))
                        {
                            if (counted) answered--;
                            counted = false;
                            open = IsRepeat(t);
                            if (!t.StartsWith(SpeakingSessionBuilder.Phrases.MoveOn, StringComparison.OrdinalIgnoreCase)) continue;
                            // "geçelim" cümlesinin arkasından sıradaki soru gelebilir: aşağıda soru olarak sayılır
                        }
                        if (!t.Contains('?')) continue;                                    // kapanış vb.
                        counted = false;
                        if (n == 1 && t.Contains("full name", StringComparison.OrdinalIgnoreCase)) { open = false; continue; }
                        asked++;
                        open = true;
                    }
                    else if (open && IsAnswer(e.Text) && !IsRepeatRequest(e.Text))
                    {
                        answered++;
                        open = false;
                        counted = true;
                    }
                }
                result[n] = new PartCount(asked, answered);
            }

            // Part 2: "Can you start speaking now" cümlesinden sonra, sıradaki görevli cümlesine kadar İngilizce konuşma var mı
            var p2 = transcript.Where(e => e.Part == 2).ToList();
            var start = p2.FindIndex(e => e.Role == "examiner" && e.Text.Contains("start speaking", StringComparison.OrdinalIgnoreCase));
            // Bu cümle yoksa (dışarıdan gelen döküm): Part 2'de İngilizce konuşma varsa konuşma yapılmış sayılır
            // Konu kartı konuşması sayılması için en az 3 gerçek kelime ("Hello." konuşma değildir)
            var talk = start >= 0
                ? p2.Skip(start + 1).TakeWhile(e => e.Role != "examiner")
                : p2.Where(e => e.Role == "candidate");
            var talked = talk.Sum(e => ContentWords(e.Text)) >= 3;
            result[2] = new PartCount(1, talked ? 1 : 0);
            return result;
        }

        // Bölüm bandlarını ve genel bandı hesapla
        public static (double Band, SpeakingFeedback Feedback) Overall(SpeakingFeedback f, List<TranscriptEntry> transcript)
        {
            var criteria = BandScoring.SpeakingOverall(f.Fluency.Band, f.Lexical.Band, f.Grammar.Band, f.Pronunciation.Band);
            if (f.Parts == null || f.Parts.Count == 0) return (criteria, f);   // eski biçim ya da hiç konuşmamış aday

            var counts = CountAnswers(transcript);
            var perPart = f.Parts.Any(p => p.Fluency != null);   // yeni biçim: her bölümün dört kriteri var
            var parts = new List<PartFeedback>();
            double fl = 0, lx = 0, gr = 0, pr = 0;
            for (var n = 1; n <= 3; n++)
            {
                var c = counts[n];
                var ratio = c.Asked == 0 ? 0 : (double)c.Answered / c.Asked;
                var pf = f.Parts.FirstOrDefault(p => p.Part == n);
                double quality, band;
                if (perPart && pf?.Fluency != null)
                {
                    quality = BandScoring.SpeakingOverall(pf.Fluency.Value, pf.Lexical ?? 0, pf.Grammar ?? 0, pf.Pronunciation ?? 0);
                    // Bölümün kriterleri de cevapsız sorularla (0) ortalanır; sayfadaki bütün sayılar birbirinden çıkar:
                    // bölüm bandı bu dört kriterden, üstteki kriterler de üç bölümün bu kriterlerinin ortalamasıdır.
                    double Adj(double? v) => BandScoring.RoundHalf((v ?? 0) * ratio);
                    var (pfl, plx, pgr, ppr) = (Adj(pf.Fluency), Adj(pf.Lexical), Adj(pf.Grammar), Adj(pf.Pronunciation));
                    fl += pfl; lx += plx; gr += pgr; pr += ppr;
                    band = BandScoring.SpeakingOverall(pfl, plx, pgr, ppr);
                    pf = pf with { Fluency = pfl, Lexical = plx, Grammar = pgr, Pronunciation = ppr };
                }
                else
                {
                    // Eski kayıt (bölümün tek bandı var) ya da model bölümü atladı
                    quality = pf?.Band ?? (c.Answered > 0 ? criteria : 0);
                    band = BandScoring.RoundHalf(quality * ratio);
                }

                // Cevapsız soru varsa bölümün "Düzeltmen gerekenler" listesinin başında hatırlatılır
                if (pf != null && c.Answered > 0 && c.Answered < c.Asked && !pf.Bad.Contains(UnansweredNote))
                    pf = pf with { Bad = new List<string> { UnansweredNote }.Concat(pf.Bad).ToList() };
                if (pf != null) parts.Add(pf with { Band = band, QualityBand = quality, Asked = c.Asked, Answered = c.Answered });
                else if (c.Asked > 0)
                    parts.Add(new PartFeedback(n, band, new(), new() { "Bu bölümdeki sorulara İngilizce cevap vermedin." },
                        QualityBand: quality, Asked: c.Asked, Answered: c.Answered));
            }

            // Ulaşılmayan bölüm de ortalamaya 0 olarak girer
            var avg = BandScoring.RoundHalf(Enumerable.Range(1, 3).Sum(n => parts.FirstOrDefault(p => p.Part == n)?.Band ?? 0) / 3);
            f = f with { Parts = parts };

            if (!perPart)   // eski kayıtlar: genel band kriterlerden, bölüm ortalamasıyla sınırlı
                return avg < criteria ? (avg, f with { CriteriaOverall = criteria }) : (criteria, f);

            static double R(double v) => BandScoring.RoundHalf(v / 3);
            return (avg, f with
            {
                Fluency = f.Fluency with { Band = R(fl) },
                Lexical = f.Lexical with { Band = R(lx) },
                Grammar = f.Grammar with { Band = R(gr) },
                Pronunciation = f.Pronunciation with { Band = R(pr) },
                CriteriaOverall = null,
                ModelCriteria = f.ModelCriteria ?? new() { f.Fluency.Band, f.Lexical.Band, f.Grammar.Band, f.Pronunciation.Band },
                ModelCriteriaBand = f.ModelCriteriaBand ?? criteria
            });
        }

        private static bool IsRepeat(string examinerLine) =>
            SpeakingSessionBuilder.Phrases.Repeat.Any(r => examinerLine.StartsWith(r, StringComparison.OrdinalIgnoreCase));

        public const string UnansweredNote =
            "Bu bölümde cevap vermediğin soru var; cevapsız sorular 0 sayıldı ve bölüm puanını düşürdü. Her soruyu dikkatle dinle ve mutlaka cevap ver. Anlamazsan İngilizce \"Can you repeat the question, please?\" diye sor.";

        // Yazıya dökülemeyen konuşma (sayfa böyle işaretler): aday konuştu, cevap sayılır
        public const string Unclear = "[unclear speech]";

        // "um", "OK" gibi dolgu sesleri tek başına cevap değildir
        private static readonly HashSet<string> Fillers = new(StringComparer.OrdinalIgnoreCase)
            { "um", "umm", "uh", "uhh", "er", "erm", "hmm", "mm", "ee", "eee", "ok", "okay", "yeah", "so", "well",
              "hello", "hi", "hey", "thanks", "thank", "you", "sorry" };

        // Cevap sayılan söz: en az bir gerçek İngilizce kelime ([non-English] işaretleri ve dolgu sesleri çıkarılınca).
        // Tek kelimelik cevap ("Antalya.") zayıf bir cevaptır ama cevaptır; kalitesini model değerlendirir.
        private static bool IsAnswer(string? text) => ContentWords(text) >= 1;

        // Adayın tekrar / açıklama isteği ("Can you repeat the question?", "Can you paraphrase it?"): cevap değildir.
        // Sınav sayfasındaki REPEAT_RE ile aynı kalıp; uzun cümle (12 kelimeden fazla) cevap sayılır.
        private static readonly System.Text.RegularExpressions.Regex RepeatRequest = new(
            @"\b(repeat|pardon|rephrase|paraphrase|(say|ask|read|tell|explain|put)\b[^.!?]{0,20}\b(again|another way|differently|simpler|more simply)|explain (the question|that question|this question|what you mean|(it|that|this) (again|to me|please))|you (ask|say|read|tell me) (the|that|this|your) question|didn'?t (understand|catch|get|hear)|don'?t (understand|get it)|one more time|once more|say (that|it)|come again|last word|what (was|is) the question|what do you mean|what does .+ mean)\b|\bagain,? ?(please)? ?\?|^\s*(sorry|excuse me|what)\s*\??\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private static bool IsRepeatRequest(string? text)
        {
            var t = text ?? "";
            return System.Text.RegularExpressions.Regex.Matches(t, @"[\p{L}\p{N}']+").Count <= 12 && RepeatRequest.IsMatch(t);
        }

        // İngilizce cevaptan hemen sonra gelen, İngilizce kelimesi olmayan parça (ör. süre dolup söz kesilince
        // yarım kalan son kelimeler "[non-English]" diye yazıya dökülür) dökümden çıkarılır; cevabın sonundaki
        // "[non-English]" işareti de silinir. Aday konuşmuş ve cevap vermiştir: bu parça hiçbir puanı etkilememeli.
        // Yalnızca Türkçe verilen cevaplar (öncesinde İngilizce cevap yoksa) olduğu gibi kalır ve cevapsız sayılır.
        public static List<TranscriptEntry> DropTrailingFragments(List<TranscriptEntry> transcript)
        {
            var result = new List<TranscriptEntry>(transcript.Count);
            foreach (var e in transcript)
            {
                if (e.Role == "candidate")
                {
                    var prev = result.Count > 0 ? result[^1] : null;
                    bool afterAnswer = prev != null && prev.Role == "candidate" && prev.Part == e.Part && IsAnswer(prev.Text);
                    if (afterAnswer && !IsAnswer(e.Text)) continue;

                    var text = TrailingNonEnglish.Replace(e.Text, "").TrimEnd();
                    if (text.Length > 0 && IsAnswer(text)) { result.Add(e with { Text = text }); continue; }
                }
                result.Add(e);
            }
            return result;
        }

        private static readonly System.Text.RegularExpressions.Regex TrailingNonEnglish = new(
            @"(\s*\[non-english\][\s.,!?]*)+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // Gerçek İngilizce kelime sayısı (yazıya dökülemeyen konuşma yeterince uzun sayılır)
        private static int ContentWords(string? text)
        {
            var raw = text ?? "";
            if (raw.Contains(Unclear, StringComparison.OrdinalIgnoreCase)) return 100;
            var t = System.Text.RegularExpressions.Regex.Replace(raw, @"\[non-english\]", " ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return System.Text.RegularExpressions.Regex.Matches(t, @"[A-Za-z']+").Count(m => !Fillers.Contains(m.Value));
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
