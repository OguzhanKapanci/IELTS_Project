using System.Text.Json;
using IELTS_Project.Data;
using IELTS_Project.Models;
using Microsoft.EntityFrameworkCore;

namespace IELTS_Project.Services
{
    // JSON dosyalarındaki şema
    public record ImportFileDto(TestDto Test, PassageDto Passage, List<GroupDto> QuestionGroups);
    public record TestDto(string Title, string? Skill, string? Module, int TotalMinutes, int TotalQuestions);
    public record PassageDto(int Order, string Title, int EstimatedMinutes, bool IsApproved, JsonElement Paragraphs, string? AudioPath);
    public record GroupDto(int Order, string Type, int StartNumber, int EndNumber, string Instructions,
                           List<string>? Options, int? WordLimit, List<QuestionDto> Questions);
    public record QuestionDto(int Number, string Text, string Answer, List<string>? AcceptedAnswers);

    public class ExamImportService
    {
        private readonly AppDbContext _db;
        private readonly ILogger<ExamImportService> _logger;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public ExamImportService(AppDbContext db, ILogger<ExamImportService> logger)
        {
            _db = db;
            _logger = logger;
        }

        // Klasördeki tüm .json dosyalarını içe aktarır. Daha önce aktarılanları atlar.
        public async Task ImportFolderAsync(string folder)
        {
            if (!Directory.Exists(folder))
            {
                _logger.LogWarning("SeedData klasörü bulunamadı: {Folder}", folder);
                return;
            }

            foreach (var file in Directory.GetFiles(folder, "*.json").OrderBy(f => f))
            {
                try
                {
                    var imported = await ImportFileAsync(file);
                    _logger.LogInformation("{File}: {Result}", Path.GetFileName(file),
                        imported ? "içe aktarıldı" : "zaten var, atlandı");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "{File} içe aktarılamadı", Path.GetFileName(file));
                }
            }
        }

        // true: yeni eklendi, false: zaten vardı
        public async Task<bool> ImportFileAsync(string path)
        {
            var json = await File.ReadAllTextAsync(path);
            var dto = JsonSerializer.Deserialize<ImportFileDto>(json, JsonOptions)
                      ?? throw new InvalidDataException("JSON okunamadı.");

            Validate(dto);

            var test = await _db.ExamTests
                .Include(t => t.Passages)
                .FirstOrDefaultAsync(t => t.Title == dto.Test.Title);

            if (test == null)
            {
                test = new ExamTest
                {
                    Title = dto.Test.Title,
                    Skill = Enum.TryParse<ExamSkill>(dto.Test.Skill, true, out var skill) ? skill : ExamSkill.Reading,
                    Module = dto.Test.Module ?? "Academic",
                    TotalMinutes = dto.Test.TotalMinutes,
                    TotalQuestions = dto.Test.TotalQuestions
                };
                _db.ExamTests.Add(test);
            }

            if (test.Passages.Any(p => p.Order == dto.Passage.Order))
                return false;

            var passage = new ExamPassage
            {
                Order = dto.Passage.Order,
                Title = dto.Passage.Title,
                EstimatedMinutes = dto.Passage.EstimatedMinutes,
                IsApproved = dto.Passage.IsApproved,
                AudioPath = dto.Passage.AudioPath,
                ContentJson = dto.Passage.Paragraphs.GetRawText()
            };

            foreach (var g in dto.QuestionGroups.OrderBy(g => g.Order))
            {
                TryParseType(g.Type, out var type);

                var group = new QuestionGroup
                {
                    Order = g.Order,
                    Type = type,
                    StartNumber = g.StartNumber,
                    EndNumber = g.EndNumber,
                    Instructions = g.Instructions,
                    WordLimit = g.WordLimit,
                    OptionsJson = g.Options == null ? null : JsonSerializer.Serialize(g.Options)
                };

                foreach (var q in g.Questions)
                {
                    group.Questions.Add(new Question
                    {
                        Number = q.Number,
                        Text = q.Text,
                        Answer = q.Answer,
                        AcceptedAnswersJson = JsonSerializer.Serialize(q.AcceptedAnswers ?? new List<string> { q.Answer })
                    });
                }

                passage.QuestionGroups.Add(group);
            }

            test.Passages.Add(passage);
            await _db.SaveChangesAsync();
            return true;
        }

        // Hatalı JSON'u veritabanına girmeden yakalar
        private static void Validate(ImportFileDto dto)
        {
            foreach (var g in dto.QuestionGroups)
            {
                if (!TryParseType(g.Type, out _))
                    throw new InvalidDataException($"Grup {g.Order}: bilinmeyen soru tipi '{g.Type}'.");

                var expected = g.EndNumber - g.StartNumber + 1;
                if (g.Questions.Count != expected)
                    throw new InvalidDataException(
                        $"Grup {g.Order}: {expected} soru bekleniyordu, {g.Questions.Count} bulundu.");

                foreach (var q in g.Questions)
                {
                    if (q.Number < g.StartNumber || q.Number > g.EndNumber)
                        throw new InvalidDataException($"Soru {q.Number}, grup aralığının ({g.StartNumber}-{g.EndNumber}) dışında.");

                    if (g.Options is { Count: > 0 } &&
                        !g.Options.Contains(q.Answer, StringComparer.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Soru {q.Number}: cevap '{q.Answer}' seçenekler arasında yok.");
                }
            }

            var numbers = dto.QuestionGroups.SelectMany(g => g.Questions.Select(q => q.Number)).ToList();
            if (numbers.Distinct().Count() != numbers.Count)
                throw new InvalidDataException("Aynı soru numarası birden fazla kez kullanılmış.");
        }

        // "TRUE_FALSE_NOT_GIVEN" -> QuestionType.TrueFalseNotGiven
        private static bool TryParseType(string value, out QuestionType type)
            => Enum.TryParse(value.Replace("_", ""), true, out type);
    }
}