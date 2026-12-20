using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Autocorrect.Core;

namespace Autocorrect.App;

internal sealed class PredictionOverlayForm : Form
{
    private readonly AppConfig _config;
    private readonly System.Windows.Forms.Timer _animTimer;

    private string _acceptKey = "Tab";
    private List<string> _items = [];
    private int _selectedIndex;
    private Point _targetLocation;
    private int _animOffsetY;
    private bool _fadingOut;

    public PredictionOverlayForm(AppConfig config)
    {
        _config = config;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Theme.Panel;
        DoubleBuffered = true;
        Size = new Size(140, 32);

        _animTimer = new System.Windows.Forms.Timer { Interval = 16 };
        _animTimer.Tick += OnAnimTick;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_TRANSPARENT (click-through)
            cp.ExStyle |= 0x08000000 | 0x00000080 | 0x00000008 | 0x00000020;
            return cp;
        }
    }

    public void ShowSuggestions(IReadOnlyList<string> suggestions, string acceptKey, CaretSnapshot snapshot, int selectedIndex = 0, bool captureOnly = false)
    {
        if (suggestions.Count == 0 || !snapshot.IsSafeTextInput ||
            (snapshot.CaretRect.IsEmpty && snapshot.FieldRect.IsEmpty))
        {
            HideOverlay();
            return;
        }

        _fadingOut = false;
        _acceptKey = acceptKey;
        _items = suggestions.ToList();
        _selectedIndex = Math.Clamp(selectedIndex, 0, _items.Count - 1);

        MeasureAndResize();
        if (captureOnly) return;
        _targetLocation = ComputeTargetLocation(snapshot);

        if (!Theme.ShouldAnimate(_config))
        {
            _animTimer.Stop();
            Location = _targetLocation;
            Opacity = 1.0;
            if (!Visible) Show();
            Invalidate();
            return;
        }

        if (!Visible)
        {
            _animOffsetY = 4;
            Opacity = 0.0;
            Location = new Point(_targetLocation.X, _targetLocation.Y + _animOffsetY);
            Show();
            _animTimer.Start();
        }
        else
        {
            Location = _targetLocation;
            Opacity = 1.0;
            Invalidate();
        }
    }

    public void HideOverlay()
    {
        if (!Visible)
            return;

        if (!Theme.ShouldAnimate(_config))
        {
            _animTimer.Stop();
            Hide();
            return;
        }

        _fadingOut = true;
        _animTimer.Start();
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        if (IsDisposed) { _animTimer.Stop(); return; }

        if (_fadingOut)
        {
            Opacity = Math.Max(0.0, Opacity - 0.18);
            if (Opacity <= 0.02)
            {
                _animTimer.Stop();
                _fadingOut = false;
                Hide();
            }
            return;
        }

        Opacity = Math.Min(1.0, Opacity + 0.18);
        if (_animOffsetY > 0)
        {
            _animOffsetY = Math.Max(0, _animOffsetY - 1);
            Location = new Point(_targetLocation.X, _targetLocation.Y + _animOffsetY);
        }

        if (Opacity >= 1.0 && _animOffsetY == 0)
            _animTimer.Stop();
    }

    private int RowHeight => _config.OverlayCompact ? 31 : 37;

    private void MeasureAndResize()
    {
        using var graphics = CreateGraphics();
        float scale = graphics.DpiX / 96f;
        int widest = _items.Max(item => (int)Math.Ceiling(graphics.MeasureString(item, Theme.FontBody).Width / scale));
        Size = new Size(
            (int)Math.Ceiling(Math.Clamp(widest + 96, 188, 360) * scale),
            (int)Math.Ceiling((12 + _items.Count * RowHeight + 23) * scale));

        var oldRegion = Region;
        using var shape = Theme.RoundedRect(new Rectangle(Point.Empty, Size), (int)Math.Round(15 * scale));
        Region = new Region(shape);
        oldRegion?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        PaintSurface(e.Graphics, Width, Height, e.Graphics.DpiX / 96f);
    }

    public Bitmap RenderForCapture(float scale)
    {
        float currentScale = DeviceDpi / 96f;
        var bitmap = new Bitmap((int)Math.Ceiling(Width * scale / currentScale), (int)Math.Ceiling(Height * scale / currentScale));
        bitmap.SetResolution(96 * scale, 96 * scale);
        using var g = Graphics.FromImage(bitmap);
        PaintSurface(g, bitmap.Width, bitmap.Height, scale);
        return bitmap;
    }

    private void PaintSurface(Graphics g, int pixelWidth, int pixelHeight, float scale)
    {
        var state = g.Save();
        g.ScaleTransform(scale, scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        int width = (int)Math.Floor(pixelWidth / scale);
        int height = (int)Math.Floor(pixelHeight / scale);
        var bounds = new Rectangle(1, 1, width - 2, height - 2);
        using var path = Theme.RoundedRect(bounds, 14);
        using var surface = new SolidBrush(Theme.Panel);
        using var edge = new Pen(Color.FromArgb(66, 66, 66));
        g.FillPath(surface, path);
        g.DrawPath(edge, path);

        using var body = new Font(Theme.FontBody.FontFamily, 14, GraphicsUnit.Pixel);
        using var hint = new Font(Theme.FontBody.FontFamily, 11, GraphicsUnit.Pixel);
        using var text = new SolidBrush(Theme.Text);
        using var muted = new SolidBrush(Theme.TextMuted);
        using var shortcut = new SolidBrush(Theme.Cyan);
        using var wordFormat = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        for (int i = 0; i < _items.Count; i++)
        {
            var row = new Rectangle(6, 6 + i * RowHeight, width - 12, RowHeight - 2);
            bool selected = i == _selectedIndex;
            if (selected)
            {
                using var selection = Theme.RoundedRect(row, 10);
                using var fill = new SolidBrush(Color.FromArgb(43, 36, 44));
                using var accent = new SolidBrush(Theme.Magenta);
                g.FillPath(fill, selection);
                g.DrawPath(edge, selection);
                g.FillRectangle(accent, row.X + 3, row.Y + 7, 2, row.Height - 14);
            }

            g.DrawString(_items[i], body, selected ? text : muted,
                new RectangleF(row.X + 12, row.Y, row.Width - (selected ? 84 : 19), row.Height), wordFormat);
            if (selected)
            {
                float keyWidth = Math.Min(70, g.MeasureString(_acceptKey, hint).Width + 10);
                var key = new Rectangle((int)(row.Right - keyWidth - 7), row.Y + (row.Height - 19) / 2, (int)keyWidth, 19);
                using var keyPath = Theme.RoundedRect(key, 5);
                g.DrawPath(edge, keyPath);
                using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(_acceptKey, hint, shortcut, key, center);
            }
        }

        string footer = _items.Count > 1 ? UiText.T("↑ ↓  Seleziona") : UiText.T("Suggerimento");
        g.DrawString(footer, hint, muted, 14, height - 21);
        g.Restore(state);
    }

    private Point ComputeTargetLocation(CaretSnapshot snapshot)
    {
        RectPx winRect = default;
        if (snapshot.Hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(snapshot.Hwnd, out var wr))
            winRect = new RectPx(wr.Left, wr.Top, wr.Right, wr.Bottom);

        Screen scr;
        if (!snapshot.CaretRect.IsEmpty)
            scr = Screen.FromPoint(new Point(snapshot.CaretRect.Left, snapshot.CaretRect.Top));
        else if (!snapshot.FieldRect.IsEmpty)
            scr = Screen.FromPoint(new Point(snapshot.FieldRect.Left, snapshot.FieldRect.Top));
        else if (snapshot.Hwnd != IntPtr.Zero)
            scr = Screen.FromHandle(snapshot.Hwnd);
        else
            scr = Screen.PrimaryScreen ?? Screen.AllScreens[0];

        var wa = scr.WorkingArea;
        var monitorRect = new RectPx(wa.Left, wa.Top, wa.Right, wa.Bottom);
        var pt = CaretPositionResolver.ResolveOverlayPosition(
            snapshot.CaretRect,
            snapshot.FieldRect,
            winRect,
            monitorRect,
            Width,
            Height);

        return new Point(pt.X, pt.Y);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _animTimer.Dispose();
        base.Dispose(disposing);
    }
}
