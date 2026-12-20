using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using Autocorrect.Core;

namespace Autocorrect.App;

/// <summary>
/// Ghost text grigio inline tramite layered window ARGB (zero alone ClearType).
/// Attivo SOLO quando caret Win32 e font reale (WM_GETFONT) sono affidabili.
/// </summary>
internal sealed class GhostTextOverlayForm : Form
{
    public GhostTextOverlayForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Size = new Size(10, 20);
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

    public bool TryShowSuffix(string prefix, string fullSuggestion, CaretSnapshot snapshot)
    {
        if (!snapshot.IsSafeTextInput || snapshot.IsElectronFallback
            || snapshot.CaretRect.IsEmpty
            || snapshot.CaretControlHwnd == IntPtr.Zero
            || string.IsNullOrEmpty(prefix)
            || !fullSuggestion.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || fullSuggestion.Length <= prefix.Length)
        {
            HideGhost();
            return false;
        }

        // Ottieni il font reale del campo: se non disponibile, nascondi ghost text per evitare disallineamenti
        using var fieldFont = TryGetControlFont(snapshot.CaretControlHwnd);
        if (fieldFont is null)
        {
            HideGhost();
            return false;
        }

        string suffix = fullSuggestion[prefix.Length..];
        using var bmp = RenderGhostBitmap(suffix, fieldFont, snapshot.CaretRect.Height);
        Size = bmp.Size;

        // Allinea esattamente in alto a y = 0 per corrispondere alla cella riga Win32
        var loc = new Point(snapshot.CaretRect.Left + 1, snapshot.CaretRect.Top);
        Location = loc;

        if (!Visible)
            Show();

        LayeredWindowHelper.ApplyBitmap(this, bmp, loc, opacity: 255);
        return true;
    }

    public void HideGhost()
    {
        if (Visible)
            Hide();
    }

    private static Font? TryGetControlFont(IntPtr controlHwnd)
    {
        try
        {
            IntPtr hFont = NativeMethods.SendMessage(controlHwnd, NativeMethods.WM_GETFONT, IntPtr.Zero, IntPtr.Zero);
            if (hFont == IntPtr.Zero)
                return null;
            return Font.FromHfont(hFont);
        }
        catch
        {
            return null;
        }
    }

    public static Bitmap RenderGhostBitmap(string suffix, Font font, int minHeight)
    {
        using var probe = new Bitmap(1, 1, PixelFormat.Format32bppPArgb);
        using var gp = Graphics.FromImage(probe);
        gp.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var sz = gp.MeasureString(suffix, font, PointF.Empty, StringFormat.GenericTypographic);

        int w = Math.Max(8, (int)Math.Ceiling(sz.Width) + 4);
        int h = Math.Max(minHeight + 3, (int)Math.Ceiling(sz.Height) + 3);

        var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        using var brush = new SolidBrush(Color.FromArgb(228, 166, 166, 166));
        g.DrawString(suffix, font, brush, 1f, 0f, StringFormat.GenericTypographic);
        var underline = new Rectangle(1, h - 2, Math.Max(2, w - 4), 1);
        using var accent = new SolidBrush(Theme.Cyan);
        g.FillRectangle(accent, underline);
        return bmp;
    }
}
