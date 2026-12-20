using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Autocorrect.Core;

namespace Autocorrect.App;

/// <summary>
/// Animazione correzione stile Telegram (~300 ms):
/// - Quando caret, font (WM_GETFONT) e sfondo reale del campo sono affidabili:
///   maschera la parola con lo sfondo reale del campo, mantiene fermo il prefisso comune
///   e anima in-place solo le lettere modificate nello stesso font/colore del campo + underline ciano sottile.
/// - Altrimenti: sola underline ciano discreta, senza fingere morph.
/// </summary>
internal sealed class ReplacementPulseForm : Form
{
    private readonly AppConfig _config;
    private readonly System.Windows.Forms.Timer _timer;

    private string _originalWord = string.Empty;
    private string _correctedWord = string.Empty;
    private Font? _fieldFont;
    private Color _fieldBg = Color.FromArgb(24, 24, 28);
    private Color _fieldFg = Color.FromArgb(245, 245, 247);
    private int _wordWidth = 56;
    private int _rowHeight = 20;
    private Point _currentLoc;
    private int _frameIndex;
    private const int TotalFrames = 8; // ~128 ms a 16ms/frame

    public ReplacementPulseForm(AppConfig config)
    {
        _config = config;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Size = new Size(120, 28);

        _timer = new System.Windows.Forms.Timer { Interval = 16 };
        _timer.Tick += OnAnimTick;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_TRANSPARENT
            cp.ExStyle |= 0x00080000 | 0x08000000 | 0x00000080 | 0x00000008 | 0x00000020;
            return cp;
        }
    }

    public void Trigger(CaretSnapshot before, CaretSnapshot after, string originalWord, string correctedWord, string delimiter)
    {
        CancelImmediate();
        if (!Theme.ShouldAnimate(_config) || !before.IsSafeTextInput || !after.IsSafeTextInput ||
            before.IsElectronFallback || after.IsElectronFallback ||
            before.CaretRect.IsEmpty || after.CaretRect.IsEmpty ||
            before.CaretControlHwnd == IntPtr.Zero || before.CaretControlHwnd != after.CaretControlHwnd ||
            before.CaretRect.Top != after.CaretRect.Top ||
            originalWord.Length is < 2 or > 32 || correctedWord.Length is < 2 or > 32 ||
            delimiter.Length != 1 || !originalWord.All(char.IsLetter) || !correctedWord.All(char.IsLetter))
            return;

        _fieldFont?.Dispose();
        _fieldFont = TryGetControlFont(after.CaretControlHwnd);
        if (_fieldFont is null || !TrySampleFieldColors(after.CaretRect, out _fieldBg, out _fieldFg))
            return;

        int previousWidth = MeasureWordWidth(originalWord, _fieldFont);
        _wordWidth = MeasureWordWidth(correctedWord, _fieldFont);
        int start = before.CaretRect.Left - previousWidth;
        int delimiterWidth = MeasureWordWidth(correctedWord + delimiter, _fieldFont) - _wordWidth;
        if (Math.Abs(after.CaretRect.Left - delimiterWidth - _wordWidth - start) > 3)
            return;

        _rowHeight = after.CaretRect.Height;
        Size = new Size(Math.Max(previousWidth, _wordWidth) + 4, _rowHeight + 2);
        _currentLoc = new Point(start - 2, after.CaretRect.Top - 1);
        var footprint = new Rectangle(_currentLoc, Size);
        var monitor = Screen.FromPoint(_currentLoc).WorkingArea;
        if (!monitor.Contains(footprint))
            return;

        _originalWord = originalWord;
        _correctedWord = correctedWord;
        _frameIndex = 0;
        Location = _currentLoc;
        Show();
        RenderCurrentFrame();
        _timer.Start();
    }

    public void CancelImmediate()
    {
        _timer.Stop();
        _originalWord = string.Empty;
        _correctedWord = string.Empty;
        if (Visible)
            Hide();
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        if (IsDisposed) { _timer.Stop(); return; }
        _frameIndex++;
        if (_frameIndex >= TotalFrames)
        {
            CancelImmediate();
            return;
        }
        RenderCurrentFrame();
    }

    private void RenderCurrentFrame()
    {
        float progress = _frameIndex / (float)TotalFrames;
        using var bmp = RenderTelegramMorphFrame(
            _originalWord,
            _correctedWord,
            _fieldFont,
            _fieldBg,
            _fieldFg,
            _wordWidth,
            _rowHeight,
            Size.Width,
            Size.Height,
            true,
            progress);

        LayeredWindowHelper.ApplyBitmap(this, bmp, _currentLoc, opacity: 255);
    }

    public static Bitmap RenderTelegramMorphFrame(
        string originalWord,
        string correctedWord,
        Font? fieldFont,
        Color fieldBg,
        Color fieldFg,
        int wordWidth,
        int rowHeight,
        int canvasWidth,
        int canvasHeight,
        bool morphInPlace,
        float progress)
    {
        var bmp = new Bitmap(Math.Max(8, canvasWidth), Math.Max(6, canvasHeight), PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        if (!morphInPlace || fieldFont is null)
            return bmp;

        int sharedPrefix = 0;
        int minLength = Math.Min(originalWord.Length, correctedWord.Length);
        while (sharedPrefix < minLength && originalWord[sharedPrefix] == correctedWord[sharedPrefix])
            sharedPrefix++;

        int sharedSuffix = 0;
        while (sharedSuffix < minLength - sharedPrefix &&
               originalWord[^(sharedSuffix + 1)] == correctedWord[^(sharedSuffix + 1)])
            sharedSuffix++;

        string prefix = correctedWord[..sharedPrefix];
        string oldLetters = originalWord[sharedPrefix..(originalWord.Length - sharedSuffix)];
        string newLetters = correctedWord[sharedPrefix..(correctedWord.Length - sharedSuffix)];
        if (oldLetters == newLetters)
            return bmp;

        float x = 2 + MeasureStringExact(g, prefix, fieldFont);
        float oldWidth = MeasureStringExact(g, oldLetters, fieldFont);
        float newWidth = MeasureStringExact(g, newLetters, fieldFont);
        if (sharedSuffix > 0 && Math.Abs(oldWidth - newWidth) > 1.5)
            return bmp;

        var segment = new RectangleF(x, 1, Math.Max(1f, Math.Max(oldWidth, newWidth)), rowHeight);
        float phase = Math.Clamp(progress / 0.80f, 0, 1);
        float reveal = phase * phase * (3 - 2 * phase);
        int fade = (int)(255 * (1 - Math.Clamp((progress - 0.78f) / 0.22f, 0, 1)));
        using var wash = new SolidBrush(Color.FromArgb(fade, fieldBg));
        using var ink = new SolidBrush(Color.FromArgb(fade, fieldFg));
        g.FillRectangle(wash, segment);

        float split = segment.Left + segment.Width * reveal;
        g.SetClip(new RectangleF(split, segment.Y, Math.Max(0, segment.Right - split), segment.Height));
        g.DrawString(oldLetters, fieldFont, ink, x, segment.Y, StringFormat.GenericTypographic);
        g.SetClip(new RectangleF(segment.Left, segment.Y, Math.Max(0, split - segment.Left), segment.Height));
        g.DrawString(newLetters, fieldFont, ink, x, segment.Y, StringFormat.GenericTypographic);
        g.ResetClip();

        return bmp;
    }

    private static bool TrySampleFieldColors(RectPx caretRect, out Color bgColor, out Color fgColor)
    {
        bgColor = default;
        fgColor = default;
        IntPtr hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero)
            return false;

        try
        {
            // Campiona un punto vuoto subito a destra del caret (sfondo reale del campo)
            uint raw = GetPixel(hdc, caretRect.Right + 5, caretRect.Top + Math.Max(2, caretRect.Height / 2));
            if (raw == 0xFFFFFFFF)
                return false;

            int r = (int)(raw & 0xFF);
            int g = (int)((raw >> 8) & 0xFF);
            int b = (int)((raw >> 16) & 0xFF);
            bgColor = Color.FromArgb(255, r, g, b);

            double luminance = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
            fgColor = luminance > 0.55 ? Color.FromArgb(24, 24, 27) : Color.FromArgb(245, 245, 247);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    private static float MeasureStringExact(Graphics g, string text, Font font) =>
        g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic).Width;

    private static int MeasureWordWidth(string word, Font font)
    {
        using var probe = new Bitmap(1, 1, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(probe);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        return (int)Math.Ceiling(MeasureStringExact(g, word, font));
    }

    private static Font? TryGetControlFont(IntPtr controlHwnd)
    {
        try
        {
            IntPtr hFont = NativeMethods.SendMessage(controlHwnd, NativeMethods.WM_GETFONT, IntPtr.Zero, IntPtr.Zero);
            return hFont == IntPtr.Zero ? null : Font.FromHfont(hFont);
        }
        catch
        {
            return null;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int nXPos, int nYPos);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _fieldFont?.Dispose();
        }
        base.Dispose(disposing);
    }
}
