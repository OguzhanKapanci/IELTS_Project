using IELTS_Project.Models;

namespace IELTS_Project.ViewModels
{
    // ExamPassage.ContentJson içindeki Speaking test tanımı
    public record SpeakingTaskDef(string ExaminerName, SpeakingPart1Def Part1, SpeakingPart2Def Part2, SpeakingPart3Def Part3);

    public record SpeakingPart1Def(List<SpeakingTopicDef> Topics);

    public record SpeakingTopicDef(string Name, string Intro, List<string> Questions);

    public record SpeakingPart2Def(string Topic, List<string> Points, string Ending, string RoundingOff);

    public record SpeakingPart3Def(string Theme, List<string> Questions);

    // Konuşma dökümünün bir satırı. Role: "examiner" | "candidate"
    public record TranscriptEntry(string Role, int Part, string Text);

    // Yapay zekâ değerlendirmesi (FeedbackJson)
    // Parts: bölüm bölüm tahmini band ve öğüt. LengthPenalty: az ya da boş cümleli cevaplar için Akıcılık'tan düşülen puan
    // (FluencyBeforePenalty: düşülmeden önceki band). Conclusion: sonuç paragrafı.
    // CriteriaOverall: genel band part ortalamasıyla sınırlandıysa, dört kriterden hesaplanan band.
    // Weaknesses, Strengths, ModelAnswers, GoodPhrases, Upgrades, RepeatedPhrases: yalnızca eski kayıtlarda var; artık üretilmiyor ve gösterilmiyor.
    public record SpeakingFeedback(
        CriterionFeedback Fluency,
        CriterionFeedback Lexical,
        CriterionFeedback Grammar,
        CriterionFeedback Pronunciation,
        string Summary,
        List<string>? Strengths, // eski sonuçlarda var; yeni değerlendirmelerde güçlü yönler bölüm bölüm veriliyor
        List<string> Improvements,
        List<CorrectionFeedback> Corrections,
        List<PartFeedback>? Parts = null,
        double? LengthPenalty = null,
        double? FluencyBeforePenalty = null,
        string? Conclusion = null,
        List<ModelAnswer>? ModelAnswers = null,
        List<GoodPhrase>? GoodPhrases = null,
        List<WordUpgrade>? Upgrades = null,
        List<RepeatedPhrase>? RepeatedPhrases = null,
        List<string>? Weaknesses = null,
        double? CriteriaOverall = null,
        // Karşılaştırma için (sayfada gösterilmez): modelin bütün sınav için verdiği dört kriter
        // (akıcılık, kelime, dil bilgisi, telaffuz) ve bunlardan eski kuralla çıkan band
        List<double>? ModelCriteria = null,
        double? ModelCriteriaBand = null);

    // Zayıf bir cevabın, adayın kendi fikirleriyle band 7–8 seviyesinde yeniden yazılmış hali
    public record ModelAnswer(int Part, string Question, string Original, string Improved, string Note);

    // İyi kullandığı ifade ve neden iyi olduğu
    public record GoodPhrase(string Phrase, string Note);

    // Kullandığı basit kelime ve yerine kullanılabilecek daha üst düzey karşılıklar
    public record WordUpgrade(string Used, string Better, string Note);

    // Çok tekrar ettiği kalıp ve öneri (sayı verilmez)
    public record RepeatedPhrase(string Phrase, string Advice);

    // Bir partın değerlendirmesi: band, iyi yaptıkları, hataları ve cevapların ne kadar geliştirildiği
    // (Development: full | simple | overlong | thin | very_thin; DevelopmentNote: cümle sayısı ve doluluğu hakkında öğüt)
    // Fluency/Lexical/Grammar/Pronunciation: bu bölümün dört kriter bandı (sadece verilen cevaplara göre).
    // QualityBand: bu dört kriterden hesaplanan band; Asked/Answered: sorulan ve cevaplanan soru sayısı.
    // Band = QualityBand × Answered / Asked (cevapsız soru 0). Eski kayıtlarda bu alanlar yok.
    public record PartFeedback(int Part, double Band, List<string> Good, List<string> Bad, string? Development = null, string? DevelopmentNote = null,
        double? QualityBand = null, int? Asked = null, int? Answered = null,
        double? Fluency = null, double? Lexical = null, double? Grammar = null, double? Pronunciation = null);

    // Tarayıcının ölçtüğü cevap süreleri (TimingJson). Seconds: adayın konuşma süresi; Cut: süre dolduğu için kesildi;
    // Pauses: cevabın ortasında 2 sn ve üstü sessizlik sayısı.
    public record SpeakingTiming(
        List<AnswerTiming>? Answers,
        int? Part2TalkSeconds,
        bool Part2FollowUp,
        int? Part2FollowUpSeconds,
        int Part2Pauses = 0,
        SpeakingUsage? Usage = null);

    // Sınavın OpenAI kullanımı (tarayıcı realtime olaylarından toplar): maliyeti ölçmek için
    public record SpeakingUsage(int Responses, int RealtimeInput, int RealtimeCachedInput, int RealtimeAudioInput,
        int RealtimeOutput, int RealtimeAudioOutput, int TranscriptionInput, int TranscriptionOutput);

    public record AnswerTiming(int Part, int Seconds, bool Cut, int Pauses = 0);

    // ---- Sınav ekranı ----
    public class SpeakingTakeVm
    {
        public int AttemptId { get; set; }
        public string Title { get; set; } = string.Empty;
        public SpeakingTaskDef Def { get; set; } = null!;
        public IELTS_Project.Services.SpeakingScript Script { get; set; } = null!;
        public int MaxSeconds { get; set; }
    }

    // ---- Sonuç sayfası ----
    public class SpeakingResultVm
    {
        public int AttemptId { get; set; }
        public int TestId { get; set; }
        public string Title { get; set; } = string.Empty;
        public DateTime SubmittedAt { get; set; }
        public int DurationSeconds { get; set; }
        public int CandidateWordCount { get; set; }
        public GradingStatus Status { get; set; }
        public double? Band { get; set; }
        public SpeakingFeedback? Feedback { get; set; }
        public List<TranscriptEntry> Transcript { get; set; } = new();
        public string? Error { get; set; }
        public SpeakingTiming? Timing { get; set; }
    }
}
