using System;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

internal sealed class PointerRestoreRetry(
    Func<PointerTrailResult> restore, Action pending, Action<PointerTrailResult> finished, TimeSpan? pause = null)
{
    internal const int MaximumAttempts = 3;
    private static readonly TimeSpan DefaultPause = TimeSpan.FromMilliseconds(500);
    private DispatcherTimer? timer;
    private int remaining;
    internal bool IsPending => remaining > 0;

    internal void Start()
    {
        Cancel();
        remaining = MaximumAttempts;
        Attempt();
    }

    private void Attempt()
    {
        timer?.Stop();
        if (remaining == 0) return;

        remaining--;
        var result = restore();
        if (result == PointerTrailResult.Unavailable && remaining > 0)
        {
            if (timer is null)
            {
                timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = pause ?? DefaultPause };
                timer.Tick += (_, _) => Attempt();
            }
            pending();
            if (remaining > 0) timer.Start();
            return;
        }

        remaining = 0;
        finished(result);
    }

    internal void Cancel()
    {
        timer?.Stop();
        remaining = 0;
    }
}
