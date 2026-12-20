using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autocorrect.Core;

namespace Autocorrect.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length >= 2 && args[0].StartsWith("--capture-", StringComparison.Ordinal))
            UiText.SetLanguage(args.Length >= 4 ? args[3] : "it");

        if (args.Length >= 2 && args[0] == "--capture-ui")
        {
            float scale = args.Length >= 3 && args[2] == "125" ? 1.25f : 1f;
            CaptureUiScreenshots(args[1], scale, args.Length >= 4 ? args[3] : "it");
            return;
        }

        if (args.Length >= 2 && args[0] == "--capture-tray")
        {
            float scale = args.Length >= 3 && args[2] == "125" ? 1.25f : 1f;
            Directory.CreateDirectory(args[1]);
            WpfHost.EnsureInitialized();
            CaptureTray(Path.Combine(args[1], "tray-chiaro.png"), scale, light: true);
            CaptureTray(Path.Combine(args[1], "tray-scuro.png"), scale);
            return;
        }

        using var mutex = new Mutex(true, "AutocorrectLocal_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
            return;

        System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        ApplicationConfiguration.Initialize();
        System.Windows.Forms.Application.Run(new TrayApplicationContext());
    }

    private static void CaptureUiScreenshots(string outputDir, float scale, string language)
    {
        Directory.CreateDirectory(outputDir);
        if (Directory.EnumerateFileSystemEntries(outputDir).Any())
            throw new IOException("Usare una cartella vuota per le catture.");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(language switch
        {
            "fr" => "fr-FR",
            "es" => "es-ES",
            "en" => "en-US",
            _ => "it-IT"
        });
        WpfHost.EnsureInitialized();

        var cfg = new AppConfig
        {
            AnimationsEnabled = false,
            InterfaceLanguage = language,
            LanguageMode = language switch
            {
                "fr" => LanguageMode.FrenchOnly,
                "es" => LanguageMode.SpanishOnly,
                _ => LanguageMode.AutoItEn
            }
        };
        var dictDir = Path.Combine(AppContext.BaseDirectory, "dictionaries");
        var engine = new AutocorrectEngine(cfg, dictDir);
        var rewriteSvc = new LocalRewriteService(engine);

        var settings = new SettingsWindow(cfg, engine, rewriteSvc, () => { }, captureOnly: true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Left = -2000,
            Top = -2000
        };
        settings.Show();

        string[] sections = ["Autocorrect", "Predizione", "IA Locale", "Dizionario", "Esclusioni", "Aspetto", "Sincronizzazione"];
        foreach (var sec in sections)
        {
            settings.SelectSectionForCapture(sec);
            SaveWpfVisual(settings, Path.Combine(outputDir, $"settings_{sec.ToLowerInvariant().Replace(' ', '_')}.png"), scale);
        }
        settings.Close();

        var rewrite = new RewritePreviewWindow(
            cfg,
            rewriteSvc,
            UiText.UsesEnglishSamples ? "I am writing to let you know I will be there tomorrow." : "Ti scrivo per dirti che domani ci sono.",
            IntPtr.Zero,
            usedClipboardFallback: false, captureOnly: true)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            Left = -2000,
            Top = -2000
        };
        rewrite.Show();
        rewrite.ApplySampleForCapture(UiText.UsesEnglishSamples ? "I can confirm I will be there tomorrow." : "Ti confermo che domani ci sono.");
        SaveWpfVisual(rewrite, Path.Combine(outputDir, "rewrite_preview.png"), scale);
        rewrite.Close();

        // Cattura reali degli overlay WinForms (pill, ghost text ARGB, animazione correzione ARGB)
        var snap = new CaretSnapshot(IntPtr.Zero, IntPtr.Zero, true, new RectPx(200, 200, 202, 220), new RectPx(100, 150, 700, 300), false);
        using var pill = new PredictionOverlayForm(cfg);
        pill.ShowSuggestions(UiText.UsesEnglishSamples ? ["document", "documentation", "documents"] : ["documento", "documentazione", "documenti"], "Tab", snap, 0, captureOnly: true);
        using var prediction = pill.RenderForCapture(scale);
        prediction.Save(Path.Combine(outputDir, "overlay_pill.png"), System.Drawing.Imaging.ImageFormat.Png);

        CaptureTray(Path.Combine(outputDir, "tray.png"), scale);
        CaptureTray(Path.Combine(outputDir, "tray-popup.png"), scale, transparent: true);
        RenderRealWin32Captures(outputDir, scale);
    }

    private static void CaptureTray(string path, float scale, bool light = false, bool transparent = false)
    {
        var popup = new TrayPopupWindow(UiText.T("Attivo in locale"), true,
            [new(UiText.T("Apri impostazioni"), ""),
             new(UiText.T("Metti in pausa"), "", Children: []),
             new(UiText.T("Lingua"), "", Detail: "IT + EN  ›", Children: [], GroupStart: true),
             new(UiText.T("Predizione"), "", Detail: UiText.T("Attiva")),
             new(UiText.T("Riscrivi selezione"), "", Detail: "Ctrl + Alt + R"),
             new(UiText.T("Escludi app corrente"), ""),
             new(UiText.T("Esci"), "", GroupStart: true)],
            captureOnly: true);
        popup.MarkCaptureSelection();

        var surface = popup.CaptureSurface;
        surface.Measure(new System.Windows.Size(popup.Width, double.PositiveInfinity));
        var size = new System.Windows.Size(popup.Width, surface.DesiredSize.Height);
        surface.Arrange(new Rect(size));
        surface.UpdateLayout();

        var raw = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        raw.Render(surface);
        int[] pixels = new int[raw.PixelWidth * raw.PixelHeight];
        raw.CopyPixels(pixels, raw.PixelWidth * 4, 0);
        int lastColumn = raw.PixelWidth - 1;
        int lastRow = (raw.PixelHeight - 1) * raw.PixelWidth;
        int centerIndex = (raw.PixelHeight / 2) * raw.PixelWidth + raw.PixelWidth / 2;
        uint cornerAlpha = (uint)(pixels[0] | pixels[lastColumn] | pixels[lastRow] | pixels[^1]) >> 24;
        uint alphaBody = (uint)pixels[centerIndex] >> 24;
        if (cornerAlpha != 0 || alphaBody is < 128 or 255)
            throw new InvalidOperationException("Alfa del popup fuori dai limiti attesi.");

        if (transparent)
        {
            SavePng(raw, path);
            popup.Close();
            return;
        }

        const int width = 564, height = 468;
        var backdrop = new LinearGradientBrush(
            light ? System.Windows.Media.Color.FromRgb(251, 252, 253) : System.Windows.Media.Color.FromRgb(37, 39, 43),
            light ? System.Windows.Media.Color.FromRgb(216, 224, 234) : System.Windows.Media.Color.FromRgb(11, 12, 14),
            36);
        var scene = new DrawingVisual();
        using (var draw = scene.RenderOpen())
        {
            draw.DrawRectangle(backdrop, null, new Rect(0, 0, width, height));
            var strip = new SolidColorBrush(light ? System.Windows.Media.Color.FromArgb(36, 82, 119, 170) : System.Windows.Media.Color.FromArgb(65, 130, 143, 166));
            draw.DrawRectangle(strip, null, new Rect(0, height - 33, width, 33));
            var center = new Rect((width - size.Width) / 2, (height - size.Height) / 2, size.Width, size.Height);
            draw.DrawRectangle(new VisualBrush(surface) { Stretch = Stretch.None }, null, center);
        }
        var bitmap = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(scene);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new FileStream(path, FileMode.CreateNew);
        encoder.Save(output);
        popup.Close();
    }

    private static void RenderRealWin32Captures(string outputDir, float scale)
    {
        var bg = System.Drawing.Color.FromArgb(17, 17, 17);
        var fg = System.Drawing.Color.FromArgb(243, 243, 243);
        using var font = new System.Drawing.Font("Segoe UI", 12f * scale, System.Drawing.FontStyle.Regular);

        using var form = new System.Windows.Forms.Form
        {
            Text = "Test Editor Win32 (Control.Edit)",
            Size = new System.Drawing.Size((int)(450 * scale), (int)(112 * scale)),
            StartPosition = System.Windows.Forms.FormStartPosition.Manual,
            Location = new System.Drawing.Point(-2500, -2500),
            ShowInTaskbar = false,
            BackColor = bg,
            FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedSingle
        };
        string oldWord = UiText.UsesEnglishSamples ? "recieve" : "perche";
        string newWord = UiText.UsesEnglishSamples ? "receive" : "perché";
        using var tb = new System.Windows.Forms.TextBox
        {
            Multiline = true,
            Dock = System.Windows.Forms.DockStyle.Fill,
            BackColor = bg,
            ForeColor = fg,
            BorderStyle = System.Windows.Forms.BorderStyle.None,
            Font = font,
            Text = UiText.UsesEnglishSamples ? "Please receive the docu" : "Ciao, perché questo è un probl"
        };
        form.Controls.Add(tb);
        form.CreateControl();
        tb.CreateControl();
        tb.SelectionStart = tb.Text.Length;
        form.PerformLayout();

        // Misura posizione reale di "perché" e di "probl" dentro il TextBox Win32
        var ptPerche = tb.GetPositionFromCharIndex(tb.Text.IndexOf(newWord, StringComparison.Ordinal)); // inizio "perché"
        var lastPosition = tb.GetPositionFromCharIndex(tb.Text.Length - 1);
        int lastWidth = System.Windows.Forms.TextRenderer.MeasureText(
            tb.Text[^1..], font, System.Drawing.Size.Empty, TextFormatFlags.NoPadding).Width;
        var ptLastChar = new System.Drawing.Point(lastPosition.X + lastWidth, lastPosition.Y);
        int lineH = System.Windows.Forms.TextRenderer.MeasureText("Ag", font).Height;

        int width = System.Windows.Forms.TextRenderer.MeasureText(newWord, font).Width;
        using (var beforeFrame = ReplacementPulseForm.RenderTelegramMorphFrame(
            oldWord, newWord, font, bg, fg, width, lineH, width + 4, lineH + 2, morphInPlace: true, progress: 0f))
        using (var midFrame = ReplacementPulseForm.RenderTelegramMorphFrame(
            oldWord, newWord, font, bg, fg, width, lineH, width + 4, lineH + 2, morphInPlace: true, progress: 0.39f))
        using (var endFrame = ReplacementPulseForm.RenderTelegramMorphFrame(
            oldWord, newWord, font, bg, fg, width, lineH, width + 4, lineH + 2, morphInPlace: true, progress: 0.94f))
        using (var ghostFrame = GhostTextOverlayForm.RenderGhostBitmap(UiText.UsesEnglishSamples ? "ment" : "ema", font, lineH))
        {
            // Cattura reale dal TextBox Win32 + overlay composito alla posizione esatta del controllo
            CaptureCompositeFromControl(tb, beforeFrame, new System.Drawing.Point(ptPerche.X - 2, ptPerche.Y - 1),
                Path.Combine(outputDir, "real_win32_morph_start.png"));
            CaptureCompositeFromControl(tb, midFrame, new System.Drawing.Point(ptPerche.X - 2, ptPerche.Y - 1),
                Path.Combine(outputDir, "real_win32_morph_mid.png"));
            CaptureCompositeFromControl(tb, endFrame, new System.Drawing.Point(ptPerche.X - 2, ptPerche.Y - 1),
                Path.Combine(outputDir, "real_win32_morph_end.png"));
            CaptureCompositeFromControl(tb, ghostFrame, new System.Drawing.Point(ptLastChar.X + 1, ptLastChar.Y),
                Path.Combine(outputDir, "real_win32_ghost.png"));
        }

        form.Close();
    }

    private static void CaptureCompositeFromControl(
        System.Windows.Forms.Control ctrl,
        System.Drawing.Bitmap overlay,
        System.Drawing.Point overlayPos,
        string outputPath)
    {
        using var bmp = new System.Drawing.Bitmap(ctrl.Width, ctrl.Height);
        ctrl.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, ctrl.Width, ctrl.Height));
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.DrawImage(overlay, overlayPos);
        }
        bmp.Save(outputPath, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static void SaveWpfVisual(Window win, string filePath, float scale)
    {
        win.UpdateLayout();
        int w = (int)Math.Ceiling(win.ActualWidth * scale);
        int h = (int)Math.Ceiling(win.ActualHeight * scale);
        if (w <= 0 || h <= 0) return;

        var rtb = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render((Visual)win.Content);
        SavePng(rtb, filePath);
    }

    private static void SavePng(BitmapSource bitmap, string filePath)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var fs = new FileStream(filePath, FileMode.CreateNew);
        encoder.Save(fs);
    }
}
