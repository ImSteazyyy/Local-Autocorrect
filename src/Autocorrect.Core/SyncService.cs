using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Autocorrect.Core;

public sealed class SyncPayload
{
    public int Version { get; set; } = 1;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public LanguageMode LanguageMode { get; set; }
    public bool PredictionEnabled { get; set; }
    public int PredictionMaxSuggestions { get; set; }
    public string PredictionAcceptKey { get; set; } = "Tab";
    public RewriteMode DefaultRewriteMode { get; set; }

    public bool ExcludeTerminals { get; set; }
    public bool ExcludeCodeEditors { get; set; }
    public bool ExcludePasswordManagers { get; set; }
    public bool ExcludeFullscreenGames { get; set; }

    public bool AnimationsEnabled { get; set; }
    public bool OverlayCompact { get; set; }

    // Letti solo per riconoscere file creati da versioni precedenti.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? PersonalIgnoreWords { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, int>? PersonalWordWeights { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? CustomReplacements { get; set; }
    public List<string> ExcludedProcesses { get; set; } = [];
}

public sealed class SyncEnvelope
{
    public int Version { get; set; } = 1;
    public string Kdf { get; set; } = "PBKDF2-SHA256";
    public int Iterations { get; set; } = 600_000;
    public string Cipher { get; set; } = "AES-256-GCM";
    public string Salt { get; set; } = string.Empty;
    public string Nonce { get; set; } = string.Empty;
    public string Tag { get; set; } = string.Empty;
    public string Ciphertext { get; set; } = string.Empty;
}

public sealed record SyncOperationResult(
    bool Success,
    string Message,
    bool ConfigModified,
    string? BackupFilePath);

public static class SyncService
{
    public const string DefaultSyncFileName = "autocorrect-sync.enc";
    private const int Pbkdf2Iterations = 600_000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string DefaultBackupDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AutocorrectLocal",
        "backups");

    public static SyncPayload ExtractPayload(AppConfig config) => new()
    {
        Version = 1,
        UpdatedAtUtc = config.ConfigUpdatedAtUtc,
        LanguageMode = config.LanguageMode,
        PredictionEnabled = config.PredictionEnabled,
        PredictionMaxSuggestions = config.PredictionMaxSuggestions,
        PredictionAcceptKey = config.PredictionAcceptKey,
        DefaultRewriteMode = config.DefaultRewriteMode,
        ExcludeTerminals = config.ExcludeTerminals,
        ExcludeCodeEditors = config.ExcludeCodeEditors,
        ExcludePasswordManagers = config.ExcludePasswordManagers,
        ExcludeFullscreenGames = config.ExcludeFullscreenGames,
        AnimationsEnabled = config.AnimationsEnabled,
        OverlayCompact = config.OverlayCompact,
        ExcludedProcesses = config.ExcludedProcesses.ToList()
    };

    public static string EncryptPayload(SyncPayload payload, string passphrase)
    {
        if (string.IsNullOrEmpty(passphrase) || passphrase.Length < 4)
            throw new ArgumentException("La passphrase deve avere almeno 4 caratteri.");

        byte[] plaintext = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] tag = new byte[16];
        byte[] ciphertext = new byte[plaintext.Length];

        byte[] key = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            32);

        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }

        var env = new SyncEnvelope
        {
            Version = 1,
            Kdf = "PBKDF2-SHA256",
            Iterations = Pbkdf2Iterations,
            Cipher = "AES-256-GCM",
            Salt = Convert.ToBase64String(salt),
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Ciphertext = Convert.ToBase64String(ciphertext)
        };

        return JsonSerializer.Serialize(env, JsonOptions);
    }

    public static SyncPayload DecryptPayload(string encryptedJson, string passphrase)
    {
        if (string.IsNullOrEmpty(passphrase))
            throw new ArgumentException("Passphrase mancante.");

        var env = JsonSerializer.Deserialize<SyncEnvelope>(encryptedJson)
            ?? throw new InvalidDataException("File di sincronizzazione non valido.");

        if (env.Version != 1 || env.Iterations < 100_000)
            throw new InvalidDataException("Formato o parametri di cifratura non supportati.");

        byte[] salt = Convert.FromBase64String(env.Salt);
        byte[] nonce = Convert.FromBase64String(env.Nonce);
        byte[] tag = Convert.FromBase64String(env.Tag);
        byte[] ciphertext = Convert.FromBase64String(env.Ciphertext);
        byte[] plaintext = new byte[ciphertext.Length];

        byte[] key = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase),
            salt,
            env.Iterations,
            HashAlgorithmName.SHA256,
            32);

        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, ciphertext, tag, plaintext);
            var json = Encoding.UTF8.GetString(plaintext);
            return JsonSerializer.Deserialize<SyncPayload>(json)
                ?? throw new InvalidDataException("Contenuto decifrato non valido.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static string CreateBackup(AppConfig config, string? backupDir = null)
    {
        var dir = backupDir ?? DefaultBackupDirectory;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"config.bak.{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}.json");
        ConfigStore.Save(config, path);
        return path;
    }

    public static bool RestoreBackup(string backupPath, AppConfig targetConfig)
    {
        if (!File.Exists(backupPath))
            return false;

        var restored = ConfigStore.Load(backupPath);
        targetConfig.LanguageMode = restored.LanguageMode;
        targetConfig.PredictionEnabled = restored.PredictionEnabled;
        targetConfig.PredictionMaxSuggestions = restored.PredictionMaxSuggestions;
        targetConfig.PredictionAcceptKey = restored.PredictionAcceptKey;
        targetConfig.DefaultRewriteMode = restored.DefaultRewriteMode;
        targetConfig.ExcludeTerminals = restored.ExcludeTerminals;
        targetConfig.ExcludeCodeEditors = restored.ExcludeCodeEditors;
        targetConfig.ExcludePasswordManagers = restored.ExcludePasswordManagers;
        targetConfig.ExcludeFullscreenGames = restored.ExcludeFullscreenGames;
        targetConfig.AnimationsEnabled = restored.AnimationsEnabled;
        targetConfig.OverlayCompact = restored.OverlayCompact;
        targetConfig.PersonalIgnoreWords = restored.PersonalIgnoreWords.ToList();
        targetConfig.PersonalWordWeights = new Dictionary<string, int>(restored.PersonalWordWeights, StringComparer.OrdinalIgnoreCase);
        targetConfig.CustomReplacements = new Dictionary<string, string>(restored.CustomReplacements, StringComparer.OrdinalIgnoreCase);
        targetConfig.ExcludedProcesses = restored.ExcludedProcesses.ToList();
        targetConfig.ConfigUpdatedAtUtc = restored.ConfigUpdatedAtUtc;
        return true;
    }

    public static bool MergeIntoConfig(AppConfig local, SyncPayload remote)
    {
        bool changed = false;

        bool remoteNewer = remote.UpdatedAtUtc > local.ConfigUpdatedAtUtc;

        var exclSet = new HashSet<string>(local.ExcludedProcesses, StringComparer.OrdinalIgnoreCase);
        foreach (var p in remote.ExcludedProcesses)
        {
            if (!string.IsNullOrWhiteSpace(p) && exclSet.Add(p.Trim()))
            {
                local.ExcludedProcesses.Add(p.Trim());
                changed = true;
            }
        }

        if (remoteNewer)
        {
            if (local.LanguageMode != remote.LanguageMode) { local.LanguageMode = remote.LanguageMode; changed = true; }
            if (local.PredictionEnabled != remote.PredictionEnabled) { local.PredictionEnabled = remote.PredictionEnabled; changed = true; }
            if (local.PredictionMaxSuggestions != remote.PredictionMaxSuggestions) { local.PredictionMaxSuggestions = Math.Clamp(remote.PredictionMaxSuggestions, 1, 3); changed = true; }
            if (!string.Equals(local.PredictionAcceptKey, remote.PredictionAcceptKey, StringComparison.Ordinal)) { local.PredictionAcceptKey = remote.PredictionAcceptKey; changed = true; }
            if (local.DefaultRewriteMode != remote.DefaultRewriteMode) { local.DefaultRewriteMode = remote.DefaultRewriteMode; changed = true; }
            if (local.ExcludeTerminals != remote.ExcludeTerminals) { local.ExcludeTerminals = remote.ExcludeTerminals; changed = true; }
            if (local.ExcludeCodeEditors != remote.ExcludeCodeEditors) { local.ExcludeCodeEditors = remote.ExcludeCodeEditors; changed = true; }
            if (local.ExcludePasswordManagers != remote.ExcludePasswordManagers) { local.ExcludePasswordManagers = remote.ExcludePasswordManagers; changed = true; }
            if (local.ExcludeFullscreenGames != remote.ExcludeFullscreenGames) { local.ExcludeFullscreenGames = remote.ExcludeFullscreenGames; changed = true; }
            if (local.AnimationsEnabled != remote.AnimationsEnabled) { local.AnimationsEnabled = remote.AnimationsEnabled; changed = true; }
            if (local.OverlayCompact != remote.OverlayCompact) { local.OverlayCompact = remote.OverlayCompact; changed = true; }
            local.ConfigUpdatedAtUtc = remote.UpdatedAtUtc;
        }

        return changed;
    }

    public static SyncOperationResult ExportToFile(AppConfig config, string filePath, string passphrase)
    {
        try
        {
            var payload = ExtractPayload(config);
            var encrypted = EncryptPayload(payload, passphrase);
            WriteAtomic(filePath, encrypted);
            return new SyncOperationResult(true, "Esportazione cifrata completata.", false, null);
        }
        catch (Exception ex)
        {
            return new SyncOperationResult(false, $"Errore esportazione: {ex.Message}", false, null);
        }
    }

    public static SyncOperationResult ImportFromFile(AppConfig config, string filePath, string passphrase, string? backupDir = null)
    {
        try
        {
            if (!File.Exists(filePath))
                return new SyncOperationResult(false, "File di sincronizzazione non trovato.", false, null);

            var encrypted = File.ReadAllText(filePath, Encoding.UTF8);
            var payload = DecryptPayload(encrypted, passphrase);
            string backupPath = CreateBackup(config, backupDir);
            bool changed = MergeIntoConfig(config, payload);
            return new SyncOperationResult(
                true,
                changed ? "Importazione completata (backup creato)." : "Nessuna nuova modifica da importare.",
                changed,
                backupPath);
        }
        catch (CryptographicException)
        {
            return new SyncOperationResult(false, "Passphrase errata o file cifrato corrotto.", false, null);
        }
        catch (Exception ex)
        {
            return new SyncOperationResult(false, $"Errore importazione: {ex.Message}", false, null);
        }
    }

    public static SyncOperationResult SyncWithFolder(AppConfig config, string passphrase, string? backupDir = null)
    {
        if (string.IsNullOrWhiteSpace(config.SyncFolderPath) || !Directory.Exists(config.SyncFolderPath))
            return new SyncOperationResult(false, "Cartella di destinazione mancante o non valida.", false, null);

        if (string.IsNullOrEmpty(passphrase) || passphrase.Length < 4)
            return new SyncOperationResult(false, "Inserisci una passphrase valida (almeno 4 caratteri).", false, null);

        string syncFile = Path.Combine(config.SyncFolderPath, DefaultSyncFileName);
        if (!File.Exists(syncFile))
        {
            var exp = ExportToFile(config, syncFile, passphrase);
            if (exp.Success)
                config.LastSyncUtc = DateTimeOffset.UtcNow;
            return exp with { Message = exp.Success ? "Prima sincronizzazione creata nella cartella scelta." : exp.Message };
        }

        try
        {
            var encrypted = File.ReadAllText(syncFile, Encoding.UTF8);
            var remote = DecryptPayload(encrypted, passphrase);
            if ((remote.PersonalIgnoreWords?.Count ?? 0) > 0 ||
                (remote.PersonalWordWeights?.Count ?? 0) > 0 ||
                (remote.CustomReplacements?.Count ?? 0) > 0)
            {
                return new SyncOperationResult(false,
                    "Il file di sincronizzazione precedente contiene dati del dizionario personale. Spostalo in una posizione locale sicura prima di creare una nuova sincronizzazione. Se la cartella è nel cloud, verifica anche le copie e la cronologia del servizio.", false, null);
            }
            string? backupPath = null;

            // Crea backup solo prima di applicare modifiche
            var testClone = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(config)) ?? new AppConfig();
            bool wouldChange = MergeIntoConfig(testClone, remote);
            if (wouldChange)
            {
                backupPath = CreateBackup(config, backupDir);
                MergeIntoConfig(config, remote);
            }

            // Se locale ha elementi non presenti nel remoto o è più recente, aggiorna il file cifrato
            bool remoteNeedsUpdate = config.ConfigUpdatedAtUtc > remote.UpdatedAtUtc
                || config.ExcludedProcesses.Count > remote.ExcludedProcesses.Count;

            if (remoteNeedsUpdate)
            {
                var updated = EncryptPayload(ExtractPayload(config), passphrase);
                WriteAtomic(syncFile, updated);
            }

            config.LastSyncUtc = DateTimeOffset.UtcNow;
            return new SyncOperationResult(
                true,
                wouldChange ? "Sincronizzazione completata e unita (backup creato)." : "Sincronizzazione aggiornata (nessun conflitto).",
                wouldChange,
                backupPath);
        }
        catch (CryptographicException)
        {
            return new SyncOperationResult(false, "Passphrase errata o file sync corrotto.", false, null);
        }
        catch (Exception ex)
        {
            return new SyncOperationResult(false, $"Errore sincronizzazione: {ex.Message}", false, null);
        }
    }

    private static void WriteAtomic(string targetPath, string content)
    {
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = targetPath + ".tmp";
        File.WriteAllText(tmp, content, Encoding.UTF8);
        File.Move(tmp, targetPath, overwrite: true);
    }
}
