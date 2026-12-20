using System.Windows;

namespace Autocorrect.App;

internal static class WpfHost
{
    private static bool _initialized;

    public static void EnsureInitialized()
    {
        if (_initialized)
            return;

        if (System.Windows.Application.Current is null)
        {
            var app = new System.Windows.Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
            var uri = new Uri("pack://application:,,,/AutocorrectLocal;component/ThemeResources.xaml", UriKind.Absolute);
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = uri });
            UiText.Apply(app.Resources);
        }

        _initialized = true;
    }
}
