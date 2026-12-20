using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace Autocorrect.App;

internal static class SelectionBridge
{
    public readonly record struct SelectionReadResult(string Text, bool UsedClipboardFallback);

    public static SelectionReadResult ReadSelectedText()
    {
        // 1. Tentativo preferenziale tramite UI Automation TextPattern (zero uso clipboard)
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused is not null && focused.TryGetCurrentPattern(TextPattern.Pattern, out object? patternObj)
                && patternObj is TextPattern textPattern)
            {
                var ranges = textPattern.GetSelection();
                if (ranges is { Length: > 0 })
                {
                    string selected = ranges[0].GetText(-1) ?? string.Empty;
                    if (!string.IsNullOrEmpty(selected))
                        return new SelectionReadResult(selected, UsedClipboardFallback: false);
                }
            }
        }
        catch
        {
            // Alcune app Electron/WebView non espongono TextPattern: passiamo al fallback sicuro
        }

        // 2. Fallback con copia simulata e ripristino esatto della clipboard originale
        return ReadViaClipboardFallback();
    }

    private static SelectionReadResult ReadViaClipboardFallback()
    {
        var savedFormats = CaptureClipboard();
        uint seqBefore = NativeMethods.GetClipboardSequenceNumber();

        try
        {
            SendCtrlKey('C');

            // Attesa breve fino al cambio sequenza clipboard (max ~220ms)
            for (int i = 0; i < 22; i++)
            {
                Thread.Sleep(10);
                if (NativeMethods.GetClipboardSequenceNumber() != seqBefore)
                    break;
            }

            if (NativeMethods.GetClipboardSequenceNumber() == seqBefore)
                return new SelectionReadResult(string.Empty, UsedClipboardFallback: true);

            string text = Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
            return new SelectionReadResult(text, UsedClipboardFallback: true);
        }
        catch
        {
            return new SelectionReadResult(string.Empty, UsedClipboardFallback: true);
        }
        finally
        {
            RestoreClipboard(savedFormats);
        }
    }

    public static void ReplaceSelectedText(IntPtr targetHwnd, string replacement)
    {
        if (targetHwnd != IntPtr.Zero)
        {
            NativeMethods.SetForegroundWindow(targetHwnd);
            Thread.Sleep(60);
        }

        var inputs = new List<NativeMethods.INPUT>(replacement.Length * 2);
        for (int i = 0; i < replacement.Length; i++)
        {
            char c = replacement[i];
            if (c == '\r')
            {
                if (i + 1 < replacement.Length && replacement[i + 1] == '\n')
                    i++;
                AddVk(inputs, NativeMethods.VK_RETURN);
            }
            else if (c == '\n')
            {
                AddVk(inputs, NativeMethods.VK_RETURN);
            }
            else
            {
                inputs.Add(CreateUnicodeInput(c, keyUp: false));
                inputs.Add(CreateUnicodeInput(c, keyUp: true));
            }
        }

        if (inputs.Count > 0)
        {
            var arr = inputs.ToArray();
            NativeMethods.SendInput((uint)arr.Length, arr, Marshal.SizeOf<NativeMethods.INPUT>());
        }
    }

    public static Dictionary<string, object> CaptureClipboard()
    {
        var snapshot = new Dictionary<string, object>(StringComparer.Ordinal);
        try
        {
            var dataObj = Clipboard.GetDataObject();
            if (dataObj is null)
                return snapshot;

            foreach (var format in dataObj.GetFormats(autoConvert: false))
            {
                try
                {
                    var val = dataObj.GetData(format, autoConvert: false);
                    if (val is not null)
                        snapshot[format] = val;
                }
                catch
                {
                    // Ignora singoli formati non serializzabili
                }
            }
        }
        catch
        {
            // Ignora errori transitori di apertura clipboard
        }
        return snapshot;
    }

    public static void RestoreClipboard(Dictionary<string, object> snapshot)
    {
        try
        {
            if (snapshot.Count == 0)
            {
                Clipboard.Clear();
                return;
            }

            var restored = new DataObject();
            foreach (var kv in snapshot)
            {
                try
                {
                    restored.SetData(kv.Key, autoConvert: false, kv.Value);
                }
                catch
                {
                    // Ignora formati non ripristinabili
                }
            }
            Clipboard.SetDataObject(restored, copy: true);
        }
        catch
        {
            // Ripristino best-effort se la clipboard è temporaneamente bloccata
        }
    }

    private static void SendCtrlKey(char key)
    {
        ushort vk = (ushort)char.ToUpperInvariant(key);
        var inputs = new[]
        {
            CreateVkInput(NativeMethods.VK_CONTROL, keyUp: false),
            CreateVkInput(vk, keyUp: false),
            CreateVkInput(vk, keyUp: true),
            CreateVkInput(NativeMethods.VK_CONTROL, keyUp: true)
        };
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static void AddVk(List<NativeMethods.INPUT> inputs, ushort vk)
    {
        inputs.Add(CreateVkInput(vk, keyUp: false));
        inputs.Add(CreateVkInput(vk, keyUp: true));
    }

    private static NativeMethods.INPUT CreateVkInput(ushort vk, bool keyUp) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        u = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = vk,
                wScan = 0,
                dwFlags = keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0,
                time = 0,
                dwExtraInfo = NativeMethods.OurInjectedExtraInfo
            }
        }
    };

    private static NativeMethods.INPUT CreateUnicodeInput(char ch, bool keyUp) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        u = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = 0,
                wScan = ch,
                dwFlags = NativeMethods.KEYEVENTF_UNICODE | (keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0),
                time = 0,
                dwExtraInfo = NativeMethods.OurInjectedExtraInfo
            }
        }
    };
}
