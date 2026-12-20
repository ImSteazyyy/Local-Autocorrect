using Autocorrect.Core;

namespace Autocorrect.App;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly AppConfig _config;
    private readonly AutocorrectEngine _engine;
    private readonly LocalRewriteService _rewriteService;
    private readonly SecurityContextChecker _security;
    private readonly KeyboardHookService _hookService;
    private readonly PredictionOverlayForm _overlay;
    private readonly GhostTextOverlayForm _ghostOverlay;
    private readonly ReplacementPulseForm _pulse;
    private readonly System.Windows.Forms.Timer _pauseResumeTimer;

    private readonly NotifyIcon _trayIcon;
    private readonly Icon _trayActiveIcon;
    private readonly Icon _trayPausedIcon;
    private readonly ContextMenuStrip _trayMenuBridge;
    private TrayPopupWindow? _trayPopup;
    private IntPtr _trayPreviousForeground;
    private long _trayMouseDownTick;

    private DateTimeOffset? _pausedUntil;
    private string? _lastUndoneWord;
    private SettingsWindow? _settingsWindow;
    private long _predictionSeq;
    private long _activityVersion;
    private bool _learningDirty;
    private string? _pendingExcludeProcess;

    public TrayApplicationContext()
    {
        var syncCtx = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _config = ConfigStore.Load();
        UiText.SetLanguage(_config.InterfaceLanguage);

        var dictDir = System.IO.Path.Combine(AppContext.BaseDirectory, "dictionaries");
        _engine = new AutocorrectEngine(_config, dictDir);
        _rewriteService = new LocalRewriteService(_engine);
        _security = new SecurityContextChecker(_config);
        _hookService = new KeyboardHookService(_engine, _config, _security, syncCtx);
        _overlay = new PredictionOverlayForm(_config);
        _ghostOverlay = new GhostTextOverlayForm();
        _pulse = new ReplacementPulseForm(_config);

        _pauseResumeTimer = new System.Windows.Forms.Timer { Interval = 15_000 };
        _pauseResumeTimer.Tick += (_, _) =>
        {
            if (_pausedUntil is { } until && DateTimeOffset.UtcNow >= until)
                ResumeFromPause();
            SaveLearnedFeedback();
        };
        _pauseResumeTimer.Start();

        // WinForms riceve la richiesta dal tray. Il menu host viene annullato prima di disegnare.
        _trayMenuBridge = new ContextMenuStrip();
        _trayMenuBridge.Items.Add(UiText.T("Autocorrect Locale"));
        _trayMenuBridge.Opening += (_, args) =>
        {
            args.Cancel = true;
            var anchor = Cursor.Position;
            var target = Environment.TickCount64 - _trayMouseDownTick < 2000 ? _trayPreviousForeground : IntPtr.Zero;
            _trayPreviousForeground = IntPtr.Zero;
            WpfHost.EnsureInitialized();
            System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() => ShowTrayPopup(anchor, target)));
        };
        _trayActiveIcon = LoadTrayIcon("Autocorrect.TrayActive.ico");
        _trayPausedIcon = LoadTrayIcon("Autocorrect.TrayPaused.ico");
        _trayIcon = new NotifyIcon { ContextMenuStrip = _trayMenuBridge, Visible = true };
        _trayIcon.MouseDown += (_, args) =>
        {
            if (args.Button == MouseButtons.Right)
            {
                _trayPreviousForeground = NativeMethods.GetForegroundWindow();
                _trayMouseDownTick = Environment.TickCount64;
            }
        };
        _trayIcon.DoubleClick += (_, _) => OpenSettings();
        _trayIcon.BalloonTipClicked += (_, _) => AddLastUndoneToDictionary();

        _hookService.CorrectionUndone += OnCorrectionUndone;
        _hookService.CorrectionAccepted += word => _learningDirty |= _engine.RecordCorrectionFeedback(word, accepted: true);
        _hookService.PredictionUpdated += async (suggestions, selectedIdx, prefix, hwnd, tid) =>
        {
            long seq = ++_predictionSeq;
            _ghostOverlay.HideGhost();

            await Task.Delay(8);
            if (seq != _predictionSeq) return;

            var snap = _security.GetCurrentCaretSnapshot(hwnd, tid);
            bool ghostShown = false;
            if (suggestions.Count > 0 && selectedIdx >= 0 && selectedIdx < suggestions.Count)
                ghostShown = _ghostOverlay.TryShowSuffix(prefix, suggestions[selectedIdx], snap);

            if (ghostShown)
                _overlay.HideOverlay();
            else
                _overlay.ShowSuggestions(suggestions, _config.PredictionAcceptKey, snap, selectedIdx);
        };
        _hookService.PredictionDismissed += () =>
        {
            _predictionSeq++;
            _overlay.HideOverlay();
            _ghostOverlay.HideGhost();
        };
        _hookService.WordReplaced += async (hwnd, tid, origWord, corrWord, before, delimiter) =>
        {
            if (before.CaretRect.IsEmpty) return;
            long activity = _activityVersion;
            await Task.Delay(10);
            if (activity != _activityVersion || NativeMethods.GetForegroundWindow() != hwnd) return;
            var snap = _security.GetCurrentCaretSnapshot(hwnd, tid);
            var prof = _security.GetActiveProfile();
            if (prof is not null && !prof.AnimationsEnabled) return;
            _pulse.Trigger(before, snap, origWord, corrWord, delimiter);
        };
        _hookService.UserActivityOccurred += () =>
        {
            _activityVersion++;
            _pulse.CancelImmediate();
        };
        _hookService.RewriteRequested += OnRewriteRequested;
        _hookService.Start();

        RefreshTrayUi();
    }

    private void ShowTrayPopup(Point anchor, IntPtr rewriteTarget)
    {
        if (_trayPopup is { IsVisible: true })
        {
            _trayPopup.Close();
            return;
        }

        _pendingExcludeProcess = _security.CurrentProcessName;
        _hookService.ClearBuffer();
        string status = _config.Enabled ? UiText.T("Attivo in locale") : _pausedUntil is { } time
            ? $"{(UiText.UsesEnglishSamples ? "Paused until" : "In pausa fino alle")} {time.ToLocalTime():HH:mm}"
            : UiText.T("In pausa");
        string currentLanguage = _config.LanguageMode switch
        {
            LanguageMode.ItalianOnly => UiText.T("Italiano"),
            LanguageMode.EnglishOnly => UiText.T("Inglese"),
            LanguageMode.FrenchOnly => "FR",
            LanguageMode.SpanishOnly => "ES",
            _ => "IT + EN"
        };
        List<TrayEntry> entries =
        [
            new(UiText.T("Apri impostazioni"), "", OpenSettings),
            _config.Enabled
                ? new TrayEntry(UiText.T("Metti in pausa"), "", Children:
                    [new(UiText.T("15 minuti"), Execute: () => PauseFor(TimeSpan.FromMinutes(15))),
                     new(UiText.T("1 ora"), Execute: () => PauseFor(TimeSpan.FromHours(1))),
                     new(UiText.T("Fino al riavvio"), Execute: () => PauseFor(null))])
                : new TrayEntry(UiText.T("Riprendi ora"), "", ResumeFromPause),
            new(UiText.T("Lingua"), "", Detail: $"{currentLanguage}  ›", Children:
                [LanguageEntry(UiText.T("Italiano e inglese"), LanguageMode.AutoItEn),
                 LanguageEntry(UiText.T("Solo italiano"), LanguageMode.ItalianOnly),
                 LanguageEntry(UiText.T("Solo inglese"), LanguageMode.EnglishOnly),
                 LanguageEntry(UiText.T("Solo francese"), LanguageMode.FrenchOnly),
                 LanguageEntry(UiText.T("Solo spagnolo"), LanguageMode.SpanishOnly)], GroupStart: true),
            new(UiText.T("Predizione"), "", TogglePrediction, _config.PredictionEnabled ? UiText.T("Attiva") : UiText.T("In pausa")),
            new(UiText.T("Riscrivi selezione"), "", () => RewriteFromTray(rewriteTarget),
                _config.RewriteShortcut.Replace("+", " + "), Enabled: _config.RewriteEnabled && rewriteTarget != IntPtr.Zero),
            new(string.IsNullOrWhiteSpace(_pendingExcludeProcess) ? UiText.T("Escludi app corrente") : $"{(UiText.UsesEnglishSamples ? "Exclude" : "Escludi")} {_pendingExcludeProcess}",
                "", ExcludeCurrentApp, Enabled: !string.IsNullOrWhiteSpace(_pendingExcludeProcess))
        ];
        if (_lastUndoneWord is not null)
            entries.Add(new($"Proteggi «{_lastUndoneWord}»", "", AddLastUndoneToDictionary));
        entries.Add(new(UiText.T("Esci"), "", ExitApp, GroupStart: true));

        var popup = new TrayPopupWindow(status, _config.Enabled, entries);
        _trayPopup = popup;
        popup.Closed += (_, _) => { if (_trayPopup == popup) _trayPopup = null; };
        popup.ShowAt(anchor);
    }

    private TrayEntry LanguageEntry(string label, LanguageMode mode) =>
        new(label, _config.LanguageMode == mode ? "" : "", () => SetLanguage(mode));

    private void RewriteFromTray(IntPtr target)
    {
        if (target == IntPtr.Zero) return;
        NativeMethods.SetForegroundWindow(target);
        if (_security.IsCurrentContextSafe(out IntPtr foreground, out _) && foreground == target)
            OnRewriteRequested(target);
    }

    private void PauseFor(TimeSpan? duration)
    {
        _config.Enabled = false;
        _pausedUntil = duration.HasValue ? DateTimeOffset.UtcNow + duration.Value : null;
        _hookService.ClearBuffer();
        ConfigStore.Save(_config);
        RefreshTrayUi();
    }

    private void ResumeFromPause()
    {
        _pausedUntil = null;
        _config.Enabled = true;
        _hookService.ClearBuffer();
        ConfigStore.Save(_config);
        RefreshTrayUi();
    }

    private void ExcludeCurrentApp()
    {
        if (string.IsNullOrWhiteSpace(_pendingExcludeProcess))
            return;

        var p = _pendingExcludeProcess.Trim();
        if (!_config.ExcludedProcesses.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase)))
        {
            _config.ExcludedProcesses.Add(p);
            ConfigStore.Save(_config);
            _trayIcon.ShowBalloonTip(2500, UiText.T("App esclusa"), $"\"{p}\" aggiunta alle esclusioni.", ToolTipIcon.Info);
        }
    }

    private void OnRewriteRequested(IntPtr targetHwnd)
    {
        if (!_config.RewriteEnabled)
            return;

        Thread.Sleep(40);
        if (targetHwnd == IntPtr.Zero || NativeMethods.GetForegroundWindow() != targetHwnd)
            return;
        var sel = SelectionBridge.ReadSelectedText();
        if (string.IsNullOrWhiteSpace(sel.Text))
        {
            _trayIcon.ShowBalloonTip(
                2500,
                UiText.T("Nessun testo selezionato"),
                UiText.T("Seleziona prima una frase o un paragrafo, poi premi la scorciatoia di riscrittura."),
                ToolTipIcon.Info);
            return;
        }

        uint tid = targetHwnd != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(targetHwnd, out _) : 0;
        var anchorSnap = _security.GetCurrentCaretSnapshot(targetHwnd, tid);

        WpfHost.EnsureInitialized();
        var preview = new RewritePreviewWindow(_config, _rewriteService, sel.Text, targetHwnd, sel.UsedClipboardFallback, anchorSnap);
        preview.Show();
        preview.Activate();
    }

    private void OnCorrectionUndone(UndoRecord undo)
    {
        _pulse.CancelImmediate();
        var original = undo.OriginalWord.TrimEnd('.');
        if (!TokenFilter.IsEligible(original)) return;
        _lastUndoneWord = original;
        _learningDirty |= _engine.RecordCorrectionFeedback(original, accepted: false);
    }

    private void SaveLearnedFeedback()
    {
        if (!_learningDirty) return;
        try
        {
            ConfigStore.Save(_config);
            _learningDirty = false;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            // Riprova al prossimo tick senza accedere al disco dall'hook.
        }
    }

    private void AddLastUndoneToDictionary()
    {
        if (string.IsNullOrWhiteSpace(_lastUndoneWord))
            return;

        _engine.AddPersonalIgnoreWord(_lastUndoneWord);
        ConfigStore.Save(_config);
        _lastUndoneWord = null;
    }

    private void TogglePrediction()
    {
        _config.PredictionEnabled = !_config.PredictionEnabled;
        _hookService.ClearBuffer();
        ConfigStore.Save(_config);
        RefreshTrayUi();
    }

    private void SetLanguage(LanguageMode mode)
    {
        _engine.PrepareWritingLanguage(mode);
        _config.LanguageMode = mode;
        _hookService.ClearBuffer();
        ConfigStore.Save(_config);
        RefreshTrayUi();
    }

    private void OpenSettings()
    {
        WpfHost.EnsureInitialized();
        if (_settingsWindow is { IsVisible: true })
        {
            if (_settingsWindow.WindowState == System.Windows.WindowState.Minimized)
                _settingsWindow.WindowState = System.Windows.WindowState.Normal;
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_config, _engine, _rewriteService, RefreshTrayUi);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void RefreshTrayUi()
    {
        _trayIcon.Text = _config.Enabled
            ? $"{UiText.T("Autocorrect Locale")}: {UiText.T("Attivo in locale")} ({_config.LanguageMode})"
            : $"{UiText.T("Autocorrect Locale")}: {UiText.T("In pausa")}";

        UpdateTrayIcon(_config.Enabled);
    }

    private void UpdateTrayIcon(bool enabled) =>
        _trayIcon.Icon = enabled ? _trayActiveIcon : _trayPausedIcon;

    private static Icon LoadTrayIcon(string resourceName)
    {
        using var stream = typeof(TrayApplicationContext).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Risorsa icona mancante: {resourceName}");
        Size size = SystemInformation.SmallIconSize;
        using var icon = new Icon(stream, size.Width, size.Height);
        return (Icon)icon.Clone();
    }

    private void ExitApp()
    {
        SaveLearnedFeedback();
        _trayIcon.Visible = false;
        _pauseResumeTimer.Stop();
        _pauseResumeTimer.Dispose();
        _hookService.Dispose();
        _security.Dispose();
        _overlay.Dispose();
        _ghostOverlay.Dispose();
        _pulse.Dispose();
        _trayPopup?.Close();
        _trayIcon.Dispose();
        _trayActiveIcon.Dispose();
        _trayPausedIcon.Dispose();
        _trayMenuBridge.Dispose();
        System.Windows.Forms.Application.Exit();
    }

}
