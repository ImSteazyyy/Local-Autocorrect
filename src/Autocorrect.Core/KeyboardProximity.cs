namespace Autocorrect.Core;

public static class KeyboardProximity
{
    private static readonly Dictionary<char, string> AdjacentKeys = new()
    {
        ['q'] = "wa",
        ['w'] = "qeasd",
        ['e'] = "wrsdf",
        ['r'] = "etdfg",
        ['t'] = "ryfgh",
        ['y'] = "tughj",
        ['u'] = "yihjk",
        ['i'] = "uojkl",
        ['o'] = "ipklò",
        ['p'] = "olòà",
        ['a'] = "qwszx",
        ['s'] = "qweadzxc",
        ['d'] = "wersfxcv",
        ['f'] = "ertdgcvb",
        ['g'] = "rtyfhvbn",
        ['h'] = "tyugjbnm",
        ['j'] = "yuihknm",
        ['k'] = "uiojlm",
        ['l'] = "iopkò",
        ['z'] = "asx",
        ['x'] = "zsdc",
        ['c'] = "xdfv",
        ['v'] = "cfgb",
        ['b'] = "vghn",
        ['n'] = "bhjm",
        ['m'] = "njk",
        ['à'] = "pòù",
        ['è'] = "pò+",
        ['é'] = "pò+",
        ['ì'] = "o0'",
        ['ò'] = "lpàè",
        ['ù'] = "à"
    };

    public static bool AreAdjacent(char a, char b)
    {
        a = char.ToLowerInvariant(a);
        b = char.ToLowerInvariant(b);
        if (a == b) return true;
        return AdjacentKeys.TryGetValue(a, out var adj) && adj.Contains(b);
    }

    public static bool IsAccentVariant(char a, char b)
    {
        return StripAccent(a) == StripAccent(b);
    }

    public static char StripAccent(char c) => char.ToLowerInvariant(c) switch
    {
        'à' or 'á' or 'â' or 'ä' => 'a',
        'è' or 'é' or 'ê' or 'ë' => 'e',
        'ì' or 'í' or 'î' or 'ï' => 'i',
        'ò' or 'ó' or 'ô' or 'ö' => 'o',
        'ù' or 'ú' or 'û' or 'ü' => 'u',
        'ç' => 'c',
        'ñ' => 'n',
        'ÿ' => 'y',
        _ => char.ToLowerInvariant(c)
    };

    /// <summary>
    /// Valuta se la modifica a distanza 1 è tipica di errore di battitura (trasposizione, doppia, tasto vicino, accento).
    /// </summary>
    public static bool IsPlausibleTypo(string source, string target)
    {
        if (source.Length == target.Length)
        {
            int diffs = 0;
            int firstDiff = -1;
            int secondDiff = -1;
            for (int i = 0; i < source.Length; i++)
            {
                if (source[i] != target[i])
                {
                    diffs++;
                    if (firstDiff < 0) firstDiff = i;
                    else secondDiff = i;
                }
            }

            // Trasposizione adiacente
            if (diffs == 2 && secondDiff == firstDiff + 1
                && source[firstDiff] == target[secondDiff]
                && source[secondDiff] == target[firstDiff])
            {
                return true;
            }

            // Singola sostituzione: tasto vicino o variante accentata
            if (diffs == 1)
            {
                char s = source[firstDiff];
                char t = target[firstDiff];
                return AreAdjacent(s, t) || IsAccentVariant(s, t);
            }

            return false;
        }

        // Inserimento o cancellazione di 1 carattere (inclusa doppia mancante o extra)
        if (Math.Abs(source.Length - target.Length) == 1)
            return true;

        return false;
    }
}
