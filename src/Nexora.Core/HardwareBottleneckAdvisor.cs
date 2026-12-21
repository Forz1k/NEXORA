namespace Nexora.Core;

// Advisory observations, not causal attribution. Units are percent, not ratios.
public static class HardwareBottleneckAdvisor
{
    public record Sample(double? Cpu, double? PeakCore, double? FreeRam, double? Gpu, double? Vram);
    public enum Hint { LowAvailableRam, VramNearCapacity, IsolatedCpuCoreLoad, GpuSustainedLoad }
    public static IReadOnlyList<Hint> Compare(Sample a, Sample b, TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero || interval > TimeSpan.FromSeconds(15)) return [];
        var hints = new List<Hint>();
        static bool High(double? x, double threshold) => x >= threshold && x <= 100;
        static bool Low(double? x, double threshold) => x >= 0 && x <= threshold;
        if (Low(a.FreeRam, 10) && Low(b.FreeRam, 10)) hints.Add(Hint.LowAvailableRam);
        if (High(a.Vram, 93) && High(b.Vram, 93)) hints.Add(Hint.VramNearCapacity);
        if (Low(a.Cpu, 75) && Low(b.Cpu, 75) && High(a.PeakCore, 95) && High(b.PeakCore, 95))
            hints.Add(Hint.IsolatedCpuCoreLoad);
        if (High(a.Gpu, 95) && High(b.Gpu, 95)) hints.Add(Hint.GpuSustainedLoad);
        return hints;
    }
}
