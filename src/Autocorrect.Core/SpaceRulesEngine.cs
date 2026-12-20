namespace Autocorrect.Core;

public static class SpaceRulesEngine
{
    private static readonly HashSet<string> FileExtensionsAndTlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "it", "com", "org", "net", "io", "dev", "app", "ai", "eu", "uk", "de", "fr",
        "exe", "dll", "cs", "json", "xml", "md", "txt", "png", "jpg", "jpeg", "gif",
        "pdf", "zip", "html", "css", "js", "ts", "py", "rs", "xaml", "csproj", "sln"
    };

    private static readonly HashSet<string> ItalianElisionPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "l'", "un'", "dell'", "all'", "nell'", "sull'", "dall'", "quell'", "quest'", "c'", "d'", "n'", "s'", "m'", "t'", "v'"
    };

    public static bool IsItalianElisionPrefix(string token) =>
        ItalianElisionPrefixes.Contains(token);

    public static bool TryFixMissingSpaceAfterPunctuation(string token, out string corrected)
    {
        corrected = token;
        if (string.IsNullOrWhiteSpace(token) || token.Length < 3)
            return false;

        if (TokenFilter.LooksLikeUrlOrPathPrefix(token)
            || token.Contains('@')
            || token.Contains('/')
            || token.Contains('\\')
            || token.Contains('_')
            || token.Any(char.IsDigit))
        {
            return false;
        }

        // Cerca punteggiatura (, ; ! ? .) esattamente tra due porzioni alfabetiche
        for (int i = 1; i < token.Length - 1; i++)
        {
            char c = token[i];
            if (c is not (',' or ';' or '!' or '?' or '.'))
                continue;

            string left = token[..i];
            string right = token[(i + 1)..];

            if (!left.All(char.IsLetter) || !right.All(char.IsLetter))
                return false;

            if (c == '.' && (FileExtensionsAndTlds.Contains(right) || left.Length <= 2 || right.Length <= 2))
                return false;

            corrected = $"{left}{c} {right}";
            return true;
        }

        return false;
    }
}
