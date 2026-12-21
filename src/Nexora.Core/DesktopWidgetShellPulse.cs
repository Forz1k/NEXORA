namespace Nexora.Core;

/// <summary>A bounded, passive hint to revalidate an already applied layout.</summary>
public sealed class DesktopWidgetShellPulse
{
    public const int DelayMilliseconds = 150;
    private const int MinimumSpacingMilliseconds = 1250;
    private long? queuedAt;

    public bool TryQueue(int message, uint registered, long tick, bool eligible, bool pending)
    {
        // Registered Win32 window messages occupy 0xC000..0xFFFF. This is a
        // signal to revalidate only, never proof that Explorer is trusted/ready.
        if (registered is < 0xC000 or > 0xFFFF || message != registered || !eligible || pending || tick < 0 ||
            (queuedAt is long previous && (tick < previous || tick - previous < MinimumSpacingMilliseconds)))
            return false;
        queuedAt = tick;
        return true;
    }
}
