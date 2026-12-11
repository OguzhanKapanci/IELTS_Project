namespace IELTS_Project.Services
{
    // Sayıdan sonra gelen Türkçe hal ekini başka bir sayıya uydurur: "Test 11'i" → "Test 3'ü", "Test 10'a" → "Test 2'ye".
    // Ek, sayının okunuşundaki son sese göre seçilir (bir, iki, üç, dört, beş, altı, yedi, sekiz, dokuz, on, yirmi, otuz…).
    public static class TurkishSuffix
    {
        private enum Case { Accusative, Dative, Locative, LocativeKi, Ablative, Genitive }

        // Eski ekin hangi hal eki olduğunu bulur; tanınmayan ek (ör. "lik") olduğu gibi bırakılır
        private static Case? Classify(string suffix) => suffix.ToLowerInvariant() switch
        {
            "i" or "ı" or "u" or "ü" or "yi" or "yı" or "yu" or "yü" => Case.Accusative,
            "e" or "a" or "ye" or "ya" => Case.Dative,
            "de" or "da" or "te" or "ta" => Case.Locative,
            "deki" or "daki" or "teki" or "taki" => Case.LocativeKi,
            "den" or "dan" or "ten" or "tan" => Case.Ablative,
            "in" or "ın" or "un" or "ün" or "nin" or "nın" or "nun" or "nün" => Case.Genitive,
            _ => null
        };

        // Sayının okunuşunun son kelimesi
        private static string LastWord(int n)
        {
            if (n % 10 != 0)
                return new[] { "", "bir", "iki", "üç", "dört", "beş", "altı", "yedi", "sekiz", "dokuz" }[n % 10];
            return (n % 100) switch
            {
                10 => "on", 20 => "yirmi", 30 => "otuz", 40 => "kırk", 50 => "elli",
                60 => "altmış", 70 => "yetmiş", 80 => "seksen", 90 => "doksan",
                _ => n % 1000 == 0 ? "bin" : "yüz"
            };
        }

        public static string? Retarget(string oldSuffix, int number)
        {
            if (number <= 0 || number == int.MaxValue) return oldSuffix;
            var kind = Classify(oldSuffix);
            if (kind == null) return oldSuffix;

            var word = LastWord(number);
            var lastVowel = word.Last(c => "aeıioöuü".Contains(c));
            var endsWithVowel = "aeıioöuü".Contains(word[^1]);
            var hardConsonant = "çfhkpsşt".Contains(word[^1]);

            // Büyük ünlü uyumu (i/ı/u/ü) ve küçük ünlü uyumu (e/a)
            var high = lastVowel switch { 'e' or 'i' => 'i', 'a' or 'ı' => 'ı', 'o' or 'u' => 'u', _ => 'ü' };
            var low = "eiöü".Contains(lastVowel) ? 'e' : 'a';

            return kind switch
            {
                Case.Accusative => (endsWithVowel ? "y" : "") + high,
                Case.Dative => (endsWithVowel ? "y" : "") + low,
                Case.Locative => (hardConsonant ? "t" : "d") + low.ToString(),
                Case.LocativeKi => (hardConsonant ? "t" : "d") + low.ToString() + "ki",
                Case.Ablative => (hardConsonant ? "t" : "d") + low.ToString() + "n",
                Case.Genitive => (endsWithVowel ? "n" : "") + high + "n",
                _ => oldSuffix
            };
        }
    }
}
