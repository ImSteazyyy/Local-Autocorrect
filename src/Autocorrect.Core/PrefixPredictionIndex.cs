namespace Autocorrect.Core;

public readonly record struct PredictionCandidate(string Word, long Score);

/// <summary>
/// Indice compatto per predizione per prefisso:
/// - prefissi di 2-3 caratteri indicizzati O(1) con top candidati;
/// - prefissi >= 4 caratteri risolti con ricerca binaria su array ordinato.
/// </summary>
public sealed class PrefixPredictionIndex
{
    private (string Word, long Frequency)[] _sortedWords = [];
    private readonly Dictionary<string, (string Word, long Frequency)[]> _shortPrefixes = new(StringComparer.Ordinal);

    public void Build(IEnumerable<KeyValuePair<string, long>> words)
    {
        var list = words
            .Where(kv => kv.Key.Length >= 3 && kv.Value >= 20)
            .Select(kv => (Word: kv.Key, Frequency: kv.Value))
            .OrderBy(x => x.Word, StringComparer.Ordinal)
            .ToArray();

        _sortedWords = list;
        _shortPrefixes.Clear();

        var buckets = new Dictionary<string, List<(string Word, long Frequency)>>(StringComparer.Ordinal);
        foreach (var item in list)
        {
            for (int len = 2; len <= 3 && len < item.Word.Length; len++)
            {
                var p = item.Word[..len];
                if (!buckets.TryGetValue(p, out var bucket))
                {
                    bucket = [];
                    buckets[p] = bucket;
                }
                bucket.Add(item);
            }
        }

        foreach (var kv in buckets)
        {
            kv.Value.Sort((a, b) => b.Frequency.CompareTo(a.Frequency));
            int take = Math.Min(8, kv.Value.Count);
            _shortPrefixes[kv.Key] = kv.Value.Take(take).ToArray();
        }
    }

    public List<PredictionCandidate> Predict(string prefixLower, int maxResults)
    {
        var results = new List<PredictionCandidate>(maxResults);
        if (prefixLower.Length < 2 || _sortedWords.Length == 0)
            return results;

        if (prefixLower.Length <= 3)
        {
            if (_shortPrefixes.TryGetValue(prefixLower, out var top))
            {
                foreach (var item in top)
                {
                    if (item.Word.Length > prefixLower.Length
                        && item.Word.StartsWith(prefixLower, StringComparison.Ordinal))
                    {
                        results.Add(new PredictionCandidate(item.Word, item.Frequency));
                        if (results.Count >= maxResults)
                            break;
                    }
                }
            }
            return results;
        }

        // Ricerca binaria per prefissi >= 4 caratteri
        int idx = LowerBound(_sortedWords, prefixLower);
        var matches = new List<(string Word, long Frequency)>();
        for (int i = idx; i < _sortedWords.Length && matches.Count < 512; i++)
        {
            var w = _sortedWords[i].Word;
            if (!w.StartsWith(prefixLower, StringComparison.Ordinal))
                break;

            if (w.Length > prefixLower.Length)
                matches.Add(_sortedWords[i]);
        }

        matches.Sort((a, b) => b.Frequency.CompareTo(a.Frequency));
        foreach (var m in matches.Take(maxResults))
        {
            results.Add(new PredictionCandidate(m.Word, m.Frequency));
        }

        return results;
    }

    private static int LowerBound((string Word, long Frequency)[] arr, string prefix)
    {
        int lo = 0, hi = arr.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (string.CompareOrdinal(arr[mid].Word, prefix) < 0)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }
}
