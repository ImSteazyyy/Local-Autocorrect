using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WpfButton = System.Windows.Controls.Button;
using WpfBrushes = System.Windows.Media.Brushes;
using SystemColors = System.Windows.SystemColors;
using WpfPoint = System.Windows.Point;

namespace Autocorrect.App;

internal sealed record TrayEntry(
    string Label, string Icon = "", Action? Execute = null, string? Detail = null,
    IReadOnlyList<TrayEntry>? Children = null, bool Enabled = true, bool GroupStart = false);

public partial class TrayPopupWindow : Window
{
    private readonly IReadOnlyList<TrayEntry> _rootEntries;
    private readonly List<WpfButton> _buttons = [];
    private readonly bool _captureOnly;
    private WpfButton? _parentRow;
    private System.Drawing.Point _anchor;
    private System.Drawing.Rectangle _workArea;
    private IntPtr _handle;
    private bool _closing;

    internal TrayPopupWindow(string status, bool active, IReadOnlyList<TrayEntry> entries, bool captureOnly = false)
    {
        _rootEntries = entries;
        _captureOnly = captureOnly;
        InitializeComponent();
        StatusLabel.Text = status;
        StatusDot.Fill = active ? (System.Windows.Media.Brush)FindResource("SignatureBrush") : WpfBrushes.Silver;

        if (SystemParameters.HighContrast)
        {
            PanelBorder.Background = SystemColors.WindowBrush;
            PanelBorder.BorderBrush = SystemColors.WindowTextBrush;
            Foreground = SystemColors.WindowTextBrush;
            StatusLabel.Foreground = SystemColors.WindowTextBrush;
        }
        Populate(_rootEntries);
    }

    internal FrameworkElement CaptureSurface => Surface;

    internal void MarkCaptureSelection()
    {
        if (_captureOnly && _buttons.Count > 0) _buttons[0].Tag = "preview-selected";
    }

    internal void ShowAt(System.Drawing.Point anchor)
    {
        _anchor = anchor;
        _workArea = Screen.FromPoint(anchor).WorkingArea;
        _handle = new WindowInteropHelper(this).EnsureHandle();

        // Sposta l'HWND ancora invisibile sul monitor di destinazione prima di leggere il suo DPI.
        SetWindowPos(_handle, IntPtr.Zero, anchor.X, anchor.Y, 0, 0, 0x0015);
        var dpi = VisualTreeHelper.GetDpi(this);
        MaxHeight = _workArea.Height / dpi.DpiScaleY;
        MaxWidth = _workArea.Width / dpi.DpiScaleX;
        SizeChanged += (_, _) => Place();
        Loaded += (_, _) =>
        {
            Place();
            _buttons.FirstOrDefault(b => b.IsEnabled)?.Focus();
        };
        Show();
        Activate();
    }

    private void Place()
    {
        if (_handle == IntPtr.Zero || ActualHeight <= 0) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        int width = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
        int x = Math.Clamp(_anchor.X - width + 15, _workArea.Left, Math.Max(_workArea.Left, _workArea.Right - width));
        int preferredY = _anchor.Y - height + 12;
        if (preferredY < _workArea.Top) preferredY = _anchor.Y - 6;
        int y = Math.Clamp(preferredY, _workArea.Top, Math.Max(_workArea.Top, _workArea.Bottom - height));
        SetWindowPos(_handle, IntPtr.Zero, x, y, 0, 0, 0x0015);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (!_captureOnly && !_closing) Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        base.OnClosing(e);
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        WpfPoint point = e.GetPosition(PanelBorder);
        if (!new Rect(PanelBorder.RenderSize).Contains(point)) { e.Handled = true; Close(); }
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape || (e.Key == Key.Left && _parentRow is not null))
        {
            if (_parentRow is not null) GoBack();
            else Close();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Right && Keyboard.FocusedElement is WpfButton row &&
            row.CommandParameter is TrayEntry { Children: not null } entry)
        {
            OpenChildren(row, entry);
            e.Handled = true;
            return;
        }

        if (e.Key is not (Key.Up or Key.Down or Key.Home or Key.End)) return;
        var enabled = _buttons.Where(button => button.IsEnabled).ToArray();
        if (enabled.Length == 0) return;
        int current = Array.IndexOf(enabled, Keyboard.FocusedElement);
        int next = e.Key switch
        {
            Key.Home => 0,
            Key.End => enabled.Length - 1,
            Key.Up => current < 0 ? enabled.Length - 1 : (current + enabled.Length - 1) % enabled.Length,
            _ => (current + 1) % enabled.Length
        };
        enabled[next].Focus();
        enabled[next].BringIntoView();
        e.Handled = true;
    }

    private void Populate(IReadOnlyList<TrayEntry> entries)
    {
        Rows.Children.Clear();
        _buttons.Clear();
        foreach (var entry in entries)
        {
            var button = new WpfButton
            {
                Style = (Style)FindResource("TrayRow"),
                IsEnabled = entry.Enabled,
                CommandParameter = entry,
                Margin = new Thickness(0, entry.GroupStart ? 7 : 0, 0, 1),
                Content = BuildRow(entry)
            };
            if (SystemParameters.HighContrast)
                button.Foreground = SystemColors.WindowTextBrush;
            AutomationProperties.SetName(button, entry.Detail is null ? entry.Label : $"{entry.Label}, {entry.Detail}");
            button.Click += (_, _) =>
            {
                if (entry.Children is not null)
                {
                    OpenChildren(button, entry);
                    return;
                }
                if (_captureOnly) return;
                if (entry.Execute == GoBack) { GoBack(); return; }
                Close();
                entry.Execute?.Invoke();
            };
            _buttons.Add(button);
            Rows.Children.Add(button);
        }
    }

    private UIElement BuildRow(TrayEntry entry)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(23) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new TextBlock { Text = entry.Icon, FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = entry.Label, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var trailing = new TextBlock
        {
            Text = entry.Detail ?? (entry.Children is null ? "" : "›"),
            FontSize = 11, Foreground = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : new SolidColorBrush(System.Windows.Media.Color.FromRgb(192, 192, 192)),
            Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(label, 1);
        Grid.SetColumn(trailing, 2);
        row.Children.Add(icon);
        row.Children.Add(label);
        row.Children.Add(trailing);
        return row;
    }

    private void OpenChildren(WpfButton parent, TrayEntry entry)
    {
        _parentRow = parent;
        Populate([new TrayEntry(UiText.T("Indietro"), "\uE72B", GoBack), ..entry.Children!]);
        _buttons.Skip(1).FirstOrDefault(button => button.IsEnabled)?.Focus();
    }

    private void GoBack()
    {
        var entry = _parentRow?.CommandParameter;
        _parentRow = null;
        Populate(_rootEntries);
        _buttons.FirstOrDefault(button => button.CommandParameter == entry)?.Focus();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
