using System.Globalization;
using System.Text.Json;
using System.Windows;

namespace Autocorrect.App;

internal static class UiText
{
    private static readonly Dictionary<string, string[]> Catalog = LoadCatalog();
    private static readonly Dictionary<string, string[]> ByItalian = Catalog.Values
        .ToDictionary(pair => pair[0], pair => pair, StringComparer.Ordinal);

    private static int _column;
    internal static bool UsesEnglishSamples => _column != 0;

    internal static void SetLanguage(string? language)
    {
        if (string.IsNullOrEmpty(language) || language == "system")
            language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

        _column = language switch
        {
            "it" => 0,
            "fr" => 2,
            "es" => 3,
            _ => 1
        };
        if (System.Windows.Application.Current is { } app)
            Apply(app.Resources);
    }

    internal static string T(string italian) =>
        ByItalian.TryGetValue(italian, out var translations) ? translations[_column] : italian;

    internal static void Apply(ResourceDictionary resources)
    {
        foreach (var (key, translations) in Catalog)
            resources[key] = translations[_column];
    }

    private static Dictionary<string, string[]> LoadCatalog()
    {
        using var stream = typeof(UiText).Assembly.GetManifestResourceStream("Autocorrect.Ui.en.json")
            ?? throw new InvalidOperationException("The UI translation catalog is missing.");
        return JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream)
            ?? throw new InvalidOperationException("The UI translation catalog is empty.");
    }
}
