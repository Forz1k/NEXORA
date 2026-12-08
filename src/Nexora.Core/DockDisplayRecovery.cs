namespace Nexora.Core;

public enum DockDisplayAction { Keep, WaitHidden, Close }

public sealed class DockDisplayRecovery
{
    public const long MaxWaitMilliseconds = 1_200;
    private long? unavailableSince;

    public DockDisplayAction Observe(bool fitsChosenDisplay, long now)
    {
        if (fitsChosenDisplay)
        {
            unavailableSince = null;
            return DockDisplayAction.Keep;
        }

        unavailableSince ??= now;
        return now - unavailableSince.Value >= MaxWaitMilliseconds
            ? DockDisplayAction.Close : DockDisplayAction.WaitHidden;
    }

    public void Reset() => unavailableSince = null;
}
