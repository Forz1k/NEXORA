namespace Nexora.Core;

public enum DesktopEffectGateResult { Hidden, Visible, Retire }

public static class DesktopEffectGate
{
    // Match only the exact Win32 desktop shell window; a window from the same
    // Explorer process (file browser, taskbar, Start) does not qualify.
    public static DesktopEffectGateResult Evaluate(bool optedIn, bool motionAllowed, long shell, long foreground,
        bool originalMonitorExists, bool interrupted = false)
    {
        if (!originalMonitorExists) return DesktopEffectGateResult.Retire;
        if (!optedIn || !motionAllowed || interrupted || shell == 0 || foreground != shell) return DesktopEffectGateResult.Hidden;
        return DesktopEffectGateResult.Visible;
    }

    // Unknown/failure must not put a decorative layer over a presentation.
    public static bool ShellPermitsEffects(int hresult, int state) =>
        hresult == 0 && state is 5 or 6 or 7;

    public static bool ClientCoversMonitor(int left, int top, int right, int bottom,
        int monitorLeft, int monitorTop, int monitorRight, int monitorBottom)
    {
        const int roundingPixels = 2;
        return right > left && bottom > top && monitorRight > monitorLeft && monitorBottom > monitorTop &&
            (long)left <= (long)monitorLeft + roundingPixels && (long)top <= (long)monitorTop + roundingPixels &&
            (long)right >= (long)monitorRight - roundingPixels && (long)bottom >= (long)monitorBottom - roundingPixels;
    }
}
