namespace Autocorrect.Core;

public enum LanguageMode
{
    AutoItEn,
    ItalianOnly,
    EnglishOnly,
    FrenchOnly,
    SpanishOnly
}

public enum RewriteMode
{
    FixGrammar,
    Clearer,
    MoreFormal,
    MoreInformal
}

public sealed class AppConfig
{
    public bool Enabled { get; set; } = true;
    public LanguageMode LanguageMode { get; set; } = LanguageMode.AutoItEn;
    public string InterfaceLanguage { get; set; } = "system";
    public bool AutoStartWithWindows { get; set; } = false;

    public bool PredictionEnabled { get; set; } = true;
    public int PredictionMaxSuggestions { get; set; } = 3;
    public string PredictionAcceptKey { get; set; } = "Tab";

    public bool RewriteEnabled { get; set; } = true;
    public string RewriteShortcut { get; set; } = "Ctrl+Alt+R";
    public string RewriteEndpoint { get; set; } = "http://127.0.0.1:11434";
    public string RewriteModel { get; set; } = "qwen2.5:7b";
    public RewriteMode DefaultRewriteMode { get; set; } = RewriteMode.FixGrammar;

    public bool AnimationsEnabled { get; set; } = true;
    public bool OverlayCompact { get; set; } = false;
    public int RewriteWindowX { get; set; } = int.MinValue;
    public int RewriteWindowY { get; set; } = int.MinValue;
    public int RewriteWindowWidth { get; set; } = 540;
    public int RewriteWindowHeight { get; set; } = 350;

    public bool SyncEnabled { get; set; } = false;
    public string SyncFolderPath { get; set; } = string.Empty;
    public DateTimeOffset? LastSyncUtc { get; set; }
    public DateTimeOffset ConfigUpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public bool FixSpaceAfterPunctuation { get; set; } = true;
    public bool FixDoubleSpace { get; set; } = true;
    public bool FixSpaceBeforePunctuation { get; set; } = true;
    public bool FixSpaceAfterApostrophe { get; set; } = false;
    public bool FixSplitMergedWords { get; set; } = false;

    public List<AppProfile> AppProfiles { get; set; } = DefaultAppProfiles();

    public static List<AppProfile> DefaultAppProfiles() =>
    [
        new AppProfile { Name = "Discord", AutocorrectEnabled = true, PredictionEnabled = true, AnimationsEnabled = true, RewriteEnabled = true },
        new AppProfile { Name = "Browser", AutocorrectEnabled = true, PredictionEnabled = true, AnimationsEnabled = true, RewriteEnabled = true },
        new AppProfile { Name = "Documenti", AutocorrectEnabled = true, PredictionEnabled = true, AnimationsEnabled = true, RewriteEnabled = true },
        new AppProfile { Name = "Scuola", AutocorrectEnabled = true, PredictionEnabled = true, AnimationsEnabled = true, RewriteEnabled = true },
        new AppProfile { Name = "Codice", AutocorrectEnabled = false, PredictionEnabled = false, AnimationsEnabled = false, RewriteEnabled = false }
    ];

    public bool ExcludeTerminals { get; set; } = true;
    public bool ExcludeCodeEditors { get; set; } = true;
    public bool ExcludePasswordManagers { get; set; } = true;
    public bool ExcludeFullscreenGames { get; set; } = true;

    public List<string> PersonalIgnoreWords { get; set; } = DefaultIgnoreWords();
    public bool LearnFromCorrections { get; set; } = true;
    public Dictionary<string, int> CorrectionVotes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> PersonalWordWeights { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> CustomReplacements { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ExcludedProcesses { get; set; } = [];

    public static List<string> DefaultIgnoreWords() => [];
}

public sealed class AppProfile
{
    public string Name { get; set; } = string.Empty;
    public bool AutocorrectEnabled { get; set; } = true;
    public bool PredictionEnabled { get; set; } = true;
    public bool AnimationsEnabled { get; set; } = true;
    public bool RewriteEnabled { get; set; } = true;
}

public sealed record CorrectionResult(
    bool ShouldCorrect,
    string OriginalWord,
    string CorrectedWord,
    string Reason,
    double Confidence);

public sealed record UndoRecord(
    string OriginalWord,
    string CorrectedWord,
    string Delimiter,
    DateTimeOffset Timestamp,
    string? PreviousWord = null);
