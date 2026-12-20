using System.Text.Json;

namespace Autocorrect.Core;

public static class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string DefaultConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AutocorrectLocal",
        "config.json");

    public static AppConfig Load(string? path = null)
    {
        var target = path ?? DefaultConfigPath;
        try
        {
            if (File.Exists(target))
            {
                var json = File.ReadAllText(target);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (cfg is not null)
                {
                    cfg.PersonalIgnoreWords ??= AppConfig.DefaultIgnoreWords();
                    cfg.CorrectionVotes = new Dictionary<string, int>(cfg.CorrectionVotes ?? [], StringComparer.OrdinalIgnoreCase);
                    cfg.PersonalWordWeights ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    cfg.CustomReplacements ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    cfg.ExcludedProcesses ??= [];
                    cfg.PredictionMaxSuggestions = Math.Clamp(cfg.PredictionMaxSuggestions, 1, 3);
                    if (string.IsNullOrWhiteSpace(cfg.PredictionAcceptKey))
                        cfg.PredictionAcceptKey = "Tab";
                    if (string.IsNullOrWhiteSpace(cfg.RewriteShortcut))
                        cfg.RewriteShortcut = "Ctrl+Alt+R";
                    if (string.IsNullOrWhiteSpace(cfg.RewriteEndpoint))
                        cfg.RewriteEndpoint = "http://127.0.0.1:11434";
                    if (string.IsNullOrWhiteSpace(cfg.RewriteModel))
                        cfg.RewriteModel = "qwen2.5:7b";
                    cfg.SyncFolderPath ??= string.Empty;
                    if (cfg.AppProfiles is null || cfg.AppProfiles.Count == 0)
                        cfg.AppProfiles = AppConfig.DefaultAppProfiles();
                    return cfg;
                }
            }
        }
        catch
        {
            // Fallback sicuro a default se il file è corrotto
        }

        var fresh = new AppConfig();
        Save(fresh, target);
        return fresh;
    }

    public static void Save(AppConfig config, string? path = null)
    {
        var target = path ?? DefaultConfigPath;
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(config, JsonOptions);
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
