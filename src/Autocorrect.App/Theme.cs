using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Autocorrect.Core;

namespace Autocorrect.App;

internal static class Theme
{
    public static readonly Color Bg = ColorTranslator.FromHtml("#000000");
    public static readonly Color Panel = ColorTranslator.FromHtml("#171717");
    public static readonly Color PanelAlt = ColorTranslator.FromHtml("#222222");
    public static readonly Color Border = ColorTranslator.FromHtml("#333333");
    public static readonly Color Text = ColorTranslator.FromHtml("#F3F3F3");
    public static readonly Color TextMuted = ColorTranslator.FromHtml("#B5B5B5");
    public static readonly Color Cyan = ColorTranslator.FromHtml("#52E6F4");
    public static readonly Color Magenta = ColorTranslator.FromHtml("#E97ACB");
    public static readonly Color DiffAddedBg = Color.FromArgb(21, 48, 51);
    public static readonly Color DiffRemovedBg = Color.FromArgb(54, 35, 50);

    public static Font FontTitle { get; } = CreateFont(15.5f, FontStyle.Bold);     // ~21px
    public static Font FontSection { get; } = CreateFont(11.5f, FontStyle.Bold);   // ~15-16px
    public static Font FontBody { get; } = CreateFont(10f, FontStyle.Regular);     // ~13-14px
    public static Font FontBodyBold { get; } = CreateFont(10f, FontStyle.Bold);
    public static Font FontMicro { get; } = CreateFont(8.5f, FontStyle.Regular);   // ~11-12px

    private static Font CreateFont(float sizePt, FontStyle style)
    {
        try
        {
            return new Font("Segoe UI Variable Text", sizePt, style);
        }
        catch
        {
            return new Font("Segoe UI", sizePt, style);
        }
    }

    public static bool ShouldAnimate(AppConfig config)
    {
        if (!config.AnimationsEnabled || !SystemInformation.UIEffectsEnabled)
            return false;

        bool clientAnim = true;
        if (SystemParametersInfo(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, ref clientAnim, 0))
            return clientAnim;

        return true;
    }

    public static void EnableDarkTitleBar(IntPtr hwnd)
    {
        int useDark = 1;
        _ = DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref useDark, sizeof(int));
        int round = 2;
        _ = DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
    }

    public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Button CreateActionButton(string text, bool primary = false)
    {
        var btn = new Button
        {
            Text = text,
            FlatStyle = FlatStyle.Flat,
            Height = 32,
            MinimumSize = new Size(88, 32),
            AutoSize = true,
            Padding = new Padding(10, 0, 10, 0),
            Font = FontBodyBold,
            Cursor = Cursors.Hand,
            BackColor = primary ? Cyan : PanelAlt,
            ForeColor = primary ? Bg : Text
        };
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.BorderColor = primary ? Cyan : Border;
        btn.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(40, 228, 255) : Color.FromArgb(40, 40, 46);
        return btn;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref bool pvParam, uint fWinIni);
}

internal sealed class DarkToggleSwitch : CheckBox
{
    public DarkToggleSwitch()
    {
        AutoSize = false;
        Size = new Size(44, 24);
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Panel);

        var track = new Rectangle(1, 2, 40, 20);
        using var path = Theme.RoundedRect(track, 10);
        using var fill = new SolidBrush(Checked ? Theme.Cyan : Theme.PanelAlt);
        using var pen = new Pen(Checked ? Theme.Cyan : Theme.Border, 1f);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);

        int knobX = Checked ? 22 : 4;
        var knob = new Rectangle(knobX, 5, 14, 14);
        using var knobBrush = new SolidBrush(Checked ? Theme.Bg : Theme.TextMuted);
        g.FillEllipse(knobBrush, knob);
    }
}

internal sealed class DarkCardPanel : Panel
{
    public DarkCardPanel()
    {
        BackColor = Theme.Panel;
        Padding = new Padding(16);
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Theme.RoundedRect(rect, 10);
        using var pen = new Pen(Theme.Border, 1f);
        g.DrawPath(pen, path);
    }
}
