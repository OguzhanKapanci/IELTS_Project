using IELTS_Project.Models;

namespace IELTS_Project.ViewModels
{
    // GET /Vocabulary  -> kelime defteri
    public class VocabularyIndexVm
    {
        public string Filter { get; set; } = "all";      // all | learning | learned
        public List<VocabularyEntryVm> Entries { get; set; } = new();

        public int Total { get; set; }
        public int Learned { get; set; }
        public int Due { get; set; }               // şimdi tekrar edilmesi gereken (anlamı olan) kelimeler
        public int MissingMeaning { get; set; }    // anlamı henüz getirilmemiş kelimeler
    }

    public record VocabularyEntryVm(
        int Id, string Term, string? Context, string? SourceTitle, ExamSkill? SourceSkill,
        string? Meaning, string? PartOfSpeech, string? Definition, string? Example,
        int Box, bool IsDue, DateTime CreatedAt,
        bool IsNew = false);   // hiç tekrar edilmemiş: ilk görüşte sorulmaz, anlamıyla gösterilir

    // GET /Vocabulary/Review  -> tekrar kartları
    public class VocabularyReviewVm
    {
        public List<VocabularyEntryVm> Cards { get; set; } = new();
        public int MissingMeaning { get; set; }
        public int Total { get; set; }
    }

    // Ana sayfa ve İlerlemem için kısa özet
    public record VocabularySummaryVm(int Total, int Due, int Learned);
}
