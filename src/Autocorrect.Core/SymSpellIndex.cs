namespace Autocorrect.Core;

public readonly record struct SymSpellCandidate(string Term, int Distance, long Frequency);

public sealed class SymSpellIndex
{
    private readonly Dictionary<string, long> _words = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _deletes = new(StringComparer.Ordinal);
    private readonly int _maxEditDistance;

    public long MaxFrequency { get; private set; } = 1;
    public int WordCount => _words.Count;
    public IEnumerable<KeyValuePair<string, long>> Words => _words;

    public SymSpellIndex(int maxEditDistance = 2)
    {
        _maxEditDistance = maxEditDistance;
    }

    public void LoadFrequencyFile(string path, HashSet<string>? singleCharAllowList = null, int maxWords = 50000, bool keepTail = false)
    {
        if (!File.Exists(path))
            return;

        int loaded = 0;
        foreach (var line in File.ReadLines(path))
        {
            if (!keepTail && loaded >= maxWords)
                break;

            var span = line.AsSpan().Trim();
            if (span.IsEmpty)
                continue;

            int sep = span.LastIndexOf(' ');
            if (sep <= 0)
                continue;

            var wordSpan = span[..sep].Trim();
            var freqSpan = span[(sep + 1)..].Trim();

            if (!long.TryParse(freqSpan, out long freq) || freq <= 0)
                continue;

            var word = wordSpan.ToString().ToLowerInvariant().Replace('\u2019', '\'');
            if (!IsValidDictionaryWord(word, singleCharAllowList))
                continue;

            if (_words.TryGetValue(word, out long existing))
            {
                if (freq > existing)
                    _words[word] = freq;
                continue;
            }

            _words[word] = freq;
            if (freq > MaxFrequency)
                MaxFrequency = freq;
            loaded++;

            // Distanza 2 solo per le prime 2.500 parole per ridurre drasticamente la RAM
            int indexDepth = loaded <= 2500 ? _maxEditDistance : 1;
            if (loaded <= maxWords && word.Length <= 32)
                IndexDeletes(word, indexDepth);
        }

        _words.TrimExcess();
        _deletes.TrimExcess();
    }

    public void AddWord(string word, long frequency = 1000)
    {
        var lower = word.Trim().ToLowerInvariant();
        if (lower.Length < 2)
            return;

        if (!_words.ContainsKey(lower))
        {
            _words[lower] = frequency;
            IndexDeletes(lower, 1);
        }
    }

    public bool Contains(string word) => _words.ContainsKey(word.ToLowerInvariant());

    public bool TryGetFrequency(string word, out long freq) => _words.TryGetValue(word.ToLowerInvariant(), out freq);

    public List<SymSpellCandidate> Lookup(string input, int maxDistance = 2)
    {
        var results = new List<SymSpellCandidate>();
        if (string.IsNullOrEmpty(input))
            return results;

        if (_words.TryGetValue(input, out long exactFreq))
        {
            results.Add(new SymSpellCandidate(input, 0, exactFreq));
            return results;
        }

        int effectiveMaxDist = Math.Min(maxDistance, _maxEditDistance);
        var consideredDeletes = new HashSet<string>(StringComparer.Ordinal);
        var consideredSuggestions = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<(string text, int dist)>();

        queue.Enqueue((input, 0));
        consideredDeletes.Add(input);

        while (queue.Count > 0)
        {
            var (curr, dist) = queue.Dequeue();

            if (_deletes.TryGetValue(curr, out var targets))
            {
                foreach (var suggestion in targets)
                {
                    if (!consideredSuggestions.Add(suggestion))
                        continue;

                    if (Math.Abs(suggestion.Length - input.Length) > effectiveMaxDist)
                        continue;

                    int d = DamerauLevenshteinDistance(input, suggestion, effectiveMaxDist);
                    if (d <= effectiveMaxDist)
                    {
                        results.Add(new SymSpellCandidate(suggestion, d, _words[suggestion]));
                    }
                }
            }

            if (dist < effectiveMaxDist && curr.Length > 1)
            {
                for (int i = 0; i < curr.Length; i++)
                {
                    var del = curr.Remove(i, 1);
                    if (consideredDeletes.Add(del))
                    {
                        queue.Enqueue((del, dist + 1));
                    }
                }
            }
        }

        results.Sort((a, b) =>
        {
            int cmp = a.Distance.CompareTo(b.Distance);
            return cmp != 0 ? cmp : b.Frequency.CompareTo(a.Frequency);
        });

        return results;
    }

    private void IndexDeletes(string word, int maxDist)
    {
        var deletes = new HashSet<string>(StringComparer.Ordinal);
        GenerateDeletes(word, 0, maxDist, deletes);
        foreach (var del in deletes)
        {
            if (!_deletes.TryGetValue(del, out var list))
            {
                list = [];
                _deletes[del] = list;
            }
            list.Add(word);
        }
    }

    private static void GenerateDeletes(string word, int depth, int maxDist, HashSet<string> deletes)
    {
        if (depth >= maxDist || word.Length <= 1)
            return;

        for (int i = 0; i < word.Length; i++)
        {
            var del = word.Remove(i, 1);
            if (deletes.Add(del))
            {
                GenerateDeletes(del, depth + 1, maxDist, deletes);
            }
        }
    }

    private static bool IsValidDictionaryWord(string word, HashSet<string>? singleCharAllowList)
    {
        if (word.Length == 0)
            return false;

        if (word.Length == 1)
            return singleCharAllowList is not null && singleCharAllowList.Contains(word);

        for (int i = 0; i < word.Length; i++)
        {
            char c = word[i];
            if (!char.IsLetter(c) && !(c == '\'' && i > 0 && i < word.Length - 1))
                return false;
        }
        return true;
    }

    public static int DamerauLevenshteinDistance(string s, string t, int maxDistance)
    {
        int n = s.Length;
        int m = t.Length;
        if (Math.Abs(n - m) > maxDistance)
            return maxDistance + 1;

        Span<int> previous = m <= 64 ? stackalloc int[m + 1] : new int[m + 1];
        Span<int> current = m <= 64 ? stackalloc int[m + 1] : new int[m + 1];
        Span<int> twoBack = m <= 64 ? stackalloc int[m + 1] : new int[m + 1];
        for (int j = 0; j <= m; j++) previous[j] = j;
        for (int i = 1; i <= n; i++)
        {
            current[0] = i;
            for (int j = 1; j <= m; j++)
            {
                int cost = s[i - 1] == t[j - 1] ? 0 : 1;
                int value = Math.Min(Math.Min(previous[j], current[j - 1]) + 1, previous[j - 1] + cost);
                if (i > 1 && j > 1 && s[i - 1] == t[j - 2] && s[i - 2] == t[j - 1])
                    value = Math.Min(value, twoBack[j - 2] + 1);
                current[j] = value;
            }
            var reuse = twoBack;
            twoBack = previous;
            previous = current;
            current = reuse;
        }
        return previous[m];
    }
}
