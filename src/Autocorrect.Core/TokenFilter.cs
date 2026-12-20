namespace Autocorrect.Core;

public static class TokenFilter
{
    private static readonly char[] ForbiddenChars = ['_', '/', '\\', '@', ':', '.', '=', '+', '*', '#', '$', '%', '&', '<', '>', '|', '~', '`'];

    public static bool IsEligible(string token, bool allowShortAllCaps = false)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length < 2)
            return false;

        // Eccezione: "e'" o "po'" o contrazioni con apostrofo finale/interno
        bool hasDigit = false;
        bool hasInternalUpper = false;
        bool hasLower = false;

        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            if (char.IsDigit(c))
            {
                hasDigit = true;
                break;
            }
            if (Array.IndexOf(ForbiddenChars, c) >= 0)
                return false;

            if (c == '-')
            {
                // Parole con trattino (es. Progetto-Esempio, foo-bar, flag CLI) non vanno corrette automaticamente
                return false;
            }

            if (char.IsLetter(c))
            {
                if (char.IsUpper(c) && i > 0)
                    hasInternalUpper = true;
                if (char.IsLower(c))
                    hasLower = true;
            }
            else if (c != '\'' && c != '\u2019')
            {
                return false;
            }
        }

        if (hasDigit)
            return false;

        // camelCase, PascalCase, iPhone, eBay, GitHub: ha maiuscole interne e minuscole
        if (hasInternalUpper && hasLower)
            return false;

        // Acronimi brevi tutto maiuscolo (<= 4 lettere) non si toccano (es. API, CPU, URL, RAM)
        if (!allowShortAllCaps && !hasLower && token.Length <= 4)
            return false;

        // Apostrofo singolo o doppio senza lettere
        if (!token.Any(char.IsLetter))
            return false;

        return true;
    }

    public static bool LooksLikeUrlOrPathPrefix(string buffer)
    {
        if (string.IsNullOrEmpty(buffer))
            return false;

        var lower = buffer.ToLowerInvariant();
        return lower.Contains("http://")
            || lower.Contains("https://")
            || lower.Contains("www.")
            || lower.Contains(":\\")
            || lower.StartsWith("./", StringComparison.Ordinal)
            || lower.StartsWith("../", StringComparison.Ordinal);
    }

    public static string ApplyCasing(string original, string corrected)
    {
        if (string.IsNullOrEmpty(original) || string.IsNullOrEmpty(corrected))
            return corrected;

        // Preserva "I'm", "I've", ecc. se già maiuscolo specifico nella tabella
        if (corrected.Length >= 2 && corrected[0] == 'I' && corrected[1] == '\'' && original.All(char.IsLower))
            return corrected;

        bool allUpper = original.Where(char.IsLetter).All(char.IsUpper);
        if (allUpper)
            return corrected.ToUpperInvariant();

        bool firstUpper = char.IsUpper(original[0]) && original.Skip(1).Where(char.IsLetter).All(char.IsLower);
        if (firstUpper)
            return char.ToUpperInvariant(corrected[0]) + corrected[1..];

        return corrected;
    }
}
