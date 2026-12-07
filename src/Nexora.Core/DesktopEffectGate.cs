namespace Nexora.Core;

public enum DesktopEffectGateResult { Hidden, Visible, Retire }

public static class DesktopEffectGate
{
    // Match only the exact Win32 desktop shell window; a window from the same
    // Explorer process (file browser, taskbar, Start) does not qualify.
    public static DesktopEffectGateResult Evaluate(bool optedIn, bool motionAllowed, long shell, long foreground,
        bool originalMonitorExists)
    {
        if (!originalMonitorExists) return DesktopEffectGateResult.Retire;
        if (!optedIn || !motionAllowed || shell == 0 || foreground != shell) return DesktopEffectGateResult.Hidden;
        return DesktopEffectGateResult.Visible;
    }
}
