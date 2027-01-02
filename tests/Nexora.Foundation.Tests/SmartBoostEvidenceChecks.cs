using Nexora.Core;

internal static class SmartBoostEvidenceChecks
{
    internal static void Run(string _)
    {
        static SmartBoostCpuSample Sample(double time, double cpu, int pid = 7, long born = 100) =>
            new(pid, born, TimeSpan.FromSeconds(cpu), TimeSpan.FromSeconds(time));
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        var a = Sample(10, 4);
        var b = Sample(12, 6);
        var c = Sample(14, 8);
        var evidence = SmartBoostEvidence.Measure(a, b, c, 24);
        Require(evidence is { Sustained: true } result && Math.Abs(result.MeanPercent - 100d / 24) < 0.00001,
            "one busy logical CPU should be measured and retained");
        Require(SmartBoostEvidence.Measure(a, b, Sample(14, 6), 24) is { Sustained: false, MinimumPercent: 0 },
            "a transient spike is not sustained");
        Require(SmartBoostEvidence.Measure(a, Sample(12, 4), Sample(14, 4), 24) is
            { Sustained: false, MeanPercent: 0 }, "measured zero must not become missing");
        Require(SmartBoostEvidence.Measure(a, b, c with { Born = 101 }, 24) == null, "PID reuse");
        Require(SmartBoostEvidence.Measure(a, b, c with { Pid = 8 }, 24) == null, "different PID");
        Require(SmartBoostEvidence.Measure(a, b, Sample(14, 5), 24) == null, "counter reset");
        Require(SmartBoostEvidence.Measure(a, b, Sample(12, 8), 24) == null, "duplicate timestamp");
        Require(SmartBoostEvidence.Measure(a, b, Sample(17, 8), 24) == null, "stale interval");
        Require(SmartBoostEvidence.Measure(a, Sample(10.5, 5), c, 24) == null, "short interval");
        Require(SmartBoostEvidence.Measure(a, b, Sample(14, 1000), 24) == null, "impossible counter delta");
        Require(SmartBoostEvidence.Measure(a, b, c, 0) == null, "invalid CPU count");
        Require(SmartBoostEvidence.Measure(default, b, c, 24) == null, "missing identity");
        Require(SmartBoostEvidence.Measure(a, Sample(12, 5), Sample(14, 6), 24) is { Sustained: true },
            "threshold includes half a logical CPU");
    }
}
