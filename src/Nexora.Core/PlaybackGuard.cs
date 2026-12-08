using System.Globalization;

namespace Nexora.Core;

public sealed record PlaybackWindow(TimeOnly Start, TimeOnly End)
{
    public static bool TryParse(string start, string end, out PlaybackWindow? value)
    {
        value = null;
        if (!TimeOnly.TryParseExact(start, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) ||
            !TimeOnly.TryParseExact(end, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until) ||
            from == until) return false;
        value = new(from, until);
        return true;
    }

    public bool Contains(TimeOnly localTime) => Start != End && (Start < End
        ? localTime >= Start && localTime < End
        : localTime >= Start || localTime < End);
}

public readonly record struct PlaybackBounds(int Left, int Top, int Right, int Bottom)
{
    public bool IsValid => Right > Left && Bottom > Top;
}

public enum PlaybackHold { None, Hidden, OutsideWindow, FullScreen, NotForeground }

public static class PlaybackGuard
{
    public static PlaybackHold Evaluate(bool shown, bool isForeground, bool otherFullScreen, PlaybackWindow? window, TimeOnly localTime)
    {
        if (!shown) return PlaybackHold.Hidden;
        if (window is not null && !window.Contains(localTime)) return PlaybackHold.OutsideWindow;
        if (otherFullScreen) return PlaybackHold.FullScreen;
        return isForeground ? PlaybackHold.None : PlaybackHold.NotForeground;
    }

    public static bool CoversMonitor(PlaybackBounds window, PlaybackBounds monitor)
    {
        if (!window.IsValid || !monitor.IsValid) return false;
        const int slack = 2;
        return (long)window.Left <= (long)monitor.Left + slack && (long)window.Top <= (long)monitor.Top + slack &&
            (long)window.Right >= (long)monitor.Right - slack && (long)window.Bottom >= (long)monitor.Bottom - slack;
    }
}
