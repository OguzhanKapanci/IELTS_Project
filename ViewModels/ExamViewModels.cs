using IELTS_Project.Models;

namespace IELTS_Project.ViewModels
{
    // ---- Liste sayfası (Reading, Listening ortak) ----
    public class SkillIndexVm
    {
        public ExamSkill Skill { get; set; }
        public string Kicker { get; set; } = string.Empty;       // "Bölüm I"
        public string Description { get; set; } = string.Empty;

        // Writing'de açıklamanın altında listelenen değerlendirme kriterleri: (İngilizce adı, Türkçesi)
        public List<(string English, string Turkish)> Criteria { get; set; } = new();

        public List<TestListItemVm> Tests { get; set; } = new();
    }

    public class TestListItemVm
    {
        public int TestId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Module { get; set; } = string.Empty;
        public int TotalMinutes { get; set; }
        public int TotalQuestions { get; set; }
        public int PartCount { get; set; }

        // Giriş yapmış kullanıcı için
        public int AttemptCount { get; set; }
        public double? BestBand { get; set; }
        public int? LastAttemptId { get; set; }
        public bool HasUnfinished { get; set; }

        // Üyelik planı: test kilitli mi, kaç hak kaldı (null = sınırsız)
        public bool Locked { get; set; }
        public string? LockReason { get; set; }

        // Yönetici testi gizledi: yalnızca bu testi çözmüş ya da yarım bırakmış kullanıcı görür, yeni deneme açılmaz
        public bool Hidden { get; set; }
        public int? RunsLeft { get; set; }
    }

    // ---- Çözme ekranı ----
    // DİKKAT: Bu modellerde cevap anahtarı ve Listening transcript'i YOK. Tarayıcıya giden HTML'de görünmemeli.
    public class TakeVm
    {
        public int AttemptId { get; set; }
        public string Title { get; set; } = string.Empty;
        public int RemainingSeconds { get; set; }
        public string? DraftJson { get; set; }   // sunucuda saklanan cevap taslağı (kaldığı yerden devam)
        public int TotalQuestions { get; set; }
        public List<PassageVm> Passages { get; set; } = new();
    }

    public class PassageVm
    {
        public int Order { get; set; }
        public string Title { get; set; } = string.Empty;
        public List<ParagraphVm> Paragraphs { get; set; } = new();   // sadece Reading
        public string? AudioPath { get; set; }                       // sadece Listening
        public List<GroupVm> Groups { get; set; } = new();

        public int FirstNumber => Groups.Count == 0 ? 0 : Groups.Min(g => g.StartNumber);
        public int LastNumber => Groups.Count == 0 ? 0 : Groups.Max(g => g.EndNumber);
    }

    public record ParagraphVm(string Label, string Text);

    public record OptionVm(string Key, string Text);

    public class GroupVm
    {
        public QuestionType Type { get; set; }
        public int StartNumber { get; set; }
        public int EndNumber { get; set; }
        public string Instructions { get; set; } = string.Empty;
        public List<string> Options { get; set; } = new();          // TRUE/FALSE/NOT GIVEN, A-F gibi kısa seçenekler
        public List<OptionVm> OptionList { get; set; } = new();     // eşleştirme kutusundaki açıklamalı seçenekler
        public int? WordLimit { get; set; }
        public List<QuestionVm> Questions { get; set; } = new();
        public GroupLayoutVm? Layout { get; set; }                  // not kağıdı / tablo görünümü (yoksa klasik liste)
    }

    // Soru grubunun gerçek sınavdaki görünümü (bkz. QuestionGroup.LayoutJson)
    public class GroupLayoutVm
    {
        public string? Title { get; set; }
        public string? BoxTitle { get; set; }
        public string? Image { get; set; }     // harita / plan sorusu görseli (wwwroot altındaki yol)
        public string? ImageAlt { get; set; }
        public List<LayoutLineVm>? Lines { get; set; }
        public LayoutTableVm? Table { get; set; }
        public List<string>? Flow { get; set; } // akış şeması: yukarıdan aşağı oklarla bağlı kutular, "{25}" boşluk
    }

    public class LayoutLineVm
    {
        public string? H { get; set; }       // bölüm başlığı
        public string? Sub { get; set; }     // alt başlık
        public string? T { get; set; }       // soru olmayan madde
        public int? Q { get; set; }          // soru numarası
        public int Indent { get; set; }
    }

    public class LayoutTableVm
    {
        public List<string> Columns { get; set; } = new();
        public List<List<string>> Rows { get; set; } = new();
    }

    // Options: sadece bu soruya özel şıklar (çoktan seçmeli)
    public record QuestionVm(int Id, int Number, string Text, List<OptionVm>? Options);

    // ---- Sonuç sayfası ----
    public class ResultVm
    {
        public ExamSkill Skill { get; set; }
        public int AttemptId { get; set; }
        public int TestId { get; set; }
        public string Title { get; set; } = string.Empty;
        public int Score { get; set; }
        public int TotalQuestions { get; set; }
        public double Band { get; set; }
        public TimeSpan? Duration { get; set; }
        public DateTime SubmittedAt { get; set; }
        public List<ResultPartVm> Parts { get; set; } = new();
    }

    public class ResultPartVm
    {
        public int Order { get; set; }
        public string Title { get; set; } = string.Empty;
        public List<ResultRowVm> Rows { get; set; } = new();
        public List<TranscriptLineVm> Transcript { get; set; } = new();   // sadece Listening
        public List<EvidenceParagraphVm> Evidence { get; set; } = new();  // sadece Reading, cevap yerleri işaretliyse
        public int Correct => Rows.Count(r => r.IsCorrect);
        // Bu bölüm deneme çözüldükten sonra yeniden yazıldı: sorular ve metin artık farklı, sadece puan gösterilir
        public bool Revised { get; set; }
    }

    public record ResultRowVm(int Number, string Question, string? UserAnswer, string CorrectAnswer, bool IsCorrect, bool KeptPoint = false);

    public record TranscriptLineVm(string Speaker, string Text, List<int>? Q);

    // Reading sonucunda "Metindeki cevaplar" kutusu: paragraf, cevabın geçtiği ve geçmediği parçalara bölünür.
    // Questions: cevabı paragrafın tamamı olan sorular (başlık eşleştirme)
    public record EvidenceParagraphVm(string Label, List<int> Questions, List<EvidencePieceVm> Pieces);
    public record EvidencePieceVm(string Text, List<int> Questions);

    // Dosyadaki biçim: { "label": "A", "text": "...", "answers": [ { "q": [3], "s": "cevabın geçtiği cümle" } ] }
    // "s" yoksa cevap paragrafın tamamıdır. Çözme ekranı bu alanı hiç okumaz (bkz. ParagraphVm).
    public record MarkedParagraphDto(string? Label, string Text, List<AnswerMarkDto>? Answers);
    public record AnswerMarkDto(List<int> Q, string? S);
}
