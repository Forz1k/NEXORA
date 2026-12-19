namespace Nexora.Core;

/// <summary>CPU share of the logical processor capacity visible to the current process.</summary>
public static class ProcessCpuRate
{
    public static double? FromSamples(TimeSpan before, TimeSpan after, TimeSpan elapsed, int processors)
    {
        if (before < TimeSpan.Zero || after < before || processors < 1 ||
            elapsed < TimeSpan.FromMilliseconds(250) || elapsed > TimeSpan.FromSeconds(8))
            return null;

        var usage = (after - before).TotalSeconds / elapsed.TotalSeconds / processors * 100;
        // Small counter/scheduling differences at the upper boundary must not show >100%.
        return Math.Min(usage, 100);
    }
}
