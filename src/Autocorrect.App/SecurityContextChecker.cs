using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Autocorrect.Core;

namespace Autocorrect.App;

internal sealed class SecurityContextChecker : IDisposable
{
    private readonly AppConfig _config;
    private readonly object _lock = new();
    private IntPtr _cachedHwnd;
    private string? _cachedProcessName;
    private bool _cachedFullscreen;
    private long _lastProcessCheckTick;

    private volatile bool _lastIsSafeInput = true;
    private volatile IntPtr _lastUiaHwnd;
    private CaretSnapshot _lastUiaSnapshot = new(IntPtr.Zero, IntPtr.Zero, true, default, default, false);
    private readonly Dictionary<IntPtr, RectPx> _lastKnownCarets = [];
    private readonly AutoResetEvent _uiaSignal = new(false);
    private readonly Thread _uiaThread;
    private volatile bool _disposed;

    public SecurityContextChecker(AppConfig config)
    {
        _config = config;
        _uiaThread = new Thread(UiaMonitorLoop)
        {
            IsBackground = true,
            Name = "AutocorrectUiaMonitor"
        };
        _uiaThread.SetApartmentState(ApartmentState.STA);
        _uiaThread.Start();
    }

    public bool IsCurrentContextSafe(out IntPtr foregroundHwnd, out uint threadId)
    {
        foregroundHwnd = NativeMethods.GetForegroundWindow();
        if (foregroundHwnd == IntPtr.Zero)
        {
            threadId = 0;
            return false;
        }

        threadId = NativeMethods.GetWindowThreadProcessId(foregroundHwnd, out uint pid);

        // 1. Controllo composizione IME attiva
        if (IsImeComposing(foregroundHwnd))
            return false;

        // 2. Controllo processo escluso e fullscreen (con cache 250ms)
        string? procName;
        bool isFullscreen;
        long now = Environment.TickCount64;

        lock (_lock)
        {
            if (foregroundHwnd != _cachedHwnd || now - _lastProcessCheckTick > 250)
            {
                _cachedHwnd = foregroundHwnd;
                _lastProcessCheckTick = now;
                _cachedProcessName = GetProcessNameSafe(pid);
                _cachedFullscreen = CheckFullscreen(foregroundHwnd, _cachedProcessName);

                if (_lastUiaHwnd != foregroundHwnd)
                {
                    _lastIsSafeInput = !IsSensitiveWindowTitle(foregroundHwnd);
                    _uiaSignal.Set();
                }
            }
            procName = _cachedProcessName;
            isFullscreen = _cachedFullscreen;
        }

        if (ExclusionManager.IsExcluded(procName, isFullscreen, _config))
            return false;

        // 3. Controllo UI Automation IsPassword (aggiornato dal thread STA)
        _uiaSignal.Set();
        return _lastIsSafeInput;
    }

    public void TriggerUiaRefresh()
    {
        _uiaSignal.Set();
    }

    public string? CurrentProcessName
    {
        get { lock (_lock) return _cachedProcessName; }
    }

    public AppProfile? GetActiveProfile()
    {
        var fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero) return null;
        NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
        var name = GetProcessNameSafe(pid);
        return ExclusionManager.ResolveProfile(name, _config);
    }

    public CaretSnapshot GetCurrentCaretSnapshot(IntPtr foregroundHwnd, uint threadId)
    {
        // 1. Caret sincrono Win32 (veloce e preciso su Blocco note, Office, app native)
        RectPx guiCaret = default;
        var gti = new NativeMethods.GUITHREADINFO { cbSize = Marshal.SizeOf<NativeMethods.GUITHREADINFO>() };
        if (threadId != 0 && NativeMethods.GetGUIThreadInfo(threadId, ref gti)
            && gti.hwndCaret != IntPtr.Zero
            && (gti.rcCaret.Right > gti.rcCaret.Left || gti.rcCaret.Bottom > gti.rcCaret.Top))
        {
            var topLeft = new NativeMethods.POINT { X = gti.rcCaret.Left, Y = gti.rcCaret.Top };
            var bottomRight = new NativeMethods.POINT { X = gti.rcCaret.Right, Y = gti.rcCaret.Bottom };
            if (NativeMethods.ClientToScreen(gti.hwndCaret, ref topLeft)
                && NativeMethods.ClientToScreen(gti.hwndCaret, ref bottomRight))
            {
                guiCaret = new RectPx(topLeft.X, topLeft.Y, Math.Max(topLeft.X + 2, bottomRight.X), Math.Max(topLeft.Y + 14, bottomRight.Y));
            }
        }

        lock (_lock)
        {
            var snap = _lastUiaSnapshot;
            bool sameHwnd = snap.Hwnd == foregroundHwnd;

            if (!guiCaret.IsEmpty)
            {
                RememberCaret(foregroundHwnd, guiCaret);
                return new CaretSnapshot(foregroundHwnd, gti.hwndCaret, sameHwnd ? snap.IsSafeTextInput : _lastIsSafeInput, guiCaret, sameHwnd ? snap.FieldRect : default, false);
            }

            if (sameHwnd && !snap.CaretRect.IsEmpty)
                return snap;

            if (sameHwnd && !snap.FieldRect.IsEmpty)
            {
                _lastKnownCarets.TryGetValue(foregroundHwnd, out var cachedCaret);
                return new CaretSnapshot(foregroundHwnd, IntPtr.Zero, snap.IsSafeTextInput, cachedCaret, snap.FieldRect, true);
            }

            _lastKnownCarets.TryGetValue(foregroundHwnd, out var lastCaret);
            return new CaretSnapshot(foregroundHwnd, IntPtr.Zero, _lastIsSafeInput, lastCaret, default, true);
        }
    }

    private void RememberCaret(IntPtr hwnd, RectPx rect)
    {
        if (hwnd == IntPtr.Zero || rect.IsEmpty) return;
        if (_lastKnownCarets.Count > 16)
            _lastKnownCarets.Clear();
        _lastKnownCarets[hwnd] = rect;
    }

    private void UiaMonitorLoop()
    {
        while (!_disposed)
        {
            _uiaSignal.WaitOne(160);
            if (_disposed) break;

            try
            {
                var hwnd = NativeMethods.GetForegroundWindow();
                if (hwnd == IntPtr.Zero)
                {
                    _lastIsSafeInput = false;
                    continue;
                }

                AutomationElement? focused = null;
                try
                {
                    focused = AutomationElement.FocusedElement;
                }
                catch
                {
                    Thread.Sleep(30);
                    try { focused = AutomationElement.FocusedElement; } catch { focused = null; }
                }

                if (focused is null)
                {
                    bool safeTitle = !IsSensitiveWindowTitle(hwnd);
                    _lastIsSafeInput = safeTitle;
                    _lastUiaHwnd = hwnd;
                    lock (_lock) { _lastUiaSnapshot = new CaretSnapshot(hwnd, IntPtr.Zero, safeTitle, default, default, true); }
                    continue;
                }

                bool isPassword = focused.Current.IsPassword;
                var ct = focused.Current.ControlType;
                bool isNonText = IsNonTextControlType(ct);
                bool safe = !isPassword && !isNonText;

                RectPx fieldRect = ToRectPx(focused.Current.BoundingRectangle);
                RectPx caretRect = default;

                if (safe && focused.TryGetCurrentPattern(TextPattern.Pattern, out object? patternObj) && patternObj is TextPattern tp)
                {
                    try
                    {
                        var sel = tp.GetSelection();
                        if (sel is { Length: > 0 })
                        {
                            var rects = sel[0].GetBoundingRectangles();
                            if (rects is { Length: > 0 })
                                caretRect = ToRectPx(rects[^1]);
                        }
                    }
                    catch
                    {
                        // Alcune app non espongono GetBoundingRectangles
                    }
                }

                _lastIsSafeInput = !isPassword;
                _lastUiaHwnd = hwnd;

                lock (_lock)
                {
                    if (!caretRect.IsEmpty)
                        RememberCaret(hwnd, caretRect);
                    _lastUiaSnapshot = new CaretSnapshot(hwnd, IntPtr.Zero, safe, caretRect, fieldRect, caretRect.IsEmpty);
                }
            }
            catch
            {
                var hwnd = NativeMethods.GetForegroundWindow();
                bool safeTitle = hwnd != IntPtr.Zero && !IsSensitiveWindowTitle(hwnd);
                _lastIsSafeInput = safeTitle;
                lock (_lock) { _lastUiaSnapshot = new CaretSnapshot(hwnd, IntPtr.Zero, safeTitle, default, default, true); }
            }
        }
    }

    private static bool IsNonTextControlType(ControlType ct) =>
        ct == ControlType.Button
        || ct == ControlType.CheckBox
        || ct == ControlType.RadioButton
        || ct == ControlType.Slider
        || ct == ControlType.ScrollBar
        || ct == ControlType.Menu
        || ct == ControlType.MenuItem
        || ct == ControlType.ToolBar
        || ct == ControlType.Tab
        || ct == ControlType.TabItem
        || ct == ControlType.TreeItem
        || ct == ControlType.ListItem
        || ct == ControlType.Hyperlink
        || ct == ControlType.Image;

    private static RectPx ToRectPx(System.Windows.Rect r)
    {
        if (r.IsEmpty || double.IsInfinity(r.Width) || double.IsInfinity(r.Height) || r.Width <= 0 || r.Height <= 0)
            return default;
        return new RectPx((int)r.Left, (int)r.Top, (int)r.Right, (int)r.Bottom);
    }

    private static bool IsSensitiveWindowTitle(IntPtr hwnd)
    {
        var sb = new System.Text.StringBuilder(256);
        if (NativeMethods.GetWindowText(hwnd, sb, sb.Capacity) <= 0)
            return false;

        var title = sb.ToString();
        return title.Contains("password", StringComparison.OrdinalIgnoreCase)
            || title.Contains("passphrase", StringComparison.OrdinalIgnoreCase)
            || title.Contains("sicurezza di windows", StringComparison.OrdinalIgnoreCase)
            || title.Contains("windows security", StringComparison.OrdinalIgnoreCase)
            || title.Contains("credential", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsImeComposing(IntPtr hwnd)
    {
        try
        {
            IntPtr hImc = NativeMethods.ImmGetContext(hwnd);
            if (hImc == IntPtr.Zero)
                return false;

            try
            {
                int compLen = NativeMethods.ImmGetCompositionStringW(hImc, NativeMethods.GCS_COMPSTR, IntPtr.Zero, 0);
                return compLen > 0;
            }
            finally
            {
                NativeMethods.ImmReleaseContext(hwnd, hImc);
            }
        }
        catch
        {
            return false;
        }
    }

    private static string? GetProcessNameSafe(uint pid)
    {
        if (pid == 0) return null;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    private static bool CheckFullscreen(IntPtr hwnd, string? processName)
    {
        if (string.Equals(processName, "explorer", StringComparison.OrdinalIgnoreCase))
            return false;

        // Le finestre normali con barra del titolo (anche massimizzate con taskbar auto-hide) non sono giochi fullscreen
        long style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE).ToInt64();
        if ((style & NativeMethods.WS_CAPTION) == NativeMethods.WS_CAPTION)
            return false;

        if (!NativeMethods.GetWindowRect(hwnd, out var rect))
            return false;

        var screen = Screen.FromHandle(hwnd);
        var bounds = screen.Bounds;
        return rect.Left <= bounds.Left
            && rect.Top <= bounds.Top
            && rect.Right >= bounds.Right
            && rect.Bottom >= bounds.Bottom;
    }

    public void Dispose()
    {
        _disposed = true;
        _uiaSignal.Set();
    }
}
