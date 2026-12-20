using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Autocorrect.Core;

namespace Autocorrect.App;

public partial class RewritePreviewWindow : Window
{
    private readonly AppConfig _config;
    private readonly LocalRewriteService _rewriteService;
    private readonly string _originalText;
    private readonly IntPtr _targetHwnd;
    private readonly CaretSnapshot _anchorSnapshot;
    private readonly bool _usedClipboardFallback;

    private RewriteMode _selectedMode;
    private CancellationTokenSource? _cts;

    public RewritePreviewWindow(
        AppConfig config,
        LocalRewriteService rewriteService,
        string originalText,
        IntPtr targetHwnd,
        bool usedClipboardFallback,
        CaretSnapshot anchorSnapshot = default, bool captureOnly = false)
    {
        _config = config;
        _rewriteService = rewriteService;
        _originalText = originalText;
        _targetHwnd = targetHwnd;
        _anchorSnapshot = anchorSnapshot;
        _usedClipboardFallback = usedClipboardFallback;
        _selectedMode = config.DefaultRewriteMode;

        InitializeComponent();
        RestoreWindowBounds();

        ModeGrammar.IsChecked = _selectedMode == RewriteMode.FixGrammar;
        ModeClearer.IsChecked = _selectedMode == RewriteMode.Clearer;
        ModeFormal.IsChecked = _selectedMode == RewriteMode.MoreFormal;
        ModeInformal.IsChecked = _selectedMode == RewriteMode.MoreInformal;

        SetPlainDocument(RtbBefore, _originalText);
        TxtBeforeCount.Text = $"{CountWords(_originalText)} {UiText.T("parole")}";
        TxtAfterCount.Text = UiText.T("0 parole");

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelAndClose();
            }
        };

        Closing += (_, _) =>
        {
            if (!captureOnly) SaveWindowBounds();
            _cts?.Cancel();
            _cts?.Dispose();
        };

        Loaded += async (_, _) =>
        {
            if (Theme.ShouldAnimate(_config))
            {
                Opacity = 0;
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            }
            if (!captureOnly) await RunRewriteAsync();
        };
    }

    private async void OnModeChecked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not System.Windows.Controls.RadioButton rb)
            return;

        if (Enum.TryParse<RewriteMode>(rb.Tag?.ToString(), out var mode))
        {
            _selectedMode = mode;
            await RunRewriteAsync();
        }
    }

    private async void OnRegenerateClick(object sender, RoutedEventArgs e) => await RunRewriteAsync();
    private void OnCancelClick(object sender, RoutedEventArgs e) => CancelAndClose();

    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        string finalText = new TextRange(RtbAfter.Document.ContentStart, RtbAfter.Document.ContentEnd).Text.TrimEnd('\r', '\n');
        if (string.IsNullOrWhiteSpace(finalText))
            return;

        Hide();
        SelectionBridge.ReplaceSelectedText(_targetHwnd, finalText);
        Close();
    }

    private void CancelAndClose()
    {
        _cts?.Cancel();
        Close();
    }

    public void ApplySampleForCapture(string rewrittenSample)
    {
        RenderDiff(RtbBefore, _originalText, rewrittenSample, isAfterBox: false);
        RenderDiff(RtbAfter, _originalText, rewrittenSample, isAfterBox: true);
        TxtAfterCount.Text = $"{CountWords(rewrittenSample)} {UiText.T("parole")}";
        TxtStatus.Foreground = Theme.Cyan.ToWpfBrush();
        TxtStatus.Text = $"{UiText.T("Pronto")} ({(UiText.UsesEnglishSamples ? "EN" : "IT")})";
        TxtFooterInfo.Text = $"{_config.RewriteModel} · UIA";
        BtnApply.IsEnabled = true;
        UpdateLayout();
    }

    private async Task RunRewriteAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));

        BtnApply.IsEnabled = false;
        SetPlainDocument(RtbAfter, string.Empty);
        TxtAfterCount.Text = UiText.T("0 parole");
        TxtStatus.Foreground = Theme.TextMuted.ToWpfBrush();
        TxtStatus.Text = $"{UiText.T("Elaborazione")} ({_config.RewriteModel})…";
        TxtFooterInfo.Text = _usedClipboardFallback
            ? $"{_config.RewriteModel} · Clipboard"
            : $"{_config.RewriteModel} · UIA";

        var streamProgress = new Progress<string>(partial =>
        {
            if (!IsLoaded) return;
            SetPlainDocument(RtbAfter, partial);
            TxtAfterCount.Text = $"{CountWords(partial)} {UiText.T("parole")}";
        });

        var resp = await _rewriteService.RewriteAsync(_originalText, _selectedMode, _config, _cts.Token, streamProgress);
        if (!IsLoaded) return;

        if (!resp.Success)
        {
            TxtStatus.Foreground = Theme.Magenta.ToWpfBrush();
            TxtStatus.Text = UiText.T("Non disponibile");
            SetPlainDocument(RtbAfter, resp.ErrorMessage ?? "Errore sconosciuto.");
            return;
        }

        RenderDiff(RtbBefore, _originalText, resp.RewrittenText, isAfterBox: false);
        RenderDiff(RtbAfter, _originalText, resp.RewrittenText, isAfterBox: true);
        TxtAfterCount.Text = $"{CountWords(resp.RewrittenText)} {UiText.T("parole")}";

        string langLabel = resp.DetectedLanguage.ToUpperInvariant();
        TxtStatus.Foreground = Theme.Cyan.ToWpfBrush();
        TxtStatus.Text = $"{UiText.T("Pronto")} ({langLabel}) · {resp.TotalMs} ms";
        BtnApply.IsEnabled = !string.IsNullOrWhiteSpace(resp.RewrittenText);
    }

    private static void RenderDiff(System.Windows.Controls.RichTextBox rtb, string before, string after, bool isAfterBox)
    {
        var doc = new FlowDocument();
        var para = new Paragraph { Margin = new Thickness(0) };

        var otherTokens = new HashSet<string>(
            (isAfterBox ? before : after).Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim(',', '.', ';', ':', '!', '?')),
            StringComparer.Ordinal);

        string source = isAfterBox ? after : before;
        var highlightBrush = (isAfterBox ? Theme.DiffAddedBg : Theme.DiffRemovedBg).ToWpfBrush();

        var words = source.Split(' ');
        for (int i = 0; i < words.Length; i++)
        {
            string token = words[i];
            string clean = token.Trim(',', '.', ';', ':', '!', '?', '\r', '\n');
            var run = new Run(token + (i < words.Length - 1 ? " " : string.Empty));
            if (clean.Length > 0 && !otherTokens.Contains(clean))
                run.Background = highlightBrush;

            para.Inlines.Add(run);
        }

        doc.Blocks.Add(para);
        rtb.Document = doc;
    }

    private static void SetPlainDocument(System.Windows.Controls.RichTextBox rtb, string text)
    {
        var doc = new FlowDocument();
        doc.Blocks.Add(new Paragraph(new Run(text)) { Margin = new Thickness(0) });
        rtb.Document = doc;
    }

    private static int CountWords(string text) =>
        text.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;

    private void RestoreWindowBounds()
    {
        double w = Math.Clamp(_config.RewriteWindowWidth, 440, 760);
        double h = Math.Clamp(_config.RewriteWindowHeight, 280, 560);
        Width = w;
        Height = h;

        bool hasFieldAnchor = !_anchorSnapshot.CaretRect.IsEmpty || !_anchorSnapshot.FieldRect.IsEmpty || _targetHwnd != IntPtr.Zero;
        if (hasFieldAnchor)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            RectPx winRect = default;
            if (_targetHwnd != IntPtr.Zero && NativeMethods.GetWindowRect(_targetHwnd, out var wr))
                winRect = new RectPx(wr.Left, wr.Top, wr.Right, wr.Bottom);

            var scr = _targetHwnd != IntPtr.Zero
                ? System.Windows.Forms.Screen.FromHandle(_targetHwnd)
                : (System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens[0]);
            var wa = scr.WorkingArea;
            var pt = CaretPositionResolver.ResolvePopupPosition(
                _anchorSnapshot.CaretRect,
                _anchorSnapshot.FieldRect,
                winRect,
                new RectPx(wa.Left, wa.Top, wa.Right, wa.Bottom),
                (int)w,
                (int)h);
            Left = pt.X;
            Top = pt.Y;
            return;
        }

        if (_config.RewriteWindowX != int.MinValue && _config.RewriteWindowY != int.MinValue)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            var wa = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(_config.RewriteWindowX, _config.RewriteWindowY)).WorkingArea;
            Left = Math.Clamp(_config.RewriteWindowX, wa.Left, Math.Max(wa.Left, wa.Right - w));
            Top = Math.Clamp(_config.RewriteWindowY, wa.Top, Math.Max(wa.Top, wa.Bottom - h));
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    private void SaveWindowBounds()
    {
        _config.RewriteWindowX = (int)Left;
        _config.RewriteWindowY = (int)Top;
        _config.RewriteWindowWidth = (int)Width;
        _config.RewriteWindowHeight = (int)Height;
        ConfigStore.Save(_config);
    }
}
