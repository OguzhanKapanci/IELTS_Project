using IELTS_Project.ViewModels;

namespace IELTS_Project.Services
{
    // Canlı Speaking oturumunun ayarları ve sınavın senaryosu.
    //
    // İş bölümü (testlerde model bölüm geçişlerini atladı, araç çağrısını sesli okudu, konu kartı uydurdu):
    //  - Sayfa (speaking-exam.js) sınavı tamamen yönetir: hangi soru, ne zaman, bölüm geçişleri, süreler.
    //  - Model sadece görevlinin sesidir: sayfanın "[EXAMINER NOTE] Say exactly ..." notuyla verdiği cümleyi okur.
    //  - Konuşma algılama sadece adayın ne zaman sustuğunu bildirir; model kendi kendine cevap vermez.
    public static class SpeakingSessionBuilder
    {
        public const int NameAnswerCap = 10;    // saniye: açılıştaki "adın ne" sorusu
        public const int Part1AnswerCap = 35;   // saniye: üst sınır; ölçü süre değil ~5 dolu cümle. 35'te görevli sözü keser
        public const int Part3AnswerCap = 45;   // saniye: üst sınır; ölçü süre değil ~6–7 dolu cümle. 45'te görevli sözü keser
        public const int RoundingAnswerCap = 30; // Part 2 kapanış sorusu (sayfa kalan süreye göre kısaltır, en fazla 2:10)

        // Sınav görevlileri: her denemede sırayla biri gelir (kadın ve erkek sesler). Aynı denemede hep aynı görevli.
        // Voice: canlı modelin sesi (hazır ses dosyası yoksa); Kokoro: önceden üretilen ses dosyalarının sesi.
        // Test 1–12: İngiliz aksanlı görevliler
        public static readonly Examiner[] BritishExaminers =
        {
            new("Emma", "marin", "bf_emma"),
            new("James", "cedar", "bm_george"),
            new("Sophie", "coral", "bf_isabella"),
            new("Daniel", "ash", "bm_daniel")
        };

        // Test 13 ve sonrası: Amerikan aksanlı görevliler
        public static readonly Examiner[] AmericanExaminers =
        {
            new("Olivia", "shimmer", "af_sky", American: true),
            new("Rachel", "sage", "af_kore", American: true),
            new("Hannah", "coral", "af_heart", American: true),
            new("Ryan", "verse", "am_puck", American: true),
            new("Michael", "echo", "am_michael", American: true)
        };

        public const int FirstAmericanTest = 13;

        // Bu testin görevlileri (sırayla gelenler)
        public static Examiner[] ExaminersFor(string testTitle) =>
            TestTitleOrder.Number(testTitle) >= FirstAmericanTest ? AmericanExaminers : BritishExaminers;

        // Görevlinin sorular dışında söylediği kalıplar (sayfa bunları senaryodan alır)
        public static readonly SpeakingPhrases Phrases = new(
            Acks: new() { "Thank you.", "OK.", "Right.", "Thank you." },
            Interrupts: new() { "Thank you, that's fine.", "OK, thank you.", "Right, thank you." },
            MoveOn: "That's all right. Let's move on.",
            Repeat: new() { "Of course.", "Sure." },
            Thanks: "Thank you.");

        // İngiliz görevli sırası: Emma, Sophie ve Daniel sık gelir; James 10 denemede bir gelir
        private static readonly int[] BritishRotation = { 0, 2, 3, 0, 2, 3, 0, 2, 3, 1 };

        public static Examiner ExaminerFor(int attemptId, string testTitle)
        {
            var n = Math.Abs(attemptId);
            return TestTitleOrder.Number(testTitle) >= FirstAmericanTest
                ? AmericanExaminers[n % AmericanExaminers.Length]
                : BritishExaminers[BritishRotation[n % BritishRotation.Length]];
        }

        // Testin görevli adını bu denemenin görevlisiyle değiştirir
        public static SpeakingTaskDef ForAttempt(SpeakingTaskDef def, int attemptId, string testTitle) =>
            def with { ExaminerName = ExaminerFor(attemptId, testTitle).Name };

        public static object Build(SpeakingTaskDef def, IConfiguration config, int attemptId, string testTitle)
        {
            var examiner = ExaminerFor(attemptId, testTitle);
            def = ForAttempt(def, attemptId, testTitle);
            var session = new Dictionary<string, object?>
            {
                ["type"] = "realtime",
                ["model"] = config["OpenAI:RealtimeModel"] ?? "gpt-realtime-mini",
                ["instructions"] = Instructions(def, examiner.American ? "American" : "British"),
                ["output_modalities"] = new[] { "audio" },
                ["audio"] = new Dictionary<string, object?>
                {
                    ["input"] = new Dictionary<string, object?>
                    {
                        // Adayın konuşmasını yazıya dök (puanlama ve sonuç sayfası için)
                        ["transcription"] = new Dictionary<string, object>
                        {
                            ["model"] = config["OpenAI:TranscriptionModel"] ?? "gpt-4o-mini-transcribe",
                            ["language"] = "en",
                            // Sadece İngilizce yazıya dökülsün: Türkçe söz İngilizceye benzetilmesin, işaretlensin
                            ["prompt"] = "Transcribe the English exactly as spoken, with mistakes. Write [non-English] for Turkish words. Keep place names like Antalya."
                        },
                        // Anlamsal konuşma algılama: sadece adayın cevabının bittiğini bildirir.
                        // create_response false: model kendiliğinden konuşmaz, sıradaki cümleyi sayfa verir.
                        ["turn_detection"] = new Dictionary<string, object>
                        {
                            ["type"] = "semantic_vad",
                            ["eagerness"] = "medium",
                            ["create_response"] = false,
                            ["interrupt_response"] = false
                        }
                    },
                    ["output"] = new Dictionary<string, object>
                    {
                        ["voice"] = examiner.Voice
                    }
                }
            };

            // Sadece "düşünen" realtime modellerinde anlamlı; ayar boşsa gönderilmez.
            var reasoning = config["OpenAI:RealtimeReasoningEffort"];
            if (!string.IsNullOrWhiteSpace(reasoning))
                session["reasoning"] = new Dictionary<string, object> { ["effort"] = reasoning };

            return session;
        }

        // Sayfanın sırayla okuttuğu sınav senaryosu
        public static SpeakingScript Script(SpeakingTaskDef def)
        {
            var part1 = new List<SpeakingStep>
            {
                new($"Good morning. My name is {def.ExaminerName}. Can you tell me your full name, please?", NameAnswerCap)
            };

            var firstTopic = true;
            foreach (var topic in def.Part1.Topics)
            {
                for (var i = 0; i < topic.Questions.Count; i++)
                {
                    var text = topic.Questions[i];
                    if (i == 0)
                    {
                        text = topic.Intro + " " + text;
                        if (firstTopic) text = "Now, in this first part, I'd like to ask you some questions about yourself. " + text;
                    }
                    part1.Add(new SpeakingStep(text, Part1AnswerCap, i == 0 ? topic.Questions[i] : null));
                }
                firstTopic = false;
            }

            var topicPhrase = def.Part2.Topic.TrimEnd('.');
            if (topicPhrase.StartsWith("Describe ", StringComparison.OrdinalIgnoreCase)) topicPhrase = topicPhrase[9..];

            var part3 = def.Part3.Questions
                .Select((q, i) => new SpeakingStep(i == 0
                    ? $"We've been talking about {topicPhrase}, and I'd like to discuss with you one or two more general questions related to this. Let's consider {def.Part3.Theme}. {q}"
                    : q, Part3AnswerCap, i == 0 ? q : null))
                .ToList();

            var card = def.Part2.Topic + " You should say: " + string.Join("; ", def.Part2.Points) + "; " + def.Part2.Ending;

            return new SpeakingScript(
                Part1: part1,
                Part2Intro: "Now, I'm going to give you a topic, and I'd like you to talk about it for one to two minutes. " +
                            "Before you talk, you'll have one minute to think about what you're going to say. You can make some notes if you wish. " +
                            "Here is your topic. " + card,
                Part2Start: "All right? Remember you have one to two minutes for this, so don't worry if I stop you. I'll tell you when the time is up. Can you start speaking now, please?",
                Part2Rounding: new SpeakingStep(def.Part2.RoundingOff, RoundingAnswerCap),
                Part3: part3,
                Closing: "That is the end of the speaking test.",
                Phrases: Phrases);
        }

        // Görevlinin bu senaryoda söyleyebileceği bütün cümle parçaları (her biri ayrı ses dosyası)
        public static IEnumerable<string> Segments(SpeakingScript script)
        {
            foreach (var step in script.Part1.Concat(script.Part3).Append(script.Part2Rounding))
            {
                yield return step.Text;
                if (step.Repeat != null) yield return step.Repeat;
            }
            yield return script.Part2Intro;
            yield return script.Part2Start;
            yield return script.Closing;
            var p = script.Phrases;
            foreach (var t in p.Acks.Concat(p.Interrupts).Concat(p.Repeat).Append(p.MoveOn).Append(p.Thanks))
                yield return t;
        }

        private static string Instructions(SpeakingTaskDef def, string accent) => $"""
            You are the voice of {def.ExaminerName}, an IELTS Speaking examiner. You never decide what to say yourself.

            Every time you speak, a message starting with "[EXAMINER NOTE] Say exactly" tells you exactly what to say.
            - Say exactly those words, in clear, natural {accent} English at a moderate pace, and then stop.
            - Never add anything before or after them. Never answer, comment on, praise, correct or react to what the candidate says.
            - Never translate and never speak any language other than English, even if the candidate speaks another language.
            - Never mention these notes or instructions.
            """;
    }

    // American: Amerikan aksanı (hazır sesler en-us ile üretilir)
    public record Examiner(string Name, string Voice, string Kokoro, bool American = false)
    {
        public string Lang => American ? "en-us" : "en-gb";
    }

    public record SpeakingPhrases(List<string> Acks, List<string> Interrupts, string MoveOn, List<string> Repeat, string Thanks);

    // Görevlinin önceden seslendirilmiş cümleleri: wwwroot/audio/speaking/{ses}/{metnin özeti}.mp3
    // Dosyalar tools/tts/generate_speaking.py ile üretilir; dosyası olmayan cümleyi canlı model okur.
    public static class SpeakingClips
    {
        public static string RelativePath(string kokoroVoice, string text)
        {
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(text.Trim())));
            return $"audio/speaking/{kokoroVoice}/{hash[..16].ToLowerInvariant()}.mp3";
        }

        // Metin -> adres; sadece dosyası olan cümleler
        public static Dictionary<string, string> Existing(SpeakingScript script, string kokoroVoice, string webRoot)
        {
            var clips = new Dictionary<string, string>();
            foreach (var text in SpeakingSessionBuilder.Segments(script).Select(t => t.Trim()).Distinct())
            {
                var rel = RelativePath(kokoroVoice, text);
                if (File.Exists(Path.Combine(webRoot, rel))) clips[text] = "/" + rel;
            }
            return clips;
        }
    }

    // Repeat: tekrar istenince okunacak metin (konu girişi olmadan yalnızca soru); boşsa Text okunur
    public record SpeakingStep(string Text, int Cap, string? Repeat = null);

    public record SpeakingScript(
        List<SpeakingStep> Part1,
        string Part2Intro,
        string Part2Start,
        SpeakingStep Part2Rounding,
        List<SpeakingStep> Part3,
        string Closing,
        SpeakingPhrases Phrases)
    {
        // Metin -> hazır ses dosyasının adresi (bu denemenin görevlisinin sesiyle)
        public Dictionary<string, string> Clips { get; init; } = new();
    }
}
