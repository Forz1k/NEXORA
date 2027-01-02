namespace Nexora.Core;

// Read-only evidence. Identity uses a Windows process creation FILETIME; At is monotonic time.
// No image name, threshold or result conveys permission to mutate a process.
internal readonly record struct SmartBoostCpuSample(int Pid, long Born, TimeSpan Cpu, TimeSpan At);
internal readonly record struct SmartBoostCpuEvidence(double MinimumPercent, double MeanPercent, bool Sustained);

internal static class SmartBoostEvidence
{
    internal const int CandidateLimit = 32;
    internal static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(1250);

    internal static SmartBoostCpuEvidence? Measure(SmartBoostCpuSample a, SmartBoostCpuSample b,
        SmartBoostCpuSample c, int processors)
    {
        if (processors is < 1 or > 1024 || a.Pid <= 0 || a.Born <= 0 ||
            a.Pid != b.Pid || a.Pid != c.Pid || a.Born != b.Born || a.Born != c.Born ||
            a.At < TimeSpan.Zero || a.At >= b.At || b.At >= c.At)
            return null;
        var first = Rate(a, b, processors);
        var second = Rate(b, c, processors);
        if (first is not double x || second is not double y) return null;
        double minimum = Math.Min(x, y);
        // Both intervals must account for at least half of one logical CPU. This is
        // a diagnostic threshold, not proof of contention, safety or a gaming benefit.
        long firstTicks = (b.At - a.At).Ticks, secondTicks = (c.At - b.At).Ticks;
        bool sustained = (b.Cpu - a.Cpu).Ticks >= (firstTicks + 1) / 2 &&
            (c.Cpu - b.Cpu).Ticks >= (secondTicks + 1) / 2;
        double mean = (x * firstTicks + y * secondTicks) / (firstTicks + secondTicks);
        return new(minimum, mean, sustained);
    }

    private static double? Rate(SmartBoostCpuSample a, SmartBoostCpuSample b, int processors)
    {
        var elapsed = b.At - a.At;
        if (elapsed < TimeSpan.FromSeconds(1) || elapsed > TimeSpan.FromSeconds(4) ||
            a.Cpu < TimeSpan.Zero || b.Cpu < a.Cpu ||
            (b.Cpu - a.Cpu).TotalSeconds > elapsed.TotalSeconds * processors * 1.1)
            return null;
        return ProcessCpuRate.FromSamples(a.Cpu, b.Cpu, elapsed, processors);
    }
}
