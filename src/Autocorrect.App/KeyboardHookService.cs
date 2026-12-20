using System.Runtime.InteropServices;
using System.Text;
using Autocorrect.Core;

namespace Autocorrect.App;

internal sealed class KeyboardHookService : IDisposable
{
    private readonly AutocorrectEngine _engine;
    private readonly AppConfig _config;
    private readonly SecurityContextChecker _security;
    private readonly SynchronizationContext _uiSync;

    private readonly NativeMethods.LowLevelProc _kbdProc;
    private readonly NativeMethods.LowLevelProc _mouseProc;
    private IntPtr _kbdHookId = IntPtr.Zero;
    private IntPtr _mouseHookId = IntPtr.Zero;

    private readonly StringBuilder _wordBuffer = new(64);
    private IntPtr _lastHwnd = IntPtr.Zero;
    private UndoRecord? _lastUndo;
    private bool _deadKeyPending;
    private int _openCodeTicks;
    private int _pendingCodeTicks;
    private string? _previousWord;
    private bool _lastCharWasSpace;
    private bool _lastCharWasWordBeforeSpace;
    private char _pendingPunctuationAfterWord;
    private string _lastWordBeforeSpace = string.Empty;
    private IReadOnlyList<string> _currentSuggestions = [];
    private int _selectedSuggestionIndex;
    private string _activePredictionPrefix = string.Empty;
    private volatile bool _predictionVisible;

    public event Action<UndoRecord>? UndoAvailableChanged;
    public event Action<UndoRecord>? CorrectionUndone;
    public event Action<string>? CorrectionAccepted;
    public event Action<IReadOnlyList<string>, int, string, IntPtr, uint>? PredictionUpdated;
    public event Action? PredictionDismissed;
    public event Action<IntPtr>? RewriteRequested;
    public event Action<IntPtr, uint, string, string, CaretSnapshot, string>? WordReplaced;
    public event Action? UserActivityOccurred;

    public UndoRecord? LastUndo => _lastUndo;

    public KeyboardHookService(AutocorrectEngine engine, AppConfig config, SecurityContextChecker security, SynchronizationContext uiSync)
    {
        _engine = engine;
        _config = config;
        _security = security;
        _uiSync = uiSync;
        _kbdProc = KeyboardHookCallback;
        _mouseProc = MouseHookCallback;
    }

    public void Start()
    {
        IntPtr hMod = NativeMethods.GetModuleHandle(null);
        _kbdHookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _kbdProc, hMod, 0);
        _mouseHookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseProc, hMod, 0);
    }

    public void ClearBuffer()
    {
        _wordBuffer.Clear();
        _lastUndo = null;
        _deadKeyPending = false;
        _openCodeTicks = 0;
        _pendingCodeTicks = 0;
        _previousWord = null;
        _pendingPunctuationAfterWord = '\0';
        _lastCharWasSpace = false;
        _lastCharWasWordBeforeSpace = false;
        _lastWordBeforeSpace = string.Empty;
        DismissPrediction();
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == NativeMethods.WM_LBUTTONDOWN
            || wParam == NativeMethods.WM_RBUTTONDOWN
            || wParam == NativeMethods.WM_MOUSEWHEEL))
        {
            ClearBuffer();
            _uiSync.Post(_ => UserActivityOccurred?.Invoke(), null);
            _security.TriggerUiaRefresh();
        }
        return NativeMethods.CallNextHookEx(_mouseHookId, nCode, wParam, lParam);
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0 || !_config.Enabled)
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);

        if (wParam != NativeMethods.WM_KEYDOWN && wParam != NativeMethods.WM_SYSKEYDOWN)
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);

        var hookStruct = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);

        // 1. Ignora sempre i tasti iniettati (anti-loop)
        if ((hookStruct.flags & NativeMethods.LLKHF_INJECTED) != 0
            || (hookStruct.flags & NativeMethods.LLKHF_LOWER_IL_INJECTED) != 0
            || hookStruct.dwExtraInfo == NativeMethods.OurInjectedExtraInfo)
        {
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }

        // Controlla cambio finestra
        IntPtr fg = NativeMethods.GetForegroundWindow();
        if (fg != _lastHwnd)
        {
            _lastHwnd = fg;
            ClearBuffer();
        }

        ushort vk = (ushort)hookStruct.vkCode;

        // Modificatori puri (Shift, Ctrl, Alt, CapsLock)
        if (vk is NativeMethods.VK_SHIFT or NativeMethods.VK_CONTROL or NativeMethods.VK_MENU or NativeMethods.VK_CAPITAL
            || vk is 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C)
        {
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }

        bool ctrlDown = (NativeMethods.GetKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0;
        bool altDown = (NativeMethods.GetKeyState(NativeMethods.VK_MENU) & 0x8000) != 0;
        bool shiftDown = (NativeMethods.GetKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;

        // Scorciatoia riscrittura IA locale (es. Ctrl+Alt+R) - solo su contesto sicuro e profilo abilitato
        if (_config.RewriteEnabled && IsRewriteShortcut(vk, ctrlDown, altDown, shiftDown))
        {
            var prof = _security.GetActiveProfile();
            if (prof is not null && !prof.RewriteEnabled)
                return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);

            if (_security.IsCurrentContextSafe(out IntPtr rwHwnd, out _))
            {
                _wordBuffer.Clear();
                DismissPrediction();
                _uiSync.Post(_ => RewriteRequested?.Invoke(rwHwnd), null);
                return new IntPtr(1);
            }
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }

        // Accettazione predizione con Tab o scorciatoia configurabile SOLO se un suggerimento è visibile
        if (_predictionVisible && _currentSuggestions.Count > 0 && IsAcceptShortcut(vk, ctrlDown, altDown))
        {
            int idx = Math.Clamp(_selectedSuggestionIndex, 0, _currentSuggestions.Count - 1);
            var chosen = _currentSuggestions[idx];
            var prefix = _activePredictionPrefix;
            _wordBuffer.Clear();
            DismissPrediction();
            _uiSync.Post(_ =>
            {
                ApplyPrediction(prefix, chosen);
            }, null);
            return new IntPtr(1);
        }

        // Navigazione tra alternative della pill con Frecce Su/Giù quando ci sono più suggerimenti
        if (_predictionVisible && _currentSuggestions.Count > 1 && !ctrlDown && !altDown
            && (vk == NativeMethods.VK_DOWN || vk == NativeMethods.VK_UP))
        {
            _selectedSuggestionIndex = vk == NativeMethods.VK_DOWN
                ? (_selectedSuggestionIndex + 1) % _currentSuggestions.Count
                : (_selectedSuggestionIndex - 1 + _currentSuggestions.Count) % _currentSuggestions.Count;

            IntPtr navHwnd = fg;
            uint navTid = NativeMethods.GetWindowThreadProcessId(navHwnd, out _);
            var list = _currentSuggestions;
            int sel = _selectedSuggestionIndex;
            string pfx = _activePredictionPrefix;
            _uiSync.Post(_ => PredictionUpdated?.Invoke(list, sel, pfx, navHwnd, navTid), null);
            return new IntPtr(1);
        }

        // Se Ctrl o Alt sono premuti (escluso AltGr = Ctrl+Alt su layout IT per @, #, ecc.), gestiamo scorciatoie
        if (ctrlDown && !altDown)
        {
            ClearBuffer();
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }

        // Esc chiude subito il suggerimento se visibile
        if (vk == NativeMethods.VK_ESCAPE)
        {
            bool wasVisible = _predictionVisible;
            ClearBuffer();
            if (wasVisible)
            {
                return new IntPtr(1);
            }
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }

        // Backspace immediato dopo una correzione: annulla esattamente la correzione!
        if (vk == NativeMethods.VK_BACK)
        {
            if (_lastUndo is { } undo && (DateTimeOffset.UtcNow - undo.Timestamp).TotalSeconds <= 15 &&
                _security.IsCurrentContextSafe(out IntPtr undoHwnd, out _) && undoHwnd == fg)
            {
                ClearBuffer();
                _uiSync.Post(_ =>
                {
                    if (NativeMethods.GetForegroundWindow() == undoHwnd) ApplyUndo(undo);
                }, null);
                return new IntPtr(1); // Consuma questo Backspace
            }

            if (_wordBuffer.Length > 0)
                _wordBuffer.Length--;
            _deadKeyPending = false;

            if (_wordBuffer.Length >= 2 && _security.IsCurrentContextSafe(out IntPtr bkHwnd, out uint bkTid))
                UpdatePrediction(bkHwnd, bkTid);
            else
                DismissPrediction();

            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }

        // Continuare a scrivere nello stesso campo conferma implicitamente la correzione.
        var pendingAcceptance = _lastUndo;
        _lastUndo = null;

        // Tasti di navigazione o cancellazione invalidano il buffer parola
        if (vk is NativeMethods.VK_LEFT or NativeMethods.VK_RIGHT or NativeMethods.VK_UP or NativeMethods.VK_DOWN
            or NativeMethods.VK_DELETE)
        {
            ClearBuffer();
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }

        // Verifica contesto sicuro (app esclusa, IME, fullscreen, IsPassword) e profilo app
        if (!_security.IsCurrentContextSafe(out IntPtr safeHwnd, out uint threadId))
        {
            ClearBuffer();
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }

        var activeProfile = _security.GetActiveProfile();
        bool profileAutocorrect = activeProfile?.AutocorrectEnabled ?? true;
        bool profilePrediction = activeProfile?.PredictionEnabled ?? true;

        if ((_openCodeTicks != 0 || _pendingCodeTicks != 0) && vk is NativeMethods.VK_RETURN or NativeMethods.VK_TAB)
        {
            ApplyCodeDelimiter();
            if (_openCodeTicks < 3) _openCodeTicks = 0;
            _previousWord = null;
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }

        // Delimitatori non testuali (Invio, Tab)
        if (vk == NativeMethods.VK_RETURN || vk == NativeMethods.VK_TAB)
        {
            DismissPrediction();
            if (profileAutocorrect && TryScheduleCorrection(vk == NativeMethods.VK_RETURN ? "\r" : "\t", isKeyDelimiter: true))
            {
                _previousWord = null;
                return new IntPtr(1);
            }
            ClearBuffer();
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }

        // Traduzione tasto -> carattere senza modificare lo stato dei dead-key (wFlags = 0x04)
        string? typed = TranslateKeyToUnicode(vk, hookStruct.scanCode, threadId, out bool isDeadKey);
        if (isDeadKey)
        {
            _deadKeyPending = true;
            DismissPrediction();
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }

        if (_deadKeyPending)
        {
            // Il sistema sta completando un tasto morto: per sicurezza non alteriamo la parola corrente
            _deadKeyPending = false;
            _wordBuffer.Clear();
            DismissPrediction();
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }

        if (string.IsNullOrEmpty(typed))
        {
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }

        char ch = typed[0];
        if (ch == '`')
        {
            _pendingCodeTicks = Math.Min(8, _pendingCodeTicks + 1);
            _wordBuffer.Clear();
            _previousWord = null;
            _pendingPunctuationAfterWord = '\0';
            _lastCharWasSpace = false;
            _lastCharWasWordBeforeSpace = false;
            DismissPrediction();
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
        }
        ApplyCodeDelimiter();
        if (_openCodeTicks != 0)
            return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);

        if (char.IsLetter(ch) && pendingAcceptance is { } accepted &&
            (DateTimeOffset.UtcNow - accepted.Timestamp).TotalSeconds <= 15 && accepted.Delimiter == " ")
        {
            string target = accepted.CorrectedWord.TrimEnd('.');
            _engine.ObserveCompletedWord(accepted.PreviousWord, target);
            CorrectionAccepted?.Invoke(target);
        }

        if (IsWordChar(ch) && !(ch is '.' or ':' && _lastCharWasSpace && _lastCharWasWordBeforeSpace && _config.FixSpaceBeforePunctuation))
        {
            _uiSync.Post(_ => UserActivityOccurred?.Invoke(), null);

            // Spazio mancante dopo punteggiatura (, ; ! ?): es. "ciao,come" -> "ciao, come"
            if (_config.FixSpaceAfterPunctuation && _pendingPunctuationAfterWord != '\0' && char.IsLetter(ch))
            {
                _pendingPunctuationAfterWord = '\0';
                _lastCharWasSpace = false;
                _lastCharWasWordBeforeSpace = false;
                _wordBuffer.Clear();
                _wordBuffer.Append(ch);
                var inserted = " " + typed;
                _uiSync.Post(_ => SendUnicodeString(inserted), null);
                return new IntPtr(1);
            }

            // Spazio mancante/extra dopo apostrofo eliso: es. "l' amico" -> "l'amico"
            if (_config.FixSpaceAfterApostrophe && _lastCharWasSpace && SpaceRulesEngine.IsItalianElisionPrefix(_lastWordBeforeSpace) && char.IsLetter(ch))
            {
                _lastCharWasSpace = false;
                _lastCharWasWordBeforeSpace = false;
                var prev = _lastWordBeforeSpace;
                _lastWordBeforeSpace = string.Empty;
                _wordBuffer.Clear();
                _wordBuffer.Append(prev);
                _wordBuffer.Append(ch);
                _uiSync.Post(_ =>
                {
                    SendBackspaces(1);
                    Thread.Sleep(5);
                    SendUnicodeString(typed);
                }, null);
                return new IntPtr(1);
            }

            _pendingPunctuationAfterWord = '\0';
            _lastCharWasSpace = false;
            _lastCharWasWordBeforeSpace = false;

            if (_wordBuffer.Length < 64)
            {
                _wordBuffer.Append(ch);
                if (profilePrediction)
                    UpdatePrediction(safeHwnd, threadId);
                else
                    DismissPrediction();
            }
            else
            {
                _wordBuffer.Clear();
                DismissPrediction();
            }
        }
        else if (IsDelimiterChar(ch))
        {
            string completedWord = _wordBuffer.ToString();
            DismissPrediction();

            // Doppio spazio ("ciao  come" -> "ciao come")
            if (ch == ' ' && _config.FixDoubleSpace && _lastCharWasSpace && completedWord.Length == 0)
            {
                _pendingPunctuationAfterWord = '\0';
                return new IntPtr(1);
            }

            // Spazio prima di punteggiatura ("ciao ," -> "ciao,")
            if (ch is ',' or '.' or ';' or ':' or '!' or '?' && _config.FixSpaceBeforePunctuation && _lastCharWasSpace && _lastCharWasWordBeforeSpace)
            {
                _lastCharWasSpace = false;
                _lastCharWasWordBeforeSpace = false;
                _pendingPunctuationAfterWord = ch is ',' or ';' or '!' or '?' ? ch : '\0';
                var punct = ch.ToString();
                _lastUndo = new UndoRecord(" ", punct, "", DateTimeOffset.UtcNow);
                _uiSync.Post(_ =>
                {
                    SendBackspaces(1);
                    Thread.Sleep(5);
                    SendUnicodeString(punct);
                }, null);
                return new IntPtr(1);
            }

            _lastCharWasSpace = ch == ' ';
            _lastCharWasWordBeforeSpace = ch == ' ' && completedWord.Length > 0 && completedWord.All(c => char.IsLetter(c) || c == '\'');
            _lastWordBeforeSpace = _lastCharWasWordBeforeSpace ? completedWord : string.Empty;
            _pendingPunctuationAfterWord = (ch is ',' or ';' or '!' or '?') && completedWord.Length > 0 && completedWord.All(char.IsLetter) ? ch : '\0';

            if (profileAutocorrect && TryScheduleCorrection(ch.ToString(), isKeyDelimiter: false))
                return new IntPtr(1);

            _wordBuffer.Clear();
            if (ch == ' ' && completedWord.Length >= 1)
            {
                AdvanceContext(completedWord);
                if (profilePrediction) TryShowNextWordPrediction(completedWord, safeHwnd, threadId);
            }
            else _previousWord = null;
        }
        else
        {
            _pendingPunctuationAfterWord = '\0';
            _lastCharWasSpace = false;
            _lastCharWasWordBeforeSpace = false;
            _previousWord = null;
            _wordBuffer.Clear();
            DismissPrediction();
        }

        return NativeMethods.CallNextHookEx(_kbdHookId, nCode, wParam, lParam);
    }

    private void UpdatePrediction(IntPtr hwnd, uint threadId)
    {
        if (!_config.PredictionEnabled || _wordBuffer.Length < 2)
        {
            DismissPrediction();
            return;
        }

        var prefix = _wordBuffer.ToString();
        var suggestions = _engine.Predict(prefix, _previousWord);
        if (suggestions.Count == 0)
        {
            DismissPrediction();
            return;
        }

        _currentSuggestions = suggestions;
        _selectedSuggestionIndex = 0;
        _activePredictionPrefix = prefix;
        _predictionVisible = true;
        _uiSync.Post(_ => PredictionUpdated?.Invoke(suggestions, 0, prefix, hwnd, threadId), null);
    }

    private void TryShowNextWordPrediction(string previousWord, IntPtr hwnd, uint threadId)
    {
        if (!_config.PredictionEnabled)
            return;

        var next = _engine.PredictNextWord(previousWord);
        if (next.Count == 0)
            return;

        _currentSuggestions = next;
        _selectedSuggestionIndex = 0;
        _activePredictionPrefix = string.Empty;
        _predictionVisible = true;
        _uiSync.Post(_ => PredictionUpdated?.Invoke(next, 0, string.Empty, hwnd, threadId), null);
    }

    private void DismissPrediction()
    {
        if (!_predictionVisible && _currentSuggestions.Count == 0)
            return;

        _predictionVisible = false;
        _currentSuggestions = [];
        _selectedSuggestionIndex = 0;
        _activePredictionPrefix = string.Empty;
        _uiSync.Post(_ => PredictionDismissed?.Invoke(), null);
    }

    private bool IsAcceptShortcut(ushort vk, bool ctrlDown, bool altDown)
    {
        return _config.PredictionAcceptKey switch
        {
            "Ctrl+Space" => vk == NativeMethods.VK_SPACE && ctrlDown && !altDown,
            "Right" => vk == NativeMethods.VK_RIGHT && !ctrlDown && !altDown,
            _ => vk == NativeMethods.VK_TAB && !ctrlDown && !altDown
        };
    }

    private bool IsRewriteShortcut(ushort vk, bool ctrlDown, bool altDown, bool shiftDown)
    {
        return _config.RewriteShortcut switch
        {
            "Ctrl+Shift+R" => vk == 'R' && ctrlDown && shiftDown && !altDown,
            "Ctrl+Alt+W" => vk == 'W' && ctrlDown && altDown && !shiftDown,
            _ => vk == 'R' && ctrlDown && altDown && !shiftDown
        };
    }

    private static void ApplyPrediction(string prefix, string chosenWord)
    {
        if (chosenWord.StartsWith(prefix, StringComparison.Ordinal))
        {
            SendUnicodeString(chosenWord[prefix.Length..]);
            return;
        }

        SendBackspaces(prefix.Length);
        Thread.Sleep(10);
        SendUnicodeString(chosenWord);
    }

    private void ApplyCodeDelimiter()
    {
        if (_pendingCodeTicks == 0) return;
        if (_openCodeTicks == 0) _openCodeTicks = _pendingCodeTicks;
        else if (_pendingCodeTicks == _openCodeTicks) _openCodeTicks = 0;
        _pendingCodeTicks = 0;
    }

    private void AdvanceContext(string word)
    {
        if (!word.All(c => char.IsLetter(c) || c is '\'' or '\u2019'))
        {
            _previousWord = null;
            return;
        }

        _engine.ObserveCompletedWord(_previousWord, word);
        _previousWord = word;
    }

    private bool TryScheduleCorrection(string delimiter, bool isKeyDelimiter)
    {
        if (_wordBuffer.Length == 0)
            return false;

        var word = _wordBuffer.ToString();
        _wordBuffer.Clear();

        if (TokenFilter.LooksLikeUrlOrPathPrefix(word))
            return false;

        // Il punto rimane nel buffer fino al delimitatore per distinguere una frase da domini e file.
        bool finalPeriod = word.EndsWith('.') && word.IndexOf('.') == word.Length - 1;
        string token = finalPeriod ? word[..^1] : word;
        var result = _engine.Evaluate(token, _previousWord);
        if (!result.ShouldCorrect)
            return false;

        string corrected = finalPeriod ? result.CorrectedWord + "." : result.CorrectedWord;
        var undo = new UndoRecord(word, corrected, delimiter, DateTimeOffset.UtcNow, _previousWord);
        _previousWord = delimiter == " " && !finalPeriod ? corrected.Split(' ').Last() : null;
        _lastUndo = undo;

        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        uint fgTid = fgHwnd != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fgHwnd, out _) : 0;

        _uiSync.Post(_ =>
        {
            if (NativeMethods.GetForegroundWindow() != fgHwnd)
            {
                if (ReferenceEquals(_lastUndo, undo)) ClearBuffer();
                return;
            }
            CaretSnapshot before = !isKeyDelimiter && !finalPeriod && _config.AnimationsEnabled
                ? _security.GetCurrentCaretSnapshot(fgHwnd, fgTid) : default;
            ApplyCorrection(word, corrected, delimiter, isKeyDelimiter);
            UndoAvailableChanged?.Invoke(undo);
            WordReplaced?.Invoke(fgHwnd, fgTid, result.OriginalWord, result.CorrectedWord, before, delimiter);
        }, null);

        return true;
    }

    private static void ApplyCorrection(string originalWord, string correctedWord, string delimiter, bool isKeyDelimiter)
    {
        // Il delimitatore originale è stato consumato dall'hook, quindi cancelliamo solo la parola originale
        SendBackspaces(originalWord.Length);
        Thread.Sleep(10);

        if (isKeyDelimiter)
        {
            SendUnicodeString(correctedWord);
            SendVirtualKey(delimiter == "\r" ? NativeMethods.VK_RETURN : NativeMethods.VK_TAB);
        }
        else
        {
            SendUnicodeString(correctedWord + delimiter);
        }
    }

    private void ApplyUndo(UndoRecord undo)
    {
        int backspaces = undo.CorrectedWord.Length + (string.IsNullOrEmpty(undo.Delimiter) ? 0 : 1);
        SendBackspaces(backspaces);
        Thread.Sleep(10);

        if (undo.Delimiter == "\r")
        {
            SendUnicodeString(undo.OriginalWord);
            SendVirtualKey(NativeMethods.VK_RETURN);
        }
        else if (undo.Delimiter == "\t")
        {
            SendUnicodeString(undo.OriginalWord);
            SendVirtualKey(NativeMethods.VK_TAB);
        }
        else
        {
            SendUnicodeString(undo.OriginalWord + undo.Delimiter);
        }

        CorrectionUndone?.Invoke(undo);
    }

    private static void SendBackspaces(int count)
    {
        if (count <= 0) return;
        var inputs = new NativeMethods.INPUT[count * 2];
        for (int i = 0; i < count; i++)
        {
            inputs[i * 2] = CreateVkInput(NativeMethods.VK_BACK, keyUp: false);
            inputs[i * 2 + 1] = CreateVkInput(NativeMethods.VK_BACK, keyUp: true);
        }
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static void SendVirtualKey(ushort vk)
    {
        var inputs = new[]
        {
            CreateVkInput(vk, keyUp: false),
            CreateVkInput(vk, keyUp: true)
        };
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static void SendUnicodeString(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var inputs = new List<NativeMethods.INPUT>(text.Length * 2);
        foreach (char c in text)
        {
            inputs.Add(CreateUnicodeInput(c, keyUp: false));
            inputs.Add(CreateUnicodeInput(c, keyUp: true));
        }
        var arr = inputs.ToArray();
        NativeMethods.SendInput((uint)arr.Length, arr, Marshal.SizeOf<NativeMethods.INPUT>());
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

    private static string? TranslateKeyToUnicode(uint vk, uint scanCode, uint threadId, out bool isDeadKey)
    {
        isDeadKey = false;
        var keyState = new byte[256];
        if (!NativeMethods.GetKeyboardState(keyState))
            return null;

        // Sincronizza Shift/CapsLock/AltGr reali
        SetKeyBit(keyState, NativeMethods.VK_SHIFT);
        SetKeyBit(keyState, NativeMethods.VK_CAPITAL);
        SetKeyBit(keyState, NativeMethods.VK_CONTROL);
        SetKeyBit(keyState, NativeMethods.VK_MENU);

        IntPtr hkl = NativeMethods.GetKeyboardLayout(threadId);
        var sb = new StringBuilder(8);
        // Flag 0x04 (Win10 1607+): non modifica lo stato interno dei dead key
        int res = NativeMethods.ToUnicodeEx(vk, scanCode, keyState, sb, sb.Capacity, 0x04, hkl);
        if (res < 0)
        {
            isDeadKey = true;
            return null;
        }
        return res > 0 ? sb.ToString() : null;
    }

    private static void SetKeyBit(byte[] state, int vk)
    {
        short s = NativeMethods.GetKeyState(vk);
        if ((s & 0x8000) != 0) state[vk] |= 0x80;
        else state[vk] &= 0x7F;

        if ((s & 0x0001) != 0) state[vk] |= 0x01;
        else state[vk] &= 0xFE;
    }

    private static bool IsWordChar(char c) =>
        char.IsLetterOrDigit(c) || c is '\'' or '\u2019' or '_' or '-' or '/' or '\\' or '@' or '.' or ':' or '=' or '+' or '#';

    private static bool IsDelimiterChar(char c) =>
        c is ' ' or '.' or ',' or ';' or ':' or '!' or '?' or ')' or ']' or '"';

    public void Dispose()
    {
        if (_kbdHookId != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_kbdHookId);
            _kbdHookId = IntPtr.Zero;
        }
        if (_mouseHookId != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHookId);
            _mouseHookId = IntPtr.Zero;
        }
    }
}
