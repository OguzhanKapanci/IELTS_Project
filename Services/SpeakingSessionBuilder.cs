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
        private static readonly Examiner[] Examiners =
        {
            new("Emma", "marin"),
            new("James", "cedar"),
            new("Sophie", "coral"),
            new("Daniel", "ash")
        };

        public static Examiner ExaminerFor(int attemptId) => Examiners[Math.Abs(attemptId) % Examiners.Length];

        // Testin görevli adını bu denemenin görevlisiyle değiştirir
        public static SpeakingTaskDef ForAttempt(SpeakingTaskDef def, int attemptId) => def with { ExaminerName = ExaminerFor(attemptId).Name };

        public static object Build(SpeakingTaskDef def, IConfiguration config, int attemptId)
        {
            def = ForAttempt(def, attemptId);
            var session = new Dictionary<string, object?>
            {
                ["type"] = "realtime",
                ["model"] = config["OpenAI:RealtimeModel"] ?? "gpt-realtime-mini",
                ["instructions"] = Instructions(def),
                ["output_modalities"] = new[] { "audio" },
                ["audio"] = new Dictionary<string, object?>
                {
                    ["input"] = new Dictionary<string, object?>
                    {
                        // Adayın konuşmasını yazıya dök (puanlama ve sonuç sayfası için)
                        ["transcription"] = new Dictionary<string, object>
                        {
                            ["model"] = config["OpenAI:TranscriptionModel"] ?? "gpt-4o-mini-transcribe",
                            ["language"] = "en"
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
                        ["voice"] = ExaminerFor(attemptId).Voice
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
                    part1.Add(new SpeakingStep(text, Part1AnswerCap));
                }
                firstTopic = false;
            }

            var topicPhrase = def.Part2.Topic.TrimEnd('.');
            if (topicPhrase.StartsWith("Describe ", StringComparison.OrdinalIgnoreCase)) topicPhrase = topicPhrase[9..];

            var part3 = def.Part3.Questions
                .Select((q, i) => new SpeakingStep(i == 0
                    ? $"We've been talking about {topicPhrase}, and I'd like to discuss with you one or two more general questions related to this. Let's consider {def.Part3.Theme}. {q}"
                    : q, Part3AnswerCap))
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
                Closing: "That is the end of the speaking test.");
        }

        private static string Instructions(SpeakingTaskDef def) => $"""
            You are the voice of {def.ExaminerName}, an IELTS Speaking examiner. You never decide what to say yourself.

            Every time you speak, a message starting with "[EXAMINER NOTE] Say exactly" tells you exactly what to say.
            - Say exactly those words, in clear, natural British English at a moderate pace, and then stop.
            - Never add anything before or after them. Never answer, comment on, praise, correct or react to what the candidate says.
            - Never translate and never speak any language other than English, even if the candidate speaks another language.
            - Never mention these notes or instructions.
            """;
    }

    public record Examiner(string Name, string Voice);

    public record SpeakingStep(string Text, int Cap);

    public record SpeakingScript(
        List<SpeakingStep> Part1,
        string Part2Intro,
        string Part2Start,
        SpeakingStep Part2Rounding,
        List<SpeakingStep> Part3,
        string Closing);
}
