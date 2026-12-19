namespace IELTS_Project.Models
{
    // Kullanıcının bir pasaparola turundaki en iyi sonucu
    public class PasaparolaResult
    {
        public int Id { get; set; }

        public string UserId { get; set; } = string.Empty;
        public ApplicationUser User { get; set; } = null!;

        public int Round { get; set; }
        public int BestCorrect { get; set; }
        public int BestSeconds { get; set; }   // en iyi sonuçta harcanan süre
        public int Plays { get; set; }
        public DateTime LastPlayedAt { get; set; } = DateTime.UtcNow;
    }
}
