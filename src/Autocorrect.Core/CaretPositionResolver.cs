namespace Autocorrect.Core;

public readonly record struct RectPx(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public readonly record struct PointPx(int X, int Y);

public readonly record struct CaretSnapshot(
    IntPtr Hwnd,
    IntPtr CaretControlHwnd,
    bool IsSafeTextInput,
    RectPx CaretRect,
    RectPx FieldRect,
    bool IsElectronFallback);

public static class CaretPositionResolver
{
    /// <summary>
    /// Calcola la posizione ideale dell'overlay vicino al caret o al campo reale,
    /// evitando di coprire la riga digitata e rispettando i bordi del monitor corrente
    /// (anche con coordinate negative su setup multi-monitor).
    /// </summary>
    public static PointPx ResolveOverlayPosition(
        RectPx caretRect,
        RectPx fieldRect,
        RectPx windowRect,
        RectPx monitorWorkingArea,
        int overlayWidth,
        int overlayHeight,
        int margin = 6)
    {
        int x;
        int y;

        if (!caretRect.IsEmpty)
        {
            x = caretRect.Left;
            int belowY = caretRect.Bottom + margin;
            int aboveY = caretRect.Top - overlayHeight - margin;

            // Sceglie sotto il caret se c'è spazio nel monitor (e nel campo se ampio), altrimenti sopra
            bool fitsBelowMonitor = belowY + overlayHeight <= monitorWorkingArea.Bottom - 4;
            bool fitsAboveMonitor = aboveY >= monitorWorkingArea.Top + 4;

            if (fitsBelowMonitor)
                y = belowY;
            else if (fitsAboveMonitor)
                y = aboveY;
            else
                y = monitorWorkingArea.Bottom - overlayHeight - 4;
        }
        else if (!fieldRect.IsEmpty)
        {
            // Fallback su campo reale rilevato da UIA (senza caret esposto)
            x = fieldRect.Left + 10;
            int aboveFieldY = fieldRect.Top - overlayHeight - margin;
            int belowFieldY = fieldRect.Bottom + margin;

            if (belowFieldY + overlayHeight <= monitorWorkingArea.Bottom - 4)
                y = belowFieldY;
            else if (aboveFieldY >= monitorWorkingArea.Top + 4)
                y = aboveFieldY;
            else
                y = Math.Max(monitorWorkingArea.Top + 4, fieldRect.Top + 6);
        }
        else if (!windowRect.IsEmpty)
        {
            // Fallback prudente per Electron/Chromium quando né caret né fieldRect sono esposti
            x = windowRect.Left + Math.Max(16, (windowRect.Width - overlayWidth) / 2);
            y = windowRect.Bottom - overlayHeight - 84;
        }
        else
        {
            x = monitorWorkingArea.Right - overlayWidth - 20;
            y = monitorWorkingArea.Bottom - overlayHeight - 20;
        }

        return ClampToMonitor(x, y, overlayWidth, overlayHeight, monitorWorkingArea);
    }

    public static PointPx ClampToMonitor(
        int x,
        int y,
        int width,
        int height,
        RectPx monitorWorkingArea)
    {
        int minX = monitorWorkingArea.Left + 4;
        int maxX = Math.Max(minX, monitorWorkingArea.Right - width - 4);
        int minY = monitorWorkingArea.Top + 4;
        int maxY = Math.Max(minY, monitorWorkingArea.Bottom - height - 4);

        return new PointPx(
            Math.Clamp(x, minX, maxX),
            Math.Clamp(y, minY, maxY));
    }

    public static PointPx ResolvePopupPosition(
        RectPx caretRect,
        RectPx fieldRect,
        RectPx windowRect,
        RectPx monitorWorkingArea,
        int popupWidth,
        int popupHeight,
        int margin = 10)
    {
        int x;
        int y;

        RectPx anchor = !caretRect.IsEmpty ? caretRect : fieldRect;
        if (!anchor.IsEmpty)
        {
            x = anchor.Left;
            int aboveY = anchor.Top - popupHeight - margin;
            int belowY = anchor.Bottom + margin;

            if (aboveY >= monitorWorkingArea.Top + 8)
                y = aboveY;
            else if (belowY + popupHeight <= monitorWorkingArea.Bottom - 8)
                y = belowY;
            else
                y = monitorWorkingArea.Top + Math.Max(8, (monitorWorkingArea.Height - popupHeight) / 2);
        }
        else if (!windowRect.IsEmpty)
        {
            x = windowRect.Left + Math.Max(12, (windowRect.Width - popupWidth) / 2);
            y = windowRect.Bottom - popupHeight - 76;
        }
        else
        {
            x = monitorWorkingArea.Left + Math.Max(8, (monitorWorkingArea.Width - popupWidth) / 2);
            y = monitorWorkingArea.Top + Math.Max(8, (monitorWorkingArea.Height - popupHeight) / 2);
        }

        return ClampToMonitor(x, y, popupWidth, popupHeight, monitorWorkingArea);
    }
}
