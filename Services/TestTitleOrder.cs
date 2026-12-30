using System.Text.RegularExpressions;

namespace IELTS_Project.Services
{
    // Test listelerini başlığın sonundaki numaraya göre sıralar.
    // Alfabetik sıralama "Test 10"u "Test 2"den önce gösterir; burada 1, 2, … 10 sırası korunur.
    public static class TestTitleOrder
    {
        private static readonly Regex TrailingNumber = new(@"(\d+)\s*$", RegexOptions.Compiled);

        public static int Number(string title)
        {
            var m = TrailingNumber.Match(title);
            return m.Success ? int.Parse(m.Groups[1].Value) : int.MaxValue;
        }

        // "Academic Reading Practice Test 4" -> "Test 4"
        public static string ShortName(string title) => Number(title) is var n && n != int.MaxValue ? $"Test {n}" : title;

        public static List<T> ByTestNumber<T>(this IEnumerable<T> items, Func<T, string> title) =>
            items.OrderBy(x => Number(title(x))).ThenBy(title).ToList();
    }
}
