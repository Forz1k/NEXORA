namespace Nexora.Core;

public static class DesktopWidgetRecovery
{
    // One finite request-driven recovery window. Only a separate topology event or user apply
    // can start recovery again after exhaustion; there is no shell restart or steady polling.
    public static bool MayRetry(bool allowed, bool gaming, bool hasAppliedLayout, bool hasHost)
        => allowed && !gaming && hasAppliedLayout && !hasHost;

    public static TimeSpan? NextDelay(int retriesAlreadyScheduled) => retriesAlreadyScheduled switch
    {
        0 => TimeSpan.FromMilliseconds(500),
        1 => TimeSpan.FromSeconds(1),
        2 => TimeSpan.FromSeconds(2),
        3 => TimeSpan.FromSeconds(4),
        4 => TimeSpan.FromSeconds(8),
        5 => TimeSpan.FromSeconds(15),
        _ => null
    };
}
