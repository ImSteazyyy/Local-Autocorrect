namespace Autocorrect.Core;

public static class ExclusionManager
{
    private static readonly HashSet<string> TerminalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "windowsterminal", "wt", "conhost",
        "mintty", "alacritty", "wezterm-gui", "wezterm", "kitty", "hyper",
        "putty", "wsl", "bash", "ubuntu", "debian", "git-bash"
    };

    private static readonly HashSet<string> CodeEditorProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "code", "code - insiders", "devenv", "rider64", "idea64", "clion64",
        "pycharm64", "webstorm64", "goland64", "phpstorm64", "sublime_text",
        "notepad++", "vim", "nvim", "gvim", "emacs", "cursor", "windsurf",
        "zed", "eclipse", "netbeans64", "androidstudio64", "studio64"
    };

    private static readonly HashSet<string> PasswordManagerProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "keepass", "keepassxc", "bitwarden", "1password", "lastpass",
        "dashlane", "enpass", "roboform", "nordpass", "protonpass"
    };

    public static bool IsExcluded(string? processName, bool isFullscreen, AppConfig config)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return false;

        var normalized = processName.Trim();
        if (normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[..^4];

        if (config.ExcludeTerminals && TerminalProcesses.Contains(normalized))
            return true;

        if (config.ExcludeCodeEditors && CodeEditorProcesses.Contains(normalized))
            return true;

        if (config.ExcludePasswordManagers && PasswordManagerProcesses.Contains(normalized))
            return true;

        if (config.ExcludeFullscreenGames && isFullscreen)
            return true;

        foreach (var custom in config.ExcludedProcesses)
        {
            var c = custom.Trim();
            if (c.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                c = c[..^4];
            if (string.Equals(normalized, c, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static AppProfile? ResolveProfile(string? processName, AppConfig config)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return null;

        var norm = processName.Trim();
        if (norm.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            norm = norm[..^4];

        string? profileName = norm.ToLowerInvariant() switch
        {
            "discord" or "discordptb" or "discordcanary" => "Discord",
            "chrome" or "msedge" or "brave" or "firefox" or "opera" or "vivaldi" => "Browser",
            "winword" or "notepad" or "wordpad" or "obsidian" or "soffice.bin" => "Documenti",
            "teams" or "ms-teams" or "onenote" or "zoom" => "Scuola",
            _ when CodeEditorProcesses.Contains(norm) => "Codice",
            _ => null
        };

        if (profileName is null)
            return null;

        return config.AppProfiles.FirstOrDefault(p => string.Equals(p.Name, profileName, StringComparison.OrdinalIgnoreCase));
    }
}
