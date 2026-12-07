using System;
using System.Windows.Threading;

namespace Nexora.App;

internal sealed class PointerPreviewTimer(Action restore)
{
    internal static readonly TimeSpan Duration = TimeSpan.FromSeconds(10);
    private DispatcherTimer? timer;
    internal bool IsActive => timer?.IsEnabled == true;

    internal void Start()
    {
        if (IsActive) return;
        if (timer is null)
        {
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Duration };
            timer.Tick += (_, _) =>
            {
                Stop();
                restore();
            };
        }
        timer.Start();
    }

    internal void Stop() => timer?.Stop();
}
