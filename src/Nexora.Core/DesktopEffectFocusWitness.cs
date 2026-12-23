namespace Nexora.Core;

public enum DesktopEffectForegroundKind { Unknown, Desktop, ShellUi, Application }

/// <summary>QA evidence only. A transient missing HWND is not a switch to an app.</summary>
public sealed class DesktopEffectFocusWitness
{
    private long previous;
    private DesktopEffectForegroundKind previousKind;
    public DesktopEffectForegroundKind LastKind { get; private set; }
    public bool StableNonDesktopObserved { get; private set; }
    public bool StableApplicationObserved { get; private set; }
    public bool HiddenWithStableNonDesktop { get; private set; }
    public bool HiddenWithStableApplication { get; private set; }

    public void Observe(long handle, bool desktopKnown, bool exactDesktop, bool shellProcess, bool visible)
    {
        LastKind = handle == 0 || !desktopKnown ? DesktopEffectForegroundKind.Unknown :
            exactDesktop ? DesktopEffectForegroundKind.Desktop :
            shellProcess ? DesktopEffectForegroundKind.ShellUi : DesktopEffectForegroundKind.Application;
        if (handle == previous && LastKind == previousKind &&
            LastKind is DesktopEffectForegroundKind.ShellUi or DesktopEffectForegroundKind.Application)
        {
            StableNonDesktopObserved = true;
            if (!visible) HiddenWithStableNonDesktop = true;
            if (LastKind == DesktopEffectForegroundKind.Application)
            {
                StableApplicationObserved = true;
                if (!visible) HiddenWithStableApplication = true;
            }
        }
        previous = handle;
        previousKind = LastKind;
    }
}
