namespace Nexora.Core;

// Tracks only a restart after a real hold. Time is monotonic. A decoder which
// has not completed may not be replaced, and a blank child may never be shown.
internal sealed class DesktopWallpaperResumeWatchdog
{
    internal const int RetryAfterMs = 6_000, StopAfterMs = 12_000;
    private const long MinimumGpuMisses = 4;
    internal enum Action { None, Show, DrainGpu, StartRgb, Timeout }
    internal enum Stage { Idle, WaitingFreshFrame, DrainingGpu, WaitingFreshRgb }
    internal Stage Phase { get; private set; }
    internal bool Pending => Phase != Stage.Idle;
    private long started, startCommits, startGpuMisses;
    private bool canRetryRgb;

    internal void Begin(long now, long commits, long gpuMisses, bool tryRgb)
    {
        started = now; startCommits = commits; startGpuMisses = gpuMisses;
        canRetryRgb = tryRgb;
        Phase = Stage.WaitingFreshFrame;
    }

    internal void Reset() => Phase = Stage.Idle;

    internal Action Observe(long now, long commits, long gpuMisses, bool readerDrained, bool imageReady)
    {
        if (!Pending) return Action.None;
        if (now < started || now - started >= StopAfterMs)
        { Reset(); return Action.Timeout; }
        if (Phase == Stage.DrainingGpu)
        {
            if (!readerDrained) return Action.None;
            startCommits = commits; // A late prior-generation commit never opens the child.
            Phase = Stage.WaitingFreshRgb;
            return Action.StartRgb;
        }
        if (commits > startCommits)
        {
            // MediaEnded can detach Source before the watchdog observes the increment.
            if (!imageReady) return Action.None;
            Reset(); return Action.Show;
        }
        if (Phase == Stage.WaitingFreshFrame && canRetryRgb && now - started >= RetryAfterMs &&
            gpuMisses >= startGpuMisses && gpuMisses - startGpuMisses >= MinimumGpuMisses)
        { Phase = Stage.DrainingGpu; return Action.DrainGpu; }
        return Action.None;
    }
}
