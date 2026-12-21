namespace Nexora.Core;

// Drop frames that miss their presentation deadline, but never let a steady stream
// of late decoded frames keep the last bitmap frozen indefinitely.
public static class VideoFrameAdmission
{
    public static bool ShouldCommit(bool first, long lagTicks, TimeSpan? sinceCommit) =>
        first || lagTicks <= TimeSpan.TicksPerMillisecond * 100 ||
        sinceCommit is null || sinceCommit >= TimeSpan.FromMilliseconds(100);
}
