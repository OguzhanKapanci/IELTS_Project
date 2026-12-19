using IELTS_Project.Models;

namespace IELTS_Project.ViewModels
{
    // GET /Vocabulary  -> kelime defteri
    public class VocabularyIndexVm
    {
        public string Filter { get; set; } = "all";      // all | learning | learned

        // Üyelik planının günlük ekleme hakkı (null = sınırsız; AddLimit 0 = defter planda yok)
        public int? AddsToday { get; set; }
        public int? AddLimit { get; set; }
        public List<VocabularyEntryVm> Entries { get; set; } = new();

        public int Total { get; set; }
        public int Learned { get; set; }
        public int Due { get; set; }               // şimdi tekrar edilmesi gereken (anlamı olan) kelimeler
        public int MissingMeaning { get; set; }    // anlamı henüz getirilmemiş kelimeler
    }

    public record VocabularyEntryVm(
        int Id, string Term, string? Context, string? SourceTitle, ExamSkill? SourceSkill,
        string? Meaning, string? PartOfSpeech, string? Example, string? ExampleTr,
        int Box, bool IsDue, DateTime CreatedAt,
        bool IsNew = false);   // hiç tekrar edilmemiş: ilk görüşte sorulmaz, anlamıyla gösterilir

    // GET /Vocabulary/Review  -> tekrar kartları
    public class VocabularyReviewVm
    {
        public List<VocabularyEntryVm> Cards { get; set; } = new();
        public int MissingMeaning { get; set; }
        public int Total { get; set; }
    }

    // ---- Hazır kelime listeleri ----

    // Listedeki bir kelime. Correct: oyunda kaç kez doğru bilindi (WordGameService.RetireAfter'a ulaşınca öğrenildi);
    // IsFavorite: kullanıcı yıldızlamış; Source: hangi listeden (favoriler sayfasında gösterilir)
    public record WordRowVm(int Id, string Term, string Meaning, string? PartOfSpeech, string? Level, string? Synonyms,
        string? Example, string? ExampleTr, int Correct, bool IsFavorite, string? Source = null);

    // GET /Vocabulary/Favorites
    public class FavoritesPageVm
    {
        public List<WordRowVm> Items { get; set; } = new();
    }

    // GET /Vocabulary/Words?list=ielts&level=B2
    public class WordListPageVm
    {
        public string List { get; set; } = "ielts";        // ielts | oxford
        public string Level { get; set; } = "all";         // all | B1 | B2 | C1 | C2
        public List<WordRowVm> Items { get; set; } = new();
        public Dictionary<string, int> ListCounts { get; set; } = new();    // liste -> kelime sayısı
        public Dictionary<string, int> LevelCounts { get; set; } = new();   // seviye -> kelime sayısı (seçili listede)
        public int Learned { get; set; }                                    // seçili listede oyunda öğrenilen
    }

    // GET /Vocabulary/Topics
    public record TopicCardVm(string Name, string TurkishName, int Count, int Learned);

    // GET /Vocabulary/Topic?name=Travel%20%26%20Holidays
    public class TopicPageVm
    {
        public string Name { get; set; } = string.Empty;
        public string TurkishName { get; set; } = string.Empty;
        public List<WordRowVm> Items { get; set; } = new();
        public string? Previous { get; set; }
        public string? Next { get; set; }
    }

    // GET /Vocabulary/Game
    public class WordGameVm
    {
        public int Total { get; set; }        // oyunda yer alan tüm kelimeler
        public int Retired { get; set; }      // 3 kez bilinip oyundan çıkanlar
        public int InProgress { get; set; }   // en az bir kez bilinmiş, henüz çıkmamış
        public int RetireAfter { get; set; }
        public int Seconds { get; set; }
        public int PerRound { get; set; }
    }

    // Pasaparola: bir harfin sorusu.
    public record PasaparolaQuestion(string Letter, string Clue, string Answer, string[] Also);

    public record PasaparolaRoundVm(int Round, string Level, int Letters, PasaparolaResult? Best);

    public class PasaparolaGameVm
    {
        public int Round { get; set; }
        public int? NextRound { get; set; }
        public int Seconds { get; set; }
        public List<PasaparolaQuestion> Questions { get; set; } = new();
    }

    // Ana sayfa ve İlerlemem için kısa özet
    public record VocabularySummaryVm(int Total, int Due, int Learned);
}
