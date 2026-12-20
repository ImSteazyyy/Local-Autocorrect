namespace Autocorrect.Core;

// Modello piccolo di coppie frequenti scritte per il progetto, con conteggi in RAM.
internal sealed class LocalLanguageContext
{
    internal static readonly string[] ItalianForms =
    [
        "correggevano", "correggeranno", "correggeremmo", "correggendolo", "riavvialo", "riavviala", "riavviamolo",
        "documentazioni", "sincronizzavamo", "sincronizzeremo", "indicizzavano", "indicizzandolo",
        "configuravamo", "configurerebbero", "ricompilando", "ricompileranno", "esportandolo", "importandolo",
        "verifichiamolo", "avviamola", "riapritelo", "aggiornerebbero", "selezionatelo", "preferiremmo",
        "l'articolo", "l'applicazione", "l'opzione", "l'utente", "l'autore", "un'altra", "un'applicazione",
        "all'improvviso", "all'inizio", "dall'inizio", "dell'utente", "d'accordo", "c'è", "com'è", "cos'è", "dov'è"
    ];

    internal static readonly string[] EnglishForms =
    [
        "don't", "doesn't", "didn't", "can't", "couldn't", "won't", "wouldn't", "shouldn't", "haven't",
        "hasn't", "hadn't", "isn't", "aren't", "wasn't", "weren't", "they're", "you're", "we're", "we've",
        "they've", "you've", "i'm", "i've", "we'll", "you'll", "they'll", "that's", "what's", "it's",
        "recompiled", "recompiling", "reindexed", "reindexing", "reconfigured", "reconfiguring",
        "backported", "backporting", "refactored", "refactoring", "containerized", "containerizing"
    ];

    internal static readonly HashSet<string> ProtectedVocabulary = new(
        ("cant ollama kubernetes typescript javascript powershell winforms electron webview github gitlab " +
         "docker podman bun pnpm npm eslint prettier vite vscode notepad discord antigravity obsidian " +
         "cli sdk api json yaml toml css html sql sqlite postgres redis regex oauth passkey webauthn " +
         "backend frontend fullstack codebase monorepo repo deps hotfix rollback cherry-pick worktree " +
         "build deploy commit rebase merge branch stash fetch pull push lint linter idempotency " +
         "debugger stacktrace breakpoint benchmark telemetry auth webhook runtime framework offscreen " +
         "spawn respawn despawn speedrun speedrunner wallbang headshot hitbox noscope quickscope " +
         "ranked unranked matchmaking crossplay crosshair cooldown skillshot loadout checkpoint " +
         "nerf buff nerfato buffato trigger ping pingato pingano chattare loggare droppare farmare " +
         "tryhard smurf smurfing gg ez afk brb lol lmao nope yup yep ggwp grats lag laggare")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    private static readonly Dictionary<string, string[]> Common = new(StringComparer.Ordinal)
    {
        ["buona"] = ["giornata", "serata", "notte"],
        ["buon"] = ["giorno", "lavoro", "viaggio"],
        ["per"] = ["favore", "esempio", "ora"],
        ["grazie"] = ["mille", "per"],
        ["fammi"] = ["sapere", "vedere"],
        ["ti"] = ["mando", "scrivo", "chiamo", "confermo"],
        ["puoi"] = ["controllare", "correggere", "provare"],
        ["ho"] = ["letto", "visto", "provato", "capito", "finito"],
        ["hai"] = ["ragione", "letto", "provato"],
        ["a"] = ["presto", "dopo", "domani"],
        ["ci"] = ["sentiamo", "vediamo", "sono"],
        ["sono"] = ["d'accordo", "arrivato", "pronto"],
        ["il"] = ["documento", "file", "progetto", "problema", "risultato"],
        ["la"] = ["versione", "risposta", "correzione", "configurazione"],
        ["aggiorna"] = ["il", "la", "dizionario"],
        ["numero"] = ["di", "uno"],
        ["thank"] = ["you"],
        ["good"] = ["morning", "night", "luck", "idea"],
        ["looks"] = ["good", "great"],
        ["please"] = ["check", "let", "send", "review"],
        ["let"] = ["me", "us"],
        ["the"] = ["message", "file", "build", "server", "document", "project", "update"],
        ["i"] = ["think", "can", "have", "will", "don't"],
        ["see"] = ["you"],
        ["pull"] = ["request"],
        ["commit"] = ["message"],
        ["git"] = ["status", "commit", "pull", "push"],
        ["working"] = ["with", "on", "from"]
    };

    private static readonly Dictionary<string, string[]> French = new(StringComparer.Ordinal)
    {
        ["bonjour"] = ["madame", "monsieur", "tout"],
        ["bonne"] = ["journée", "soirée", "nuit"],
        ["bien"] = ["sûr", "reçu"],
        ["merci"] = ["beaucoup", "pour"],
        ["je"] = ["suis", "pense", "vous", "peux"],
        ["jeune"] = ["femme", "homme"],
        ["nous"] = ["avons", "sommes", "allons"],
        ["le"] = ["document", "message", "projet"],
        ["cette"] = ["semaine", "version", "fois"],
        ["tout"] = ["le", "va"],
        ["s'il"] = ["vous", "te"],
        ["à"] = ["bientôt", "demain", "plus"]
    };

    private static readonly Dictionary<string, string[]> Spanish = new(StringComparer.Ordinal)
    {
        ["buenos"] = ["días"],
        ["buenas"] = ["tardes", "noches"],
        ["muchas"] = ["gracias"],
        ["por"] = ["favor", "ejemplo", "supuesto"],
        ["nos"] = ["vemos", "gustaría"],
        ["te"] = ["mando", "escribo", "llamo"],
        ["el"] = ["documento", "mensaje", "proyecto"],
        ["esta"] = ["semana", "vez", "versión"],
        ["estoy"] = ["bien", "trabajando", "listo"],
        ["hasta"] = ["mañana", "luego", "pronto"],
        ["de"] = ["acuerdo", "nuevo", "nada"],
        ["lo"] = ["siento", "sé", "tengo"]
    };

    private readonly Dictionary<string, Dictionary<string, int>> _observed = new(StringComparer.Ordinal);
    private readonly Queue<(string Previous, string Word)> _insertionOrder = new(256);

    internal void Clear()
    {
        _observed.Clear();
        _insertionOrder.Clear();
    }

    internal void Observe(string left, string right)
    {
        if (_observed.TryGetValue(left, out var following) && following.TryGetValue(right, out int count))
        {
            following[right] = Math.Min(count + 1, 8);
            return;
        }

        if (_insertionOrder.Count == 256)
        {
            var oldest = _insertionOrder.Dequeue();
            var oldFollowing = _observed[oldest.Previous];
            oldFollowing.Remove(oldest.Word);
            if (oldFollowing.Count == 0)
                _observed.Remove(oldest.Previous);
        }

        if (!_observed.TryGetValue(left, out following))
            _observed[left] = following = new(StringComparer.Ordinal);
        following.Add(right, 1);
        _insertionOrder.Enqueue((left, right));
    }

    internal static string[] Suggest(string previous, string? language = null)
    {
        var model = language switch
        {
            "fr" => French,
            "es" => Spanish,
            _ => Common
        };
        return model.GetValueOrDefault(previous) ?? [];
    }

    internal IEnumerable<string> Learned(string previous) =>
        _observed.TryGetValue(previous, out var words) ? words.Where(entry => entry.Value >= 2).Select(entry => entry.Key) : [];

    internal double Bonus(string? previous, string word, bool includeObserved, string? language = null)
    {
        if (previous is null) return 0;
        double bonus = Array.IndexOf(Suggest(previous, language), word) >= 0 ? 1.55 : 0;
        if (includeObserved && _observed.TryGetValue(previous, out var following) && following.TryGetValue(word, out int n) && n >= 2)
            bonus += Math.Min(n * 0.18, 0.85);
        return bonus;
    }

    internal static double EditCost(string from, string to)
    {
        Span<float> previous = stackalloc float[to.Length + 1];
        Span<float> current = stackalloc float[to.Length + 1];
        Span<float> twoBack = stackalloc float[to.Length + 1];
        previous[0] = 0;
        for (int j = 1; j <= to.Length; j++) previous[j] = previous[j - 1] + Gap(to, j);
        for (int i = 1; i <= from.Length; i++)
        {
            current[0] = previous[0] + Gap(from, i);
            for (int j = 1; j <= to.Length; j++)
            {
                char a = from[i - 1], b = to[j - 1];
                float substitution = a == b ? 0 : KeyboardProximity.IsAccentVariant(a, b) ? 0.29f
                    : KeyboardProximity.AreAdjacent(a, b) || KeyboardProximity.AreAdjacent(b, a) ? 0.76f : 1.24f;
                float value = Math.Min(Math.Min(previous[j] + Gap(from, i), current[j - 1] + Gap(to, j)), previous[j - 1] + substitution);
                if (i > 1 && j > 1 && a == to[j - 2] && from[i - 2] == b)
                    value = Math.Min(value, twoBack[j - 2] + 0.54f);
                current[j] = value;
            }
            var reuse = twoBack;
            twoBack = previous;
            previous = current;
            current = reuse;
        }
        return previous[to.Length];
    }

    private static float Gap(string word, int index) =>
        word[index - 1] == '\'' ? 0.48f : index > 1 && word[index - 1] == word[index - 2] ? 0.57f : 0.99f;
}
