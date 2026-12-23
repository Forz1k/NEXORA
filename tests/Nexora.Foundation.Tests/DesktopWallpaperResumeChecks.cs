using Nexora.Core;
using A = Nexora.Core.DesktopWallpaperResumeWatchdog.Action;
using S = Nexora.Core.DesktopWallpaperResumeWatchdog.Stage;

internal static class DesktopWallpaperResumeChecks
{
    internal static void Verify()
    {
        static void Check(bool value, string error)
        { if (!value) throw new InvalidOperationException(error); }
        var watcher = new DesktopWallpaperResumeWatchdog();
        A Observe(long tick, long commits, long misses, bool drained, bool image = true) =>
            watcher.Observe(tick, commits, misses, drained, image);
        watcher.Begin(1000, 40, 100, true);
        Check(Observe(1010, 40, 100, true) == A.None, "stale frame showed the child");
        Check(Observe(1249, 41, 100, false, image:false) == A.None,
            "a newly counted frame whose image was already detached showed a blank child");
        Check(Observe(1250, 42, 100, false) == A.Show && !watcher.Pending, "fresh frame rejected");

        watcher.Begin(1000, 80, 200, true);
        Check(Observe(12999, 80, 200, false) == A.None, "stuck earlier reader was replaced");
        Check(Observe(13000, 80, 200, false) == A.Timeout &&
            Observe(13001, 81, 200, true) == A.None, "permanent or late restart accepted");

        watcher.Begin(1000, 80, 200, true);
        Check(Observe(6999, 80, 205, false) == A.None, "GPU retry before sustain window");
        Check(Observe(7000, 80, 203, true) == A.None, "three observed misses were enough to fallback");
        Check(Observe(7001, 80, 204, false) == A.DrainGpu, "repeated decoded GPU misses not acted on");
        Check(Observe(7100, 81, 205, false) == A.None && watcher.Phase == S.DrainingGpu,
            "late previous generation frame or undrained decoder unlocked fallback");
        Check(Observe(7200, 81, 205, true) == A.StartRgb && watcher.Phase == S.WaitingFreshRgb, "no verified RGB retry");
        Check(Observe(9000, 81, 600, true) == A.None, "second fallback or stale frame");
        Check(Observe(9001, 82, 600, true) == A.Show, "new RGB commit not revealed");

        watcher.Begin(1000, 80, 200, true);
        Check(Observe(7001, 80, 204, false) == A.DrainGpu, "cannot exercise suspended retry");
        watcher.Reset(); // another legitimate gaming, lock or fullscreen hold
        Check(Observe(8000, 82, 700, true) == A.None, "canceled restart leaked across a hold");
        watcher.Begin(9000, 82, 700, false);
        Check(Observe(18000, 82, 800, true) == A.None, "RGB path retried GPU path");
        Check(Observe(21000, 82, 800, true) == A.Timeout, "single hard deadline not enforced");
        watcher.Begin(100, 5, 0, true);
        Check(Observe(99, 6, 0, true) == A.Timeout, "backwards monotonic clock accepted");
        watcher.Begin(500, 7, 0, true);
        Check(Observe(6500, 7, 4, false) == A.DrainGpu &&
            Observe(12500, 7, 4, true) == A.Timeout, "drain revived after absolute deadline");
    }
}
