using System.IO;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media.Animation;
using Key = System.Windows.Input.Key;
using Autocorrect.Core;

namespace Autocorrect.App;

public partial class SettingsWindow : Window
{
    private readonly AppConfig _config;
    private readonly AutocorrectEngine _engine;
    private readonly LocalRewriteService _rewriteService;
    private readonly Action _onConfigSaved;

    private readonly List<string> _allIgnore = [];
    private readonly List<string> _allReplacements = [];
    private readonly List<string> _allExcluded = [];
    private string? _lastBackupPath;
    private bool _resetLearningPending;
    private readonly bool _captureOnly;
    private string _previewSuffix = "";
    private bool _previewList;
    private bool _previewReplaying;

    public SettingsWindow(AppConfig config, AutocorrectEngine engine, LocalRewriteService rewriteService, Action onConfigSaved, bool captureOnly = false)
    {
        _captureOnly = captureOnly;
        _config = config;
        _engine = engine;
        _rewriteService = rewriteService;
        _onConfigSaved = onConfigSaved;

        InitializeComponent();
        LoadFromConfig();
        OnDemoGhost(this, new RoutedEventArgs());
    }

    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not System.Windows.Controls.RadioButton rb)
            return;

        string section = rb.Name switch
        {
            nameof(NavPredizione) => "Predizione",
            nameof(NavIaLocale) => "IA Locale",
            nameof(NavDizionario) => "Dizionario",
            nameof(NavEsclusioni) => "Esclusioni",
            nameof(NavAspetto) => "Aspetto",
            nameof(NavSync) => "Sincronizzazione",
            _ => "Autocorrect"
        };
        TxtHeaderTitle.Text = UiText.T(section);
        TxtHeaderDescription.Text = section switch
        {
            "Predizione" => UiText.T("Scegli come ricevere e accettare i suggerimenti."),
            "IA Locale" => UiText.T("Confronta e riscrivi una selezione con Ollama."),
            "Dizionario" => UiText.T("Gestisci le tue parole e le sostituzioni personali."),
            "Esclusioni" => UiText.T("Scegli in quali app interviene Autocorrect."),
            "Aspetto" => UiText.T("Personalizza l’aspetto dei suggerimenti e il movimento."),
            "Sincronizzazione" => UiText.T("Trasferisci dizionario e preferenze in una cartella scelta da te."),
            _ => UiText.T("Regola come Autocorrect interviene mentre scrivi.")
        };
        SettingsScroll.ScrollToTop();

        PageAutocorrect.Visibility = section == "Autocorrect" ? Visibility.Visible : Visibility.Collapsed;
        PagePredizione.Visibility = section == "Predizione" ? Visibility.Visible : Visibility.Collapsed;
        PageIaLocale.Visibility = section == "IA Locale" ? Visibility.Visible : Visibility.Collapsed;
        PageDizionario.Visibility = section == "Dizionario" ? Visibility.Visible : Visibility.Collapsed;
        PageEsclusioni.Visibility = section == "Esclusioni" ? Visibility.Visible : Visibility.Collapsed;
        PageAspetto.Visibility = section == "Aspetto" ? Visibility.Visible : Visibility.Collapsed;
        PageSincronizzazione.Visibility = section == "Sincronizzazione" ? Visibility.Visible : Visibility.Collapsed;

        if (section == "IA Locale" && !_captureOnly)
            _ = RefreshOllamaStatusAsync();
        else if (section == "Aspetto")
            RefreshAppearancePreview();
        else if (section == "Sincronizzazione")
            RefreshSyncStatusText();
    }

    private void OnEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (TxtEngineSummary is not null)
            RefreshEngineSummary();
    }

    private void RefreshEngineSummary()
    {
        bool active = ChkEnabled.IsChecked == true;
        StatusDot.Fill = active ? Theme.Text.ToWpfBrush() : Theme.TextMuted.ToWpfBrush();
        TxtSidebarStatus.Text = active ? UiText.T("Elabora su questo PC") : UiText.T("In pausa");
        TxtEngineSummary.Text = active ? UiText.T("Attivo in locale") : UiText.T("In pausa");
        OnPreviewLanguageChanged(this, null);
    }

    private void OnPreviewLanguageChanged(object sender, SelectionChangedEventArgs? e)
    {
        if (TxtLanguageSummary is null || TxtDictionarySummary is null || CmbLanguage is null) return;
        TxtLanguageSummary.Text = (CmbLanguage.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? UiText.T("Italiano e inglese");
        TxtDictionarySummary.Text = CmbLanguage.SelectedIndex switch
        {
            1 => $"{_engine.ItalianCoverageCount:N0} IT",
            2 => $"{_engine.EnglishCoverageCount:N0} EN",
            3 => $"{_engine.GetAdditionalCoverage(LanguageMode.FrenchOnly):N0} FR",
            4 => $"{_engine.GetAdditionalCoverage(LanguageMode.SpanishOnly):N0} ES",
            _ => $"{_engine.ItalianCoverageCount:N0} IT / {_engine.EnglishCoverageCount:N0} EN"
        };
    }

    private void SelectPreviewButton(System.Windows.Controls.Button selected)
    {
        foreach (var button in new[] { DemoGhost, DemoSuggestions, DemoCorrection })
        {
            if (button == selected)
                button.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "SelectionBrushDark");
            else
                button.ClearValue(System.Windows.Controls.Control.BackgroundProperty);
        }
    }

    private string PreviewSample => _config.LanguageMode switch
    {
        LanguageMode.FrenchOnly => "Merci beau",
        LanguageMode.SpanishOnly => "Por favor, confir",
        LanguageMode.ItalianOnly => "Ti mando i docu",
        LanguageMode.EnglishOnly => "Please confir",
        _ => UiText.T("Ti mando i docu")
    };

    private void OnDemoGhost(object sender, RoutedEventArgs e)
    {
        SelectPreviewButton(DemoGhost);
        _previewList = false;
        _previewReplaying = false;
        TxtLivePreview.Text = PreviewSample;
        OnLivePreviewChanged(this, null);
    }

    private void OnDemoSuggestions(object sender, RoutedEventArgs e)
    {
        SelectPreviewButton(DemoSuggestions);
        _previewList = true;
        TxtLivePreview.Text = PreviewSample;
        OnLivePreviewChanged(this, null);
    }

    private void OnDemoCorrection(object sender, RoutedEventArgs e)
    {
        SelectPreviewButton(DemoCorrection);
        _previewList = false;
        if (UiText.UsesEnglishSamples)
        {
            TxtLivePreview.Text = "Please receive";
            ShowPreviewCorrection("Please rec", true, "ei", "ve");
        }
        else
        {
            TxtLivePreview.Text = "Dimmi perché";
            ShowPreviewCorrection("Dimmi perch", true);
        }
    }

    private void ShowPreviewCorrection(string prefix, bool animate, string replacement = "é", string suffix = "")
    {
        _previewSuffix = "";
        TxtLiveResult.Inlines.Clear();
        _previewReplaying = true;
        TxtLiveResult.Inlines.Add(prefix);
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(Theme.Text.R, Theme.Text.G, Theme.Text.B));
        var inserted = new Run(replacement) { Foreground = brush };
        TxtLiveResult.Inlines.Add(inserted);
        TxtLiveResult.Inlines.Add(suffix);
        if (animate && Theme.ShouldAnimate(_config))
            brush.BeginAnimation(System.Windows.Media.Brush.OpacityProperty, new DoubleAnimation(0.1, 1.0, TimeSpan.FromMilliseconds(130)));
        TxtPreviewHint.Text = UiText.T("La correzione cambia solo la lettera finale.");
    }

    private void OnLivePreviewSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_previewReplaying) OnLivePreviewChanged(sender, null);
    }

    private void OnLivePreviewChanged(object sender, TextChangedEventArgs? e)
    {
        if (TxtLiveResult is null || TxtLivePreview is null || TxtPreviewHint is null) return;
        _previewReplaying = false;
        var text = TxtLivePreview.Text;
        var measured = new System.Windows.Media.FormattedText(text,
            System.Globalization.CultureInfo.CurrentUICulture, TxtLivePreview.FlowDirection,
            new System.Windows.Media.Typeface(TxtLivePreview.FontFamily, TxtLivePreview.FontStyle, TxtLivePreview.FontWeight, TxtLivePreview.FontStretch),
            TxtLivePreview.FontSize, Theme.Text.ToWpfBrush(), System.Windows.Media.VisualTreeHelper.GetDpi(TxtLivePreview).PixelsPerDip);
        bool showInline = TxtLivePreview.ActualWidth <= 0 || measured.WidthIncludingTrailingWhitespace < TxtLivePreview.ActualWidth - 8;
        TxtLivePreview.Foreground = showInline ? System.Windows.Media.Brushes.Transparent : Theme.Text.ToWpfBrush();
        TxtLiveResult.Visibility = showInline ? Visibility.Visible : Visibility.Hidden;
        var prefix = text.Split(' ').Last();
        var choices = prefix.Length >= 2 ? _engine.Predict(prefix) : [];
        _previewSuffix = choices.FirstOrDefault() is { } word && word.Length > prefix.Length ? word[prefix.Length..] : "";
        TxtLiveResult.Inlines.Clear();
        TxtLiveResult.Inlines.Add(text);
        if (!_previewList && _previewSuffix.Length > 0 && showInline)
        {
            var ghost = new Run(_previewSuffix) { Foreground = Theme.TextMuted.ToWpfBrush() };
            var underline = new System.Windows.TextDecoration
            {
                Location = TextDecorationLocation.Underline,
                Pen = new System.Windows.Media.Pen((System.Windows.Media.Brush)FindResource("SignatureBrush"), 1)
            };
            ghost.TextDecorations = new TextDecorationCollection { underline };
            TxtLiveResult.Inlines.Add(ghost);
        }
        ImgLiveSuggestions.Visibility = _previewList && choices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ImgLiveSuggestions.Visibility == Visibility.Visible)
            ImgLiveSuggestions.Source = RenderPredictionPreview(choices);
        TxtPreviewHint.Text = _previewSuffix.Length > 0 ? UiText.T("Tab accetta il completamento.") : UiText.T("Prova «Ti mando i docu» o «Dimmi perche».");
    }

    private void OnLivePreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Tab && _previewSuffix.Length > 0 && TxtLivePreview.CaretIndex == TxtLivePreview.Text.Length &&
            System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.None)
        {
            TxtLivePreview.AppendText(_previewSuffix + " ");
            TxtLivePreview.CaretIndex = TxtLivePreview.Text.Length;
            e.Handled = true;
        }
        else if (e.Key == Key.Space && TxtLivePreview.Text.EndsWith(" perche", StringComparison.Ordinal) &&
                 TxtLivePreview.CaretIndex == TxtLivePreview.Text.Length && ChkEnabled.IsChecked == true)
        {
            string prefix = TxtLivePreview.Text[..^1];
            TxtLivePreview.Text = prefix + "é ";
            TxtLivePreview.CaretIndex = TxtLivePreview.Text.Length;
            ShowPreviewCorrection(prefix, true);
            e.Handled = true;
        }
    }

    private async Task RefreshOllamaStatusAsync()
    {
        string ep = TxtEndpoint.Text.Trim();
        string model = TxtModel.Text.Trim();
        TxtOllamaStatus.Foreground = Theme.TextMuted.ToWpfBrush();
        TxtOllamaStatus.Text = $"{(UiText.UsesEnglishSamples ? "Checking" : "Verifica locale su")} {ep}…";

        var (ok, models, err) = await _rewriteService.CheckAvailabilityAsync(ep);
        if (!IsLoaded) return;

        if (!ok)
        {
            TxtOllamaStatus.Foreground = Theme.Magenta.ToWpfBrush();
            TxtOllamaStatus.Text = UiText.UsesEnglishSamples ? "Local Ollama is unavailable." : err ?? "Ollama locale non raggiungibile.";
            return;
        }

        bool hasModel = models.Any(m => string.Equals(m, model, StringComparison.OrdinalIgnoreCase));
        TxtOllamaStatus.Foreground = hasModel ? Theme.Cyan.ToWpfBrush() : Theme.TextMuted.ToWpfBrush();
        TxtOllamaStatus.Text = hasModel
            ? (UiText.UsesEnglishSamples ? $"Ollama is running. Model '{model}' is ready." : $"Ollama attivo · Modello '{model}' pronto.")
            : (UiText.UsesEnglishSamples ? $"Model '{model}' was not found. Available: {string.Join(", ", models.Take(5))}" : $"Modello '{model}' non trovato. Disponibili: {string.Join(", ", models.Take(5))}");
    }

    private void OnDensityPreviewChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && PageAspetto.IsVisible) RefreshAppearancePreview();
    }

    private void RefreshAppearancePreview()
    {
        int count = Math.Clamp(CmbMaxSuggestions.SelectedIndex + 1, 1, 3);
        ImgAppearancePrediction.Source = RenderPredictionPreview((UiText.UsesEnglishSamples ? new[] { "document", "documentation", "documents" } : new[] { "documento", "documentazione", "documenti" })[..count]);
        ImgAppearanceCorrection.Source = RenderCorrectionPreview(1f);
    }

    private BitmapImage RenderPredictionPreview(IReadOnlyList<string> suggestions)
    {
        string shortcut = CmbAcceptKey.SelectedIndex switch
        {
            1 => "Ctrl+Space",
            2 => "Right",
            _ => "Tab"
        };
        var settings = new AppConfig
        {
            OverlayCompact = CmbOverlayDensity.SelectedIndex == 1,
            AnimationsEnabled = false
        };
        using var popup = new PredictionOverlayForm(settings);
        var caret = new CaretSnapshot(IntPtr.Zero, IntPtr.Zero, true, new RectPx(10, 10, 12, 30), default, false);
        popup.ShowSuggestions(suggestions, shortcut, caret, captureOnly: true);
        float scale = (float)System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        using var bitmap = popup.RenderForCapture(scale);
        return ToPreviewImage(bitmap);
    }

    private async void OnReplayAppearanceCorrection(object sender, RoutedEventArgs e)
    {
        var replay = (System.Windows.Controls.Button)sender;
        replay.IsEnabled = false;
        try
        {
            if (Theme.ShouldAnimate(new AppConfig { AnimationsEnabled = ChkAnimations.IsChecked == true }))
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (timer.ElapsedMilliseconds < 130 && IsLoaded && PageAspetto.IsVisible)
                {
                    ImgAppearanceCorrection.Source = RenderCorrectionPreview((float)(timer.Elapsed.TotalMilliseconds / 130));
                    await Task.Delay(16);
                }
            }
            if (IsLoaded) ImgAppearanceCorrection.Source = RenderCorrectionPreview(1f);
        }
        finally
        {
            replay.IsEnabled = true;
        }
    }

    private BitmapImage RenderCorrectionPreview(float progress)
    {
        string prefix = UiText.UsesEnglishSamples ? "Please " : "Dimmi ";
        string original = UiText.UsesEnglishSamples ? "recieve" : "perche";
        string corrected = UiText.UsesEnglishSamples ? "receive" : "perché";
        float scale = (float)System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        var background = Drawing.Color.FromArgb(8, 8, 8);
        using var font = new Drawing.Font(Theme.FontBody.FontFamily, 19 * scale, Drawing.FontStyle.Regular, Drawing.GraphicsUnit.Pixel);
        using var scene = new Drawing.Bitmap((int)(210 * scale), (int)(38 * scale));
        scene.SetResolution(96 * scale, 96 * scale);
        using var graphics = Drawing.Graphics.FromImage(scene);
        using var text = new Drawing.SolidBrush(Theme.Text);
        graphics.Clear(background);
        graphics.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        var format = Drawing.StringFormat.GenericTypographic;
        float wordX = 4 + graphics.MeasureString(prefix, font, Drawing.PointF.Empty, format).Width;
        int wordWidth = (int)Math.Ceiling(graphics.MeasureString(corrected, font, Drawing.PointF.Empty, format).Width);
        int rowHeight = (int)Math.Ceiling(font.GetHeight(graphics));
        graphics.DrawString(prefix + corrected, font, text, 4, 5, format);
        if (progress < 1)
        {
            using var frame = ReplacementPulseForm.RenderTelegramMorphFrame(
                original, corrected, font, background, Theme.Text, wordWidth, rowHeight, wordWidth + 4, rowHeight + 2, true, progress);
            graphics.DrawImageUnscaled(frame, (int)wordX - 2, 4);
        }
        return ToPreviewImage(scene);
    }

    private static BitmapImage ToPreviewImage(Drawing.Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, Drawing.Imaging.ImageFormat.Png);
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void OnDictSearchChanged(object sender, TextChangedEventArgs e) => RefreshLists();
    private void OnExclSearchChanged(object sender, TextChangedEventArgs e) => RefreshLists();

    private void OnAddIgnoreClick(object sender, RoutedEventArgs e)
    {
        var w = TxtNewIgnore.Text.Trim();
        if (w.Length > 0 && !_allIgnore.Any(x => string.Equals(x, w, StringComparison.OrdinalIgnoreCase)))
        {
            _allIgnore.Add(w);
            TxtNewIgnore.Clear();
            RefreshLists();
        }
    }

    private void OnRemoveIgnoreClick(object sender, RoutedEventArgs e)
    {
        if (LstIgnore.SelectedItem is string s)
        {
            _allIgnore.RemoveAll(x => string.Equals(x, s, StringComparison.Ordinal));
            RefreshLists();
        }
    }

    private void OnAddRepClick(object sender, RoutedEventArgs e)
    {
        var f = TxtRepFrom.Text.Trim();
        var t = TxtRepTo.Text.Trim();
        if (f.Length > 0 && t.Length > 0)
        {
            _allReplacements.RemoveAll(x => x.StartsWith(f + " -> ", StringComparison.OrdinalIgnoreCase));
            _allReplacements.Add($"{f} -> {t}");
            TxtRepFrom.Clear();
            TxtRepTo.Clear();
            RefreshLists();
        }
    }

    private void OnRemoveRepClick(object sender, RoutedEventArgs e)
    {
        if (LstReplacements.SelectedItem is string s)
        {
            _allReplacements.Remove(s);
            RefreshLists();
        }
    }

    private void OnAddExcludedClick(object sender, RoutedEventArgs e)
    {
        var p = TxtNewExcluded.Text.Trim();
        if (p.Length > 0 && !_allExcluded.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase)))
        {
            _allExcluded.Add(p);
            TxtNewExcluded.Clear();
            RefreshLists();
        }
    }

    private void OnRemoveExcludedClick(object sender, RoutedEventArgs e)
    {
        if (LstExcluded.SelectedItem is string s)
        {
            _allExcluded.RemoveAll(x => string.Equals(x, s, StringComparison.OrdinalIgnoreCase));
            RefreshLists();
        }
    }

    private void RefreshLists()
    {
        var qd = TxtDictSearch.Text.Trim();
        LstIgnore.ItemsSource = _allIgnore.Where(x => qd.Length == 0 || x.Contains(qd, StringComparison.OrdinalIgnoreCase)).ToList();
        LstReplacements.ItemsSource = _allReplacements.Where(x => qd.Length == 0 || x.Contains(qd, StringComparison.OrdinalIgnoreCase)).ToList();

        var qe = TxtExclSearch.Text.Trim();
        LstExcluded.ItemsSource = _allExcluded.Where(x => qe.Length == 0 || x.Contains(qe, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void LoadFromConfig()
    {
        ChkEnabled.IsChecked = _config.Enabled;
        CmbInterfaceLanguage.SelectedItem = CmbInterfaceLanguage.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => Equals(item.Tag, _config.InterfaceLanguage));
        if (CmbInterfaceLanguage.SelectedItem is null)
            CmbInterfaceLanguage.SelectedIndex = 0;
        ChkLearning.IsChecked = _config.LearnFromCorrections;
        BtnResetLearning.IsEnabled = _config.CorrectionVotes.Count > 0 && !_resetLearningPending;
        StatusDot.Fill = _config.Enabled ? Theme.Cyan.ToWpfBrush() : Theme.TextMuted.ToWpfBrush();
        TxtSidebarStatus.Text = _config.Enabled ? UiText.T("Locale attivo") : UiText.T("In pausa");

        CmbLanguage.SelectedIndex = _config.LanguageMode switch
        {
            LanguageMode.AutoItEn => 0,
            LanguageMode.ItalianOnly => 1,
            LanguageMode.EnglishOnly => 2,
            LanguageMode.FrenchOnly => 3,
            LanguageMode.SpanishOnly => 4,
            _ => 0
        };
        RefreshEngineSummary();
        ChkAutoStart.IsChecked = _config.AutoStartWithWindows;

        ChkPrediction.IsChecked = _config.PredictionEnabled;
        CmbAcceptKey.SelectedIndex = _config.PredictionAcceptKey switch
        {
            "Ctrl+Space" => 1,
            "Right" => 2,
            _ => 0
        };
        CmbMaxSuggestions.SelectedIndex = Math.Clamp(_config.PredictionMaxSuggestions, 1, 3) - 1;

        ChkRewrite.IsChecked = _config.RewriteEnabled;
        CmbRewriteShortcut.SelectedIndex = _config.RewriteShortcut switch
        {
            "Ctrl+Shift+R" => 1,
            "Ctrl+Alt+W" => 2,
            _ => 0
        };
        TxtEndpoint.Text = _config.RewriteEndpoint;
        TxtModel.Text = _config.RewriteModel;
        CmbRewriteMode.SelectedIndex = Math.Clamp((int)_config.DefaultRewriteMode, 0, 3);

        ChkExclTerminals.IsChecked = _config.ExcludeTerminals;
        ChkExclEditors.IsChecked = _config.ExcludeCodeEditors;
        ChkExclPasswords.IsChecked = _config.ExcludePasswordManagers;
        ChkExclFullscreen.IsChecked = _config.ExcludeFullscreenGames;

        ChkFixSpaceAfterPunct.IsChecked = _config.FixSpaceAfterPunctuation;
        ChkFixDoubleSpace.IsChecked = _config.FixDoubleSpace;
        ChkFixSpaceBeforePunct.IsChecked = _config.FixSpaceBeforePunctuation;
        ChkFixSpaceAfterApostrophe.IsChecked = _config.FixSpaceAfterApostrophe;
        ChkFixSplitMerged.IsChecked = _config.FixSplitMergedWords;

        ProfilesList.ItemsSource = _config.AppProfiles.Select(p => new AppProfile
        {
            Name = p.Name,
            AutocorrectEnabled = p.AutocorrectEnabled,
            PredictionEnabled = p.PredictionEnabled,
            AnimationsEnabled = p.AnimationsEnabled,
            RewriteEnabled = p.RewriteEnabled
        }).ToList();

        ChkAnimations.IsChecked = _config.AnimationsEnabled;
        CmbOverlayDensity.SelectedIndex = _config.OverlayCompact ? 1 : 0;

        _allIgnore.Clear();
        _allIgnore.AddRange(_config.PersonalIgnoreWords);
        _allReplacements.Clear();
        _allReplacements.AddRange(_config.CustomReplacements.Select(kv => $"{kv.Key} -> {kv.Value}"));
        _allExcluded.Clear();
        _allExcluded.AddRange(_config.ExcludedProcesses);

        ChkSyncEnabled.IsChecked = _config.SyncEnabled;
        TxtSyncFolder.Text = _config.SyncFolderPath;
        RefreshSyncStatusText();

        RefreshLists();
    }

    private void OnSyncToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        RefreshSyncStatusText();
    }

    private void RefreshSyncStatusText(string? overrideMsg = null)
    {
        if (!string.IsNullOrEmpty(overrideMsg))
        {
            TxtSyncStatus.Text = overrideMsg;
            return;
        }

        string state = ChkSyncEnabled.IsChecked == true ? "Sincronizzazione attiva" : "Sincronizzazione disattivata";
        string last = _config.LastSyncUtc is { } dt
            ? dt.ToLocalTime().ToString("dd/MM/yyyy HH:mm")
            : "mai eseguita";
        TxtSyncStatus.Foreground = Theme.TextMuted.ToWpfBrush();
        TxtSyncStatus.Text = UiText.UsesEnglishSamples
            ? $"Sync {(_config.SyncEnabled ? "on" : "off")} · Last sync: {(_config.LastSyncUtc is null ? "never" : last)}"
            : $"{state} · Ultima sync: {last}";
    }

    private void OnBrowseSyncFolderClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Seleziona cartella sincronizzata" };
        if (dlg.ShowDialog(this) == true)
            TxtSyncFolder.Text = dlg.FolderName;
    }

    private void OnSyncNowClick(object sender, RoutedEventArgs e)
    {
        _config.SyncEnabled = ChkSyncEnabled.IsChecked == true;
        _config.SyncFolderPath = TxtSyncFolder.Text.Trim();
        var res = SyncService.SyncWithFolder(_config, PwdSync.Password);
        HandleSyncResult(res);
    }

    private void OnExportSyncClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Esporta impostazioni cifrate",
            Filter = UiText.UsesEnglishSamples ? "Encrypted sync file (*.enc)|*.enc" : "File sync cifrato (*.enc)|*.enc",
            FileName = SyncService.DefaultSyncFileName
        };
        if (dlg.ShowDialog(this) != true) return;

        var res = SyncService.ExportToFile(_config, dlg.FileName, PwdSync.Password);
        HandleSyncResult(res);
    }

    private void OnImportSyncClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Importa impostazioni cifrate",
            Filter = UiText.UsesEnglishSamples ? "Encrypted sync file (*.enc)|*.enc|All files (*.*)|*.*" : "File sync cifrato (*.enc)|*.enc|Tutti i file (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;

        var res = SyncService.ImportFromFile(_config, dlg.FileName, PwdSync.Password);
        HandleSyncResult(res);
        if (res.Success)
            LoadFromConfig();
    }

    private void OnUndoImportClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_lastBackupPath))
            return;

        if (SyncService.RestoreBackup(_lastBackupPath, _config))
        {
            _engine.RebuildIgnoreSet();
            ConfigStore.Save(_config);
            _onConfigSaved();
            LoadFromConfig();
            BtnUndoImport.IsEnabled = false;
            _lastBackupPath = null;
            TxtSyncStatus.Foreground = Theme.Cyan.ToWpfBrush();
            TxtSyncStatus.Text = UiText.UsesEnglishSamples ? "Import undone. Previous settings restored." : "Import annullato: configurazione precedente ripristinata dal backup.";
        }
    }

    private void OnDisableSyncClick(object sender, RoutedEventArgs e)
    {
        ChkSyncEnabled.IsChecked = false;
        _config.SyncEnabled = false;
        ConfigStore.Save(_config);
        RefreshSyncStatusText("Sincronizzazione disattivata.");
    }

    private void HandleSyncResult(SyncOperationResult res)
    {
        TxtSyncStatus.Foreground = res.Success ? Theme.Cyan.ToWpfBrush() : Theme.Magenta.ToWpfBrush();
        TxtSyncStatus.Text = res.Message;

        if (!string.IsNullOrEmpty(res.BackupFilePath))
        {
            _lastBackupPath = res.BackupFilePath;
            BtnUndoImport.IsEnabled = true;
        }

        if (res.Success && res.ConfigModified)
        {
            _engine.RebuildIgnoreSet();
            ConfigStore.Save(_config);
            _onConfigSaved();
            LoadFromConfig();
        }
    }

    private void OnResetLearningClick(object sender, RoutedEventArgs e)
    {
        _resetLearningPending = true;
        BtnResetLearning.Content = UiText.T("Azzera al salvataggio");
        BtnResetLearning.IsEnabled = false;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var ep = TxtEndpoint.Text.Trim();
        if (!LocalRewriteService.IsLoopbackEndpoint(ep))
        {
            System.Windows.MessageBox.Show(UiText.UsesEnglishSamples ? "The endpoint must use a loopback address, such as 127.0.0.1 or localhost." : "Endpoint non valido: è consentito solo 127.0.0.1 o localhost.", UiText.T("IA Locale"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            ep = "http://127.0.0.1:11434";
        }

        _config.Enabled = ChkEnabled.IsChecked == true;
        _config.InterfaceLanguage = (CmbInterfaceLanguage.SelectedItem as ComboBoxItem)?.Tag as string ?? "system";
        UiText.SetLanguage(_config.InterfaceLanguage);
        _config.LearnFromCorrections = ChkLearning.IsChecked == true;
        if (_resetLearningPending)
            _config.CorrectionVotes.Clear();
        if (_resetLearningPending || !_config.LearnFromCorrections)
            _engine.ClearSessionLearning();
        _config.LanguageMode = CmbLanguage.SelectedIndex switch
        {
            1 => LanguageMode.ItalianOnly,
            2 => LanguageMode.EnglishOnly,
            3 => LanguageMode.FrenchOnly,
            4 => LanguageMode.SpanishOnly,
            _ => LanguageMode.AutoItEn
        };
        _engine.PrepareWritingLanguage(_config.LanguageMode);
        _config.AutoStartWithWindows = ChkAutoStart.IsChecked == true;

        _config.PredictionEnabled = ChkPrediction.IsChecked == true;
        _config.PredictionAcceptKey = (CmbAcceptKey.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Tab";
        _config.PredictionMaxSuggestions = Math.Clamp(CmbMaxSuggestions.SelectedIndex + 1, 1, 3);

        _config.RewriteEnabled = ChkRewrite.IsChecked == true;
        _config.RewriteShortcut = (CmbRewriteShortcut.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Ctrl+Alt+R";
        _config.RewriteEndpoint = ep;
        _config.RewriteModel = string.IsNullOrWhiteSpace(TxtModel.Text) ? "qwen2.5:7b" : TxtModel.Text.Trim();
        _config.DefaultRewriteMode = (RewriteMode)Math.Clamp(CmbRewriteMode.SelectedIndex, 0, 3);

        _config.ExcludeTerminals = ChkExclTerminals.IsChecked == true;
        _config.ExcludeCodeEditors = ChkExclEditors.IsChecked == true;
        _config.ExcludePasswordManagers = ChkExclPasswords.IsChecked == true;
        _config.ExcludeFullscreenGames = ChkExclFullscreen.IsChecked == true;

        _config.FixSpaceAfterPunctuation = ChkFixSpaceAfterPunct.IsChecked == true;
        _config.FixDoubleSpace = ChkFixDoubleSpace.IsChecked == true;
        _config.FixSpaceBeforePunctuation = ChkFixSpaceBeforePunct.IsChecked == true;
        _config.FixSpaceAfterApostrophe = ChkFixSpaceAfterApostrophe.IsChecked == true;
        _config.FixSplitMergedWords = ChkFixSplitMerged.IsChecked == true;

        if (ProfilesList.ItemsSource is List<AppProfile> editedProfiles)
            _config.AppProfiles = editedProfiles;

        _config.AnimationsEnabled = ChkAnimations.IsChecked == true;
        _config.OverlayCompact = CmbOverlayDensity.SelectedIndex == 1;
        _config.SyncEnabled = ChkSyncEnabled.IsChecked == true;
        _config.SyncFolderPath = TxtSyncFolder.Text.Trim();
        _config.ConfigUpdatedAtUtc = DateTimeOffset.UtcNow;

        _config.PersonalIgnoreWords = _allIgnore.ToList();
        _config.CustomReplacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _allReplacements)
        {
            var parts = item.Split("->", 2);
            if (parts.Length == 2)
                _config.CustomReplacements[parts[0].Trim()] = parts[1].Trim();
        }
        _config.ExcludedProcesses = _allExcluded.ToList();

        _engine.RebuildIgnoreSet();
        StartupManager.SetAutoStart(_config.AutoStartWithWindows);
        ConfigStore.Save(_config);
        _onConfigSaved();
        Close();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    public void SelectSectionForCapture(string section)
    {
        switch (section)
        {
            case "Autocorrect": NavAutocorrect.IsChecked = true; break;
            case "Predizione": NavPredizione.IsChecked = true; break;
            case "IA Locale": NavIaLocale.IsChecked = true; break;
            case "Dizionario": NavDizionario.IsChecked = true; break;
            case "Esclusioni": NavEsclusioni.IsChecked = true; break;
            case "Aspetto": NavAspetto.IsChecked = true; break;
            case "Sincronizzazione": NavSync.IsChecked = true; break;
        }
        UpdateLayout();
    }
}

internal static class ColorWpfExtensions
{
    public static System.Windows.Media.SolidColorBrush ToWpfBrush(this System.Drawing.Color c) =>
        new(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B));
}
