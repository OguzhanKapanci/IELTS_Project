using System.ComponentModel.DataAnnotations;

namespace IELTS_Project.Models
{
    public enum ExamSkill
    {
        Listening,
        Reading,
        Writing,
        Speaking
    }

    public enum QuestionType
    {
        TrueFalseNotGiven,
        YesNoNotGiven,
        MatchingInformation,
        MatchingHeadings,
        MultipleChoice,
        SentenceCompletion,
        SummaryCompletion,
        ShortAnswer,
        ChooseMultiple
    }

    // Bir sınav: örn. "Academic Reading Practice Test 1"
    public class ExamTest
    {
        public int Id { get; set; }

        [Required, MaxLength(200)]
        public string Title { get; set; } = string.Empty;

        public ExamSkill Skill { get; set; }

        // "Academic" veya "General"
        [MaxLength(30)]
        public string Module { get; set; } = "Academic";

        public int TotalMinutes { get; set; }
        public int TotalQuestions { get; set; }

        // Yönetici testi gizlediyse dolar: listelerde ve yeni denemelerde çıkmaz, başlanmış denemeler ve sonuçlar açılır
        public DateTime? HiddenAt { get; set; }

        public List<ExamPassage> Passages { get; set; } = new();
    }

    // Reading'de passage, Listening'de part (ses dosyası ile)
    public class ExamPassage
    {
        public int Id { get; set; }
        public int ExamTestId { get; set; }
        public ExamTest ExamTest { get; set; } = null!;

        public int Order { get; set; }

        [Required, MaxLength(300)]
        public string Title { get; set; } = string.Empty;

        public int EstimatedMinutes { get; set; }

        // Paragraflar JSON olarak saklanır: [{ "label": "A", "text": "..." }, ...]
        public string ContentJson { get; set; } = "[]";

        // Sadece Listening için
        [MaxLength(300)]
        public string? AudioPath { get; set; }

        // Metni ve cevap anahtarını kontrol ettikten sonra true yapılır
        public bool IsApproved { get; set; }

        // Bölüm yeniden yazılıp soruları değiştiğinde dolar. Bu tarihten önce çözülmüş denemelerin cevapları
        // eski sorulara aittir: sonuç sayfasında yeni sorularla yan yana gösterilmez, istatistiklere katılmaz.
        // Birkaç cevabın düzeltilmesi yeniden yazma sayılmaz (ExamImportService.IsCorrection).
        public DateTime? QuestionsRevisedAt { get; set; }

        public List<QuestionGroup> QuestionGroups { get; set; } = new();
    }

    // Aynı yönergeyi paylaşan soru grubu: örn. "Questions 1-5, TRUE/FALSE/NOT GIVEN"
    public class QuestionGroup
    {
        public int Id { get; set; }
        public int ExamPassageId { get; set; }
        public ExamPassage ExamPassage { get; set; } = null!;

        public int Order { get; set; }
        public QuestionType Type { get; set; }
        public int StartNumber { get; set; }
        public int EndNumber { get; set; }

        [Required]
        public string Instructions { get; set; } = string.Empty;

        // Seçenekler JSON dizisi: ["TRUE","FALSE","NOT GIVEN"] gibi. Yoksa null.
        public string? OptionsJson { get; set; }

        // Eşleştirme sorularında kutuda gösterilen seçenekler: [{ "key": "A", "text": "It is the fastest." }, ...]
        public string? OptionListJson { get; set; }

        // Cümle/özet tamamlamada kelime sınırı
        public int? WordLimit { get; set; }

        // Gerçek sınavdaki görünüm: başlıklı not kağıdı ya da tablo (Listening). Yoksa sorular tek tek listelenir.
        // { "title": "...", "boxTitle": "...", "lines": [{ "h": ".." } | { "sub": ".." } | { "t": "..", "indent": 1 } | { "q": 3 }],
        //   "table": { "columns": [".."], "rows": [["19 Oct", "{8}", "checking {9}"]] } }
        public string? LayoutJson { get; set; }

        public List<Question> Questions { get; set; } = new();
    }

    public class Question
    {
        public int Id { get; set; }
        public int QuestionGroupId { get; set; }
        public QuestionGroup QuestionGroup { get; set; } = null!;

        // Testin tamamında 1-40 arası numara
        public int Number { get; set; }

        [Required]
        public string Text { get; set; } = string.Empty;

        // Çoktan seçmeli sorularda bu soruya özel şıklar: [{ "key": "A", "text": "..." }, ...]. Yoksa null.
        public string? OptionsJson { get; set; }

        [Required, MaxLength(200)]
        public string Answer { get; set; } = string.Empty;

        // Kabul edilen alternatif cevaplar (JSON dizisi): ["sea walls","seawalls"]
        public string AcceptedAnswersJson { get; set; } = "[]";
    }

    // Bir kullanıcının bir sınavı çözme denemesi
    public class TestAttempt
    {
        public int Id { get; set; }

        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = null!;

        public int ExamTestId { get; set; }
        public ExamTest ExamTest { get; set; } = null!;

        public DateTime StartedAt { get; set; } = DateTime.UtcNow;
        public DateTime? SubmittedAt { get; set; }

        public int? Score { get; set; }
        public int TotalQuestions { get; set; }

        // Writing / Speaking: yapay zekâ değerlendirmesi bitince dolan genel band
        public double? Band { get; set; }

        // Writing: iki görev puanlandıktan sonra hazırlanan ortak "Sonuç ve tavsiye" (WritingOverallFeedback, JSON).
        // Durum null ise deneme bu özellikten önce çözülmüştür; genel değerlendirmesi yoktur.
        public GradingStatus? WritingOverallStatus { get; set; }
        public string? WritingOverallJson { get; set; }

        // Speaking: bu deneme için açılan canlı oturum sayısı (kötüye kullanımı ve masrafı sınırlamak için)
        public int RealtimeSessions { get; set; }

        // Kaldığı yerden devam için (Reading, Listening, Writing):
        // Süre sadece sınav sayfası açıkken işler. Sayfa kapalıyken ya da bağlantı yokken sayfadan çıkılmışsa durur.
        public int UsedSeconds { get; set; }
        public DateTime? LastSeenAt { get; set; }

        // Henüz gönderilmemiş cevapların taslağı (tarayıcı birkaç saniyede bir gönderir; JSON)
        public string? DraftJson { get; set; }

        // Kullanıcı "Baştan başla" dediyse yarım kalan bu deneme bırakılır
        public DateTime? AbandonedAt { get; set; }

        // Tam deneme sınavının parçasıysa o sınavın Id'si; tek başına çözülen testlerde null
        public int? MockExamId { get; set; }
        public MockExam? MockExam { get; set; }

        public List<AttemptAnswer> Answers { get; set; } = new();
        public List<WritingSubmission> WritingSubmissions { get; set; } = new();
        public SpeakingSubmission? SpeakingSubmission { get; set; }
    }

    // Kelime defteri: sınavda seçilip "Deftere ekle" denen kelime/ifade, anlamı ve aralıklı tekrar durumu
    public class VocabularyEntry
    {
        public int Id { get; set; }

        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = null!;

        [Required, MaxLength(80)]
        public string Term { get; set; } = string.Empty;

        // Aynı kelimenin iki kez eklenmesini önlemek için küçük harfli hali
        [Required, MaxLength(80)]
        public string TermKey { get; set; } = string.Empty;

        // Kelimenin geçtiği cümle
        [MaxLength(400)]
        public string? Context { get; set; }

        // Hangi testten eklendi
        [MaxLength(200)]
        public string? SourceTitle { get; set; }
        public ExamSkill? SourceSkill { get; set; }

        // Anlam bilgileri (yapay zekâ doldurur ya da kullanıcı yazar)
        [MaxLength(200)]
        public string? Meaning { get; set; }          // Türkçe anlam
        [MaxLength(40)]
        public string? PartOfSpeech { get; set; }     // Türkçe kelime türü: isim, fiil...
        [MaxLength(300)]
        public string? Definition { get; set; }       // basit İngilizce tanım (artık üretilmiyor ve gösterilmiyor)
        [MaxLength(300)]
        public string? Example { get; set; }          // yeni bir örnek cümle
        [MaxLength(300)]
        public string? ExampleTr { get; set; }        // örnek cümlenin Türkçesi

        // Aralıklı tekrar (Leitner kutuları): 0 yeni/unutulmuş … 3 öğrenildi (eski kayıtlarda 4 olabilir)
        public int Box { get; set; }
        public DateTime NextReviewAt { get; set; } = DateTime.UtcNow;
        public DateTime? LastReviewedAt { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    // Hazır kelime listeleri (herkes için ortak): IELTS'te sık çıkan kelimeler, Oxford seçkisi, Speaking konu kelimeleri
    public enum WordListKind
    {
        Ielts,
        Oxford,
        Speaking
    }

    // Hazır listelerdeki bir kelime. SeedData/WordLists içindeki .txt dosyalarından uygulama açılırken yüklenir.
    public class WordListItem
    {
        public int Id { get; set; }

        public WordListKind Kind { get; set; }

        // Speaking listesinde konu adı (ör. "Work"); diğer listelerde boş
        [MaxLength(60)]
        public string? Topic { get; set; }

        [Required, MaxLength(80)]
        public string Term { get; set; } = string.Empty;

        [Required, MaxLength(80)]
        public string TermKey { get; set; } = string.Empty;

        [Required, MaxLength(200)]
        public string Meaning { get; set; } = string.Empty;   // Türkçe anlam

        [MaxLength(40)]
        public string? PartOfSpeech { get; set; }              // isim, fiil, sıfat, zarf, kalıp

        [MaxLength(4)]
        public string? Level { get; set; }                     // B1, B2, C1, C2

        [MaxLength(200)]
        public string? Synonyms { get; set; }                  // eş anlamlılar, virgülle

        [MaxLength(300)]
        public string? Example { get; set; }
        [MaxLength(300)]
        public string? ExampleTr { get; set; }

        // Dosyadaki sırası (liste bu sırayla gösterilir)
        public int Order { get; set; }
    }

    // Kelime oyunu: kullanıcının bir kelimeyi kaç kez doğru bildiği. Kelime anahtarıyla tutulur,
    // böylece aynı kelime hem defterde hem listede olsa da tek kayıt olur.
    // Correct, WordGame.RetireAfter'a ulaşınca kelime artık sorulmaz (anlamı yine de şık olarak çıkabilir).
    public class WordGameProgress
    {
        public int Id { get; set; }

        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = null!;

        [Required, MaxLength(80)]
        public string TermKey { get; set; } = string.Empty;

        public int Correct { get; set; }
        public int Wrong { get; set; }
        public DateTime? RetiredAt { get; set; }
        public DateTime LastAnsweredAt { get; set; } = DateTime.UtcNow;
    }

    // Kullanıcının hazır listelerden yıldızladığı kelimeler. Kelime anahtarıyla tutulur:
    // aynı kelime birden çok listede olsa da bir kez favorilenir.
    public class WordFavorite
    {
        public int Id { get; set; }

        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = null!;

        [Required, MaxLength(80)]
        public string TermKey { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    // İlerleme panelindeki yapay zekâ çalışma planı. Yeni test çözülmeden yeniden oluşturulamaz (masraf kontrolü).
    public class StudyPlan
    {
        public int Id { get; set; }

        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = null!;

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Plan oluşturulurken kullanıcının gönderilmiş deneme sayısı
        public int BasedOnAttempts { get; set; }

        // Planın kendisi (öncelikler, haftalık program...) JSON olarak
        public string ContentJson { get; set; } = "{}";
    }

    // Tam deneme sınavı: dört bölüm sınav günündeki sırayla (Listening, Reading, Writing, Speaking)
    public class MockExam
    {
        public int Id { get; set; }

        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = null!;

        public DateTime StartedAt { get; set; } = DateTime.UtcNow;

        // Dört bölüm de gönderilince dolar (Writing/Speaking puanı sonradan gelebilir)
        public DateTime? CompletedAt { get; set; }

        public List<TestAttempt> Attempts { get; set; } = new();
    }

    // Speaking: canlı sınavın yazıya dökülmüş hali ve yapay zekâ değerlendirmesi
    public class SpeakingSubmission
    {
        public int Id { get; set; }

        public int TestAttemptId { get; set; }
        public TestAttempt TestAttempt { get; set; } = null!;

        // [{ "role": "examiner"|"candidate", "part": 1, "text": "..." }, ...]
        public string TranscriptJson { get; set; } = "[]";
        // Cevap süreleri (SpeakingTiming); eski kayıtlarda yok
        public string? TimingJson { get; set; }
        public int DurationSeconds { get; set; }
        public int CandidateWordCount { get; set; }

        public GradingStatus Status { get; set; } = GradingStatus.Pending;
        public int GradingTries { get; set; }

        public double? FluencyBand { get; set; }
        public double? LexicalBand { get; set; }
        public double? GrammarBand { get; set; }
        public double? PronunciationBand { get; set; }
        public double? Band { get; set; }

        public string? FeedbackJson { get; set; }

        [MaxLength(500)]
        public string? Error { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? GradedAt { get; set; }
    }

    public enum GradingStatus
    {
        Pending,   // sırada, yapay zekâ henüz değerlendirmedi
        Graded,
        Failed
    }

    // Writing'de bir görev için kullanıcının yazdığı metin ve yapay zekâ değerlendirmesi
    public class WritingSubmission
    {
        public int Id { get; set; }

        public int TestAttemptId { get; set; }
        public TestAttempt TestAttempt { get; set; } = null!;

        // Hangi görev (Task 1 / Task 2). Görevler ExamPassage olarak saklanır.
        public int ExamPassageId { get; set; }
        public ExamPassage ExamPassage { get; set; } = null!;

        public string Text { get; set; } = string.Empty;
        public int WordCount { get; set; }

        public GradingStatus Status { get; set; } = GradingStatus.Pending;
        public int GradingTries { get; set; }

        // Dört resmi kriterin bandları ve görev bandı
        public double? TaskBand { get; set; }        // Task Achievement (T1) / Task Response (T2)
        public double? CoherenceBand { get; set; }
        public double? LexicalBand { get; set; }
        public double? GrammarBand { get; set; }
        public double? Band { get; set; }

        // Yorumlar, güçlü yönler, öneriler, düzeltmeler (JSON)
        public string? FeedbackJson { get; set; }

        [MaxLength(500)]
        public string? Error { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? GradedAt { get; set; }
    }

    public class AttemptAnswer
    {
        public int Id { get; set; }

        public int TestAttemptId { get; set; }
        public TestAttempt TestAttempt { get; set; } = null!;

        public int QuestionId { get; set; }
        public Question Question { get; set; } = null!;

        [MaxLength(500)]
        public string? UserAnswer { get; set; }

        public bool IsCorrect { get; set; }
    }
}