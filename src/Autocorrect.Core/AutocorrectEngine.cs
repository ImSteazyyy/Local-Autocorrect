namespace Autocorrect.Core;

public sealed class AutocorrectEngine
{
    private static readonly HashSet<string> ItalianSingleChars = ["a", "e", "è", "i", "o", "u"];
    private static readonly HashSet<string> EnglishSingleChars = ["a", "i"];

    // Solo errori ad altissima sicurezza che NON collidono con parole valide IT/EN
    private static readonly Dictionary<string, string> ItalianRules = new(StringComparer.OrdinalIgnoreCase)
    {
        // Accenti e apostrofi italiani
        ["perche"] = "perché",
        ["poiche"] = "poiché",
        ["affinche"] = "affinché",
        ["benche"] = "benché",
        ["giacche"] = "giacché",
        ["finche"] = "finché",
        ["piu"] = "più",
        ["cioe"] = "cioè",
        ["puo"] = "può",
        ["gia"] = "già",
        ["cosi"] = "così",
        ["pero"] = "però",
        ["percio"] = "perciò",
        ["lunedi"] = "lunedì",
        ["martedi"] = "martedì",
        ["mercoledi"] = "mercoledì",
        ["giovedi"] = "giovedì",
        ["venerdi"] = "venerdì",
        ["universita"] = "università",
        ["citta"] = "città",
        ["qualita"] = "qualità",
        ["quantita"] = "quantità",
        ["verita"] = "verità",
        ["realta"] = "realtà",
        ["liberta"] = "libertà",
        ["felicita"] = "felicità",
        ["difficolta"] = "difficoltà",
        ["possibilita"] = "possibilità",
        ["velocita"] = "velocità",
        ["capacita"] = "capacità",
        ["comunita"] = "comunità",
        ["societa"] = "società",
        ["attivita"] = "attività",
        ["proprieta"] = "proprietà",
        ["necessita"] = "necessità",
        ["novita"] = "novità",
        ["opportunita"] = "opportunità",
        ["responsabilita"] = "responsabilità",
        ["e'"] = "è",
        ["c'e'"] = "c'è",
        ["com'e'"] = "com'è",
        ["dov'e'"] = "dov'è",
        ["cos'e'"] = "cos'è",
        ["pultroppo"] = "purtroppo",
        ["propio"] = "proprio",
        ["daccordo"] = "d'accordo",
        ["qual'e"] = "qual è",
        ["qual'è"] = "qual è",
        ["allimprovviso"] = "all'improvviso",
        ["unaltro"] = "un altro",
        ["unaltra"] = "un'altra"
    };

    private static readonly Dictionary<string, string> EnglishRules = new(StringComparer.OrdinalIgnoreCase)
    {
        // Contrazioni e refusi inglesi comuni
        ["dont"] = "don't",
        ["wont"] = "won't",
        ["didnt"] = "didn't",
        ["doesnt"] = "doesn't",
        ["isnt"] = "isn't",
        ["arent"] = "aren't",
        ["wasnt"] = "wasn't",
        ["werent"] = "weren't",
        ["havent"] = "haven't",
        ["hasnt"] = "hasn't",
        ["wouldnt"] = "wouldn't",
        ["couldnt"] = "couldn't",
        ["shouldnt"] = "shouldn't",
        ["thats"] = "that's",
        ["whats"] = "what's",
        ["theyre"] = "they're",
        ["youre"] = "you're",
        ["youve"] = "you've",
        ["youll"] = "you'll",
        ["im"] = "I'm",
        ["ive"] = "I've",
        ["teh"] = "the",
        ["recieve"] = "receive",
        ["seperate"] = "separate",
        ["occured"] = "occurred",
        ["definately"] = "definitely",
        ["accomodate"] = "accommodate"
    };

    private static readonly Dictionary<string, string[]> NextWordBigramsIt = new(StringComparer.OrdinalIgnoreCase)
    {
        ["buon"] = ["giorno", "pomeriggio", "lavoro"],
        ["buona"] = ["giornata", "serata", "notte"],
        ["grazie"] = ["mille", "per", "di"],
        ["come"] = ["stai", "va", "mai"],
        ["per"] = ["favore", "ora", "esempio"],
        ["ci"] = ["vediamo", "sono", "vuole"],
        ["tutto"] = ["bene", "ok", "chiaro"],
        ["fammi"] = ["sapere", "vedere"],
        ["a"] = ["presto", "dopo", "domani"]
    };

    private static readonly Dictionary<string, string[]> NextWordBigramsEn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["thank"] = ["you"],
        ["thanks"] = ["for", "again"],
        ["good"] = ["morning", "luck", "idea"],
        ["see"] = ["you"],
        ["how"] = ["are", "to", "much"],
        ["please"] = ["let", "check", "note"],
        ["let"] = ["me", "us", "know"],
        ["looks"] = ["good", "great"]
    };

    private readonly SymSpellIndex _itIndex = new(2);
    private readonly SymSpellIndex _enIndex = new(2);
    private readonly PrefixPredictionIndex _itPredict = new();
    private readonly PrefixPredictionIndex _enPredict = new();
    private readonly AppConfig _config;
    private readonly LexicalFormIndex _itForms;
    private readonly LexicalFormIndex _enForms;
    private readonly Lazy<WritingLexicon> _french;
    private readonly Lazy<WritingLexicon> _spanish;

    private sealed class WritingLexicon(string code, string directory)
    {
        public string Code { get; } = code;
        public SymSpellIndex Frequency { get; } = LoadFrequency(directory, code);
        public LexicalFormIndex Forms { get; } = LexicalFormIndex.Load(Path.Combine(directory, "hunspell", code + ".lex.gz"));
        private int? _coverage;
        public int Coverage => _coverage ??= Forms.CountWith(Frequency);
        private Dictionary<string, string>? _accentVariants;
        private PrefixPredictionIndex? _prefix;
        public PrefixPredictionIndex Prefix
        {
            get
            {
                if (_prefix is null)
                {
                    _prefix = new PrefixPredictionIndex();
                    _prefix.Build(Frequency.Words);
                }
                return _prefix;
            }
        }

        public bool Contains(string word) => Frequency.Contains(word) || Forms.Contains(word);

        public string? RestoreAccents(string word)
        {
            if (_accentVariants is null)
            {
                _accentVariants = new Dictionary<string, string>(StringComparer.Ordinal);
                var grouped = Frequency.Words
                    .Where(entry => entry.Value >= 100 && Forms.Contains(entry.Key))
                    .Select(entry => (entry.Key, entry.Value, Folded: new string(entry.Key.Select(KeyboardProximity.StripAccent).ToArray())))
                    .Where(entry => entry.Key != entry.Folded)
                    .GroupBy(entry => entry.Folded);
                foreach (var group in grouped)
                {
                    var best = group.OrderByDescending(entry => entry.Value).Take(2).ToArray();
                    if ((best.Length == 1 || best[0].Value >= 5d * best[1].Value)
                        && (!Frequency.TryGetFrequency(group.Key, out long frequency) || best[0].Value >= 5d * frequency))
                        _accentVariants.Add(group.Key, best[0].Key);
                }
            }

            return _accentVariants.GetValueOrDefault(word);
        }

        private static SymSpellIndex LoadFrequency(string directory, string code)
        {
            var index = new SymSpellIndex(2);
            index.LoadFrequencyFile(Path.Combine(directory, code + "_50k.txt"), maxWords: 24000, keepTail: true);
            return index;
        }
    }

    private WritingLexicon? OptionalLexicon(LanguageMode mode) => mode switch
    {
        LanguageMode.FrenchOnly => _french.Value,
        LanguageMode.SpanishOnly => _spanish.Value,
        _ => null
    };

    public void PrepareWritingLanguage(LanguageMode mode)
    {
        if (OptionalLexicon(mode) is not { } lexicon) return;
        _ = lexicon.Prefix;
        _ = lexicon.RestoreAccents("");
    }

    public int GetAdditionalCoverage(LanguageMode mode) =>
        OptionalLexicon(mode) is { } lexicon ? lexicon.Coverage : 0;
    private int? _italianCoverageCount;
    private int? _englishCoverageCount;
    private readonly LocalLanguageContext _context = new();
    private readonly Queue<string> _recentLangs = new(4);
    private readonly HashSet<string> _ignoreSet = new(StringComparer.OrdinalIgnoreCase);

    public int ItalianWordCount => _itIndex.WordCount;
    public int EnglishWordCount => _enIndex.WordCount;
    public int ItalianCoverageCount => _italianCoverageCount ??= _itForms.CountWith(_itIndex);
    public int EnglishCoverageCount => _englishCoverageCount ??= _enForms.CountWith(_enIndex);

    public AutocorrectEngine(AppConfig config, string dictionariesDir)
    {
        _config = config;
        _french = new Lazy<WritingLexicon>(() => new WritingLexicon("fr", dictionariesDir));
        _spanish = new Lazy<WritingLexicon>(() => new WritingLexicon("es", dictionariesDir));
        RebuildIgnoreSet();

        var itPath = Path.Combine(dictionariesDir, "it_50k.txt");
        var enPath = Path.Combine(dictionariesDir, "en_50k.txt");

        _itIndex.LoadFrequencyFile(itPath, ItalianSingleChars, 55000, keepTail: true);
        _enIndex.LoadFrequencyFile(enPath, EnglishSingleChars, 45000, keepTail: true);

        foreach (var word in LocalLanguageContext.ItalianForms) _itIndex.AddWord(word, 120);
        foreach (var word in LocalLanguageContext.EnglishForms) _enIndex.AddWord(word, 120);

        _itForms = LexicalFormIndex.Load(Path.Combine(dictionariesDir, "hunspell", "it_IT.lex.gz"));
        _enForms = LexicalFormIndex.Load(Path.Combine(dictionariesDir, "hunspell", "en_US.lex.gz"));
        _itPredict.Build(_itIndex.Words);
        _enPredict.Build(_enIndex.Words);

        PrepareWritingLanguage(config.LanguageMode);

        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    public void RebuildIgnoreSet()
    {
        _ignoreSet.Clear();
        foreach (var entry in _config.PersonalIgnoreWords)
        {
            var trimmed = entry.Trim();
            if (trimmed.Length == 0) continue;
            _ignoreSet.Add(trimmed);

            // Aggiungi anche singoli token di nomi composti (es. "Femme Soule" -> "Femme", "Soule")
            foreach (var part in trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Length >= 3)
                    _ignoreSet.Add(part);
            }
        }
    }

    public void AddPersonalIgnoreWord(string word)
    {
        var clean = word.Trim();
        if (clean.Length == 0) return;

        if (!_config.PersonalIgnoreWords.Any(w => string.Equals(w, clean, StringComparison.OrdinalIgnoreCase)))
        {
            _config.PersonalIgnoreWords.Add(clean);
            RebuildIgnoreSet();
        }

        _config.PersonalWordWeights.TryGetValue(clean, out int wCount);
        _config.PersonalWordWeights[clean] = wCount + 1;
    }

    public string? EvaluateLanguagePresence(string lowerWord)
    {
        bool it = IsItalian(lowerWord);
        bool en = IsEnglish(lowerWord);
        if (it && !en) return "it";
        if (en && !it) return "en";
        return null;
    }

    public void RecordUndoneWord(string word)
    {
        var clean = word.Trim();
        if (clean.Length < 2) return;
        _config.PersonalWordWeights.TryGetValue(clean, out int wCount);
        _config.PersonalWordWeights[clean] = wCount + 1;
    }

    public bool RecordCorrectionFeedback(string word, bool accepted)
    {
        if (!_config.LearnFromCorrections || word.Length is < 2 or > 32 ||
            !TokenFilter.IsEligible(word) || !word.Any(char.IsLower))
            return false;
        string token = Normalize(word);
        if (accepted && !IsKnown(token)) return false;
        _config.CorrectionVotes.TryGetValue(token, out int current);
        int score = Math.Clamp(current, -6, 6);
        int updated = Math.Clamp(score + (accepted ? 1 : -2), -6, 6);
        if (current == updated || (current == 0 && _config.CorrectionVotes.Count >= 1000)) return false;
        if (updated == 0) _config.CorrectionVotes.Remove(token);
        else _config.CorrectionVotes[token] = updated;
        return true;
    }

    public void ClearSessionLearning() => _context.Clear();

    public void ObserveCompletedWord(string? previous, string word)
    {
        if (!_config.LearnFromCorrections || string.IsNullOrEmpty(previous) ||
            !TokenFilter.IsEligible(previous) || !TokenFilter.IsEligible(word))
            return;
        string left = Normalize(previous), right = Normalize(word);
        if (IsKnown(left) && IsKnown(right)) _context.Observe(left, right);
    }

    private bool IsKnown(string word) =>
        (OptionalLexicon(_config.LanguageMode) is { } active ? active.Contains(word) : IsItalian(word) || IsEnglish(word))
        || LocalLanguageContext.ProtectedVocabulary.Contains(word);

    private bool IsItalian(string word) => _itIndex.Contains(word) || _itForms.Contains(word);
    private bool IsEnglish(string word) => _enIndex.Contains(word) || _enForms.Contains(word);

    private int Vote(string word) =>
        _config.LearnFromCorrections && _config.CorrectionVotes.TryGetValue(word, out int vote) ? Math.Clamp(vote, -6, 6) : 0;

    private static string Normalize(string word) => word.ToLowerInvariant().Replace('\u2019', '\'');

    public IReadOnlyList<string> Predict(string prefix, string? previous = null)
    {
        if (!_config.Enabled || !_config.PredictionEnabled || string.IsNullOrWhiteSpace(prefix) || prefix.Length < 2)
            return [];

        if (!TokenFilter.IsEligible(prefix, allowShortAllCaps: true))
            return [];

        int max = Math.Clamp(_config.PredictionMaxSuggestions, 1, 3);
        var lower = Normalize(prefix);
        previous = previous is null ? null : Normalize(previous);
        var merged = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        // 1. Priorità massima a parole del dizionario personale / parole annullate che iniziano con il prefisso esatto
        foreach (var entry in _ignoreSet)
        {
            if (entry.Length > prefix.Length && entry.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                _config.PersonalWordWeights.TryGetValue(entry, out int weight);
                merged[entry] = 1000.0 + weight * 10.0;
            }
        }

        // 2. Candidati dai dizionari IT/EN con frequenze normalizzate e forte priorità al contesto lingua
        bool checkIt = _config.LanguageMode is LanguageMode.AutoItEn or LanguageMode.ItalianOnly;
        bool checkEn = _config.LanguageMode is LanguageMode.AutoItEn or LanguageMode.EnglishOnly;
        string? recentBias = GetDominantRecentLang();

        double itNorm = Math.Max(1.0, _itIndex.MaxFrequency);
        double enNorm = Math.Max(1.0, _enIndex.MaxFrequency);

        if (checkIt)
        {
            double tierBonus = recentBias == "it" ? 10.0 : (recentBias is null ? 0.05 : 0.0);
            foreach (var c in _itPredict.Predict(lower, max * 2))
            {
                if (!c.Word.StartsWith(lower, StringComparison.Ordinal) || c.Word.Length <= lower.Length)
                    continue;
                double score = tierBonus + (c.Score / itNorm) + _context.Bonus(previous, c.Word, _config.LearnFromCorrections) / 10 + Math.Max(0, Vote(c.Word)) / 20d;
                if (!merged.TryGetValue(c.Word, out double existing) || score > existing)
                    merged[c.Word] = score;
            }
        }

        if (checkEn)
        {
            double tierBonus = recentBias == "en" ? 10.0 : 0.0;
            foreach (var c in _enPredict.Predict(lower, max * 2))
            {
                if (!c.Word.StartsWith(lower, StringComparison.Ordinal) || c.Word.Length <= lower.Length)
                    continue;
                double score = tierBonus + (c.Score / enNorm) + _context.Bonus(previous, c.Word, _config.LearnFromCorrections) / 10 + Math.Max(0, Vote(c.Word)) / 20d;
                if (!merged.TryGetValue(c.Word, out double existing) || score > existing)
                    merged[c.Word] = score;
            }
        }

        if (OptionalLexicon(_config.LanguageMode) is { } additional)
        {
            foreach (var candidate in additional.Prefix.Predict(lower, max * 2))
            {
                if (candidate.Word.Length <= lower.Length || !candidate.Word.StartsWith(lower, StringComparison.Ordinal))
                    continue;
                double score = candidate.Score / Math.Max(1d, additional.Frequency.MaxFrequency)
                    + _context.Bonus(previous, candidate.Word, _config.LearnFromCorrections, additional.Code) / 10
                    + Math.Max(0, Vote(candidate.Word)) / 20d;
                merged.TryAdd(candidate.Word, score);
            }
        }

        if (merged.Count == 0)
            return [];

        return merged
            .OrderByDescending(kv => kv.Value)
            .Take(max)
            .Select(kv => _ignoreSet.Contains(kv.Key) ? kv.Key : TokenFilter.ApplyCasing(prefix, kv.Key))
            .ToList();
    }

    public IReadOnlyList<string> PredictNextWord(string previousWord)
    {
        if (!_config.Enabled || !_config.PredictionEnabled || string.IsNullOrWhiteSpace(previousWord))
            return [];

        int max = Math.Clamp(_config.PredictionMaxSuggestions, 1, 3);
        var lower = previousWord.Trim().ToLowerInvariant();
        bool checkIt = _config.LanguageMode is LanguageMode.AutoItEn or LanguageMode.ItalianOnly;
        bool checkEn = _config.LanguageMode is LanguageMode.AutoItEn or LanguageMode.EnglishOnly;

        var additional = OptionalLexicon(_config.LanguageMode);
        var candidates = new Dictionary<string, double>(StringComparer.Ordinal);
        void Add(IEnumerable<string> words, double bias)
        {
            int rank = 0;
            foreach (var word in words)
            {
                double score = bias + 1d / ++rank + _context.Bonus(lower, word, _config.LearnFromCorrections, additional?.Code) + Math.Max(0, Vote(word)) * 0.1;
                if (!candidates.TryGetValue(word, out var current) || score > current) candidates[word] = score;
            }
        }

        if (additional is not null)
        {
            Add(LocalLanguageContext.Suggest(lower, additional.Code).Where(additional.Contains), 0.4);
            if (_config.LearnFromCorrections)
                Add(_context.Learned(lower).Where(additional.Contains), 0.2);
            return candidates.OrderByDescending(pair => pair.Value).Take(max).Select(pair => pair.Key).ToList();
        }

        if (checkIt && NextWordBigramsIt.TryGetValue(lower, out var itNext)) Add(itNext, 0.8);
        if (checkEn && NextWordBigramsEn.TryGetValue(lower, out var enNext)) Add(enNext, 0.8);
        Add(LocalLanguageContext.Suggest(lower).Where(word =>
            (checkIt && _itIndex.Contains(word)) || (checkEn && _enIndex.Contains(word))), 0.4);
        if (_config.LearnFromCorrections)
            Add(_context.Learned(lower).Where(word => (checkIt && IsItalian(word)) || (checkEn && IsEnglish(word))), 0.2);
        return candidates.OrderByDescending(pair => pair.Value).Take(max).Select(pair => pair.Key).ToList();
    }

    public CorrectionResult Evaluate(string word) => Evaluate(word, null);

    public CorrectionResult Evaluate(string word, string? previous)
    {
        if (!_config.Enabled || string.IsNullOrWhiteSpace(word))
            return NoChange(word, "disabled_or_empty");

        if (word.Length > 48 || _ignoreSet.Contains(word))
            return NoChange(word, "protected_token");

        // 1. Sostituzioni personalizzate dall'utente (priorità massima)
        if (TokenFilter.IsEligible(word, allowShortAllCaps: true) && _config.CustomReplacements.TryGetValue(word, out var customTarget))
        {
            var cased = TokenFilter.ApplyCasing(word, customTarget);
            if (!string.Equals(word, cased, StringComparison.Ordinal))
                return new CorrectionResult(true, word, cased, "custom_replacement", 1.0);
            return NoChange(word, "custom_already_equal");
        }

        // 2b. Spazio mancante dopo punteggiatura (es. ciao,come -> ciao, come), protetto da URL/path/estensioni
        if (_config.FixSpaceAfterPunctuation && SpaceRulesEngine.TryFixMissingSpaceAfterPunctuation(word, out var spaceFixed))
            return new CorrectionResult(true, word, spaceFixed, "space_after_punctuation", 0.96);

        // 3. Filtro token tecnici base (URL, numeri, camelCase, snake_case)
        if (!TokenFilter.IsEligible(word, allowShortAllCaps: true))
            return NoChange(word, "ineligible_token");

        var lower = Normalize(word);
        previous = previous is null ? null : Normalize(previous);
        bool checkIt = _config.LanguageMode is LanguageMode.AutoItEn or LanguageMode.ItalianOnly;
        bool checkEn = _config.LanguageMode is LanguageMode.AutoItEn or LanguageMode.EnglishOnly;
        if (Vote(lower) <= -2)
            return NoChange(word, "personal_rejection");

        var additional = OptionalLexicon(_config.LanguageMode);
        if (additional is null &&
            ((!checkIt && ItalianRules.ContainsKey(lower)) || (!checkEn && EnglishRules.ContainsKey(lower))))
            return NoChange(word, "foreign_rule_disabled");

        if (checkEn && lower == "cant" && previous is "i" or "you" or "we" or "they" or "he" or "she" or "it")
            return new CorrectionResult(true, word, TokenFilter.ApplyCasing(word, "can't"), "en_subject_contraction", 0.96);

        if (LocalLanguageContext.ProtectedVocabulary.Contains(lower))
            return NoChange(word, "protected_word");

        // 4. Regole ad alta sicurezza (accenti, apostrofi, errori noti che non collidono con parole valide)
        if ((checkIt && ItalianRules.TryGetValue(lower, out var ruleTarget)) ||
            (checkEn && EnglishRules.TryGetValue(lower, out ruleTarget)))
        {
            var cased = TokenFilter.ApplyCasing(word, ruleTarget);
            return new CorrectionResult(true, word, cased, "high_confidence_rule", 0.99);
        }

        // Acronimi brevi tutto maiuscolo (<= 4 lettere) non si correggono tramite SymSpell
        if (!TokenFilter.IsEligible(word, allowShortAllCaps: false))
            return NoChange(word, "short_acronym_skip");

        // 5. Se la parola esiste in italiano O in inglese (nelle lingue attive), non toccarla
        bool existsIt = checkIt && IsItalian(lower);
        bool existsEn = checkEn && IsEnglish(lower);

        if (additional is not null)
        {
            if (additional.Forms.Contains(lower))
                return NoChange(word, "valid_word");
            if (lower.Length >= 4 && additional.RestoreAccents(lower) is { } accented)
                return new CorrectionResult(true, word, TokenFilter.ApplyCasing(word, accented), "accent_restore", 0.96);
            if (additional.Frequency.Contains(lower))
                return NoChange(word, "valid_word");
        }

        if (existsIt || existsEn)
        {
            if (existsIt && !existsEn) RecordLang("it");
            else if (existsEn && !existsIt) RecordLang("en");
            else if (existsIt && existsEn)
            {
                _itIndex.TryGetFrequency(lower, out long itF);
                _enIndex.TryGetFrequency(lower, out long enF);
                double itN = itF / Math.Max(1.0, _itIndex.MaxFrequency);
                double enN = enF / Math.Max(1.0, _enIndex.MaxFrequency);
                if (itN > enN * 1.5) RecordLang("it");
                else if (enN > itN * 1.5) RecordLang("en");
            }
            return NoChange(word, "valid_word");
        }

        // Parole con apostrofo non in regola: non rischiare di corrompere elisioni valide (es. "l'uomo", "un'altra")
        if (lower.Contains('\''))
            return NoChange(word, "apostrophe_skip");

        string? language = additional?.Code
            ?? (previous is null ? null : EvaluateLanguagePresence(previous))
            ?? GetDominantRecentLang();
        var ranked = new Dictionary<string, (SymSpellCandidate Candidate, string Language, double Score)>(StringComparer.Ordinal);
        void Rank(SymSpellIndex index, string candidateLanguage)
        {
            foreach (var entry in index.Lookup(lower, lower.Length >= 6 ? 2 : 1))
            {
                if (entry.Distance == 0 || entry.Frequency < (lower.Length >= 5 ? 35 : 140)) continue;
                if (additional is not null && !additional.Forms.Contains(entry.Term)) continue;
                if (entry.Distance == 2 && (entry.Frequency < 3500 || lower.Length < 6)) continue;
                double cost = LocalLanguageContext.EditCost(lower, entry.Term);
                double context = _context.Bonus(previous, entry.Term, _config.LearnFromCorrections, additional?.Code);
                if (cost > (entry.Distance == 1 ? 1.21 : 1.82) && context < 0.75) continue;
                double score = Math.Log(entry.Frequency / (double)index.MaxFrequency) - 3.2 * cost
                    + (candidateLanguage == language ? 0.75 : 0) + context + Math.Max(0, Vote(entry.Term)) * 0.12;
                if (!ranked.TryGetValue(entry.Term, out var existing) || score > existing.Score)
                    ranked[entry.Term] = (entry, candidateLanguage, score);
            }
        }

        if (checkIt) Rank(_itIndex, "it");
        if (checkEn) Rank(_enIndex, "en");
        if (additional is not null) Rank(additional.Frequency, additional.Code);

        var top = ranked.Values.OrderByDescending(value => value.Score).Take(2).ToArray();
        if (top.Length > 0)
        {
            var best = top[0];
            bool clear = top.Length == 1 || best.Score - top[1].Score >= (best.Candidate.Distance == 1 ? 0.86 : 1.40);
            bool competingPrefix = checkIt && language != "en" && best.Language == "en" && _itPredict.Predict(lower, 1).Count > 0;
            if (clear && !competingPrefix)
            {
                RecordLang(best.Language);
                return new CorrectionResult(true, word, TokenFilter.ApplyCasing(word, best.Candidate.Term),
                    $"weighted_{best.Language}_d{best.Candidate.Distance}", best.Candidate.Distance == 1 ? 0.91 : 0.82);
            }
        }

        if (_config.FixSplitMergedWords && lower.Length >= 5 && TrySplitMergedWord(lower, checkIt, checkEn, additional?.Frequency, out var split))
            return new CorrectionResult(true, word, TokenFilter.ApplyCasing(word, split), "split_merged_words", 0.85);

        return NoChange(word, "uncertain_candidate");
    }

    private bool TrySplitMergedWord(string word, bool checkIt, bool checkEn, SymSpellIndex? additional, out string split)
    {
        split = word;
        double best = 0, second = 0;
        for (int cut = 2; cut <= word.Length - 3; cut++)
        {
            string left = word[..cut], right = word[cut..];
            double score = 0;
            if (checkIt) score = SplitScore(_itIndex, left, right);
            if (checkEn) score = Math.Max(score, SplitScore(_enIndex, left, right));
            if (additional is not null) score = SplitScore(additional, left, right);
            if (score > best)
            {
                second = best;
                best = score;
                split = $"{left} {right}";
            }
            else second = Math.Max(second, score);
        }
        return best > 0 && best - second >= 0.8;
    }

    private double SplitScore(SymSpellIndex index, string left, string right)
    {
        if (!index.TryGetFrequency(left, out long first) || first < (left.Length == 2 ? 15000 : 1000) ||
            !index.TryGetFrequency(right, out long second) || second < 1000)
            return 0;
        return Math.Log(first) + Math.Log(second) + _context.Bonus(left, right, _config.LearnFromCorrections);
    }

    private void RecordLang(string lang)
    {
        if (_recentLangs.Count >= 4)
            _recentLangs.Dequeue();
        _recentLangs.Enqueue(lang);
    }

    private string? GetDominantRecentLang()
    {
        int it = 0, en = 0;
        foreach (var l in _recentLangs)
        {
            if (l == "it") it++;
            else if (l == "en") en++;
        }
        if (it > en) return "it";
        if (en > it) return "en";
        return null;
    }

    private static CorrectionResult NoChange(string word, string reason) =>
        new(false, word, word, reason, 0.0);
}
