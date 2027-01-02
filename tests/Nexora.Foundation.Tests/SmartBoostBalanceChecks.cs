using Nexora.Core;

internal static class SmartBoostBalanceChecks
{
    internal static void Run(string _)
    {
        static SmartBoostSystemSample S(int time, ulong idle, ulong kernel, ulong user) =>
            new(new(idle, kernel, user), TimeSpan.FromSeconds(time));
        static void Require(bool ok, string error)
        {
            if (!ok) throw new InvalidOperationException(error);
        }

        var a = S(1, 0, 0, 0);
        var b = S(3, 10, 50, 50);
        var c = S(5, 20, 100, 100);
        var pressure = SmartBoostBalance.MeasurePressure(a, b, c);
        Require(pressure is { Sustained: true, MinimumPercent: 90 }, "two high samples");
        Require(SmartBoostBalance.MeasurePressure(a, b, S(5, 50, 100, 100)) is
            { Sustained: false, MinimumPercent: 60 }, "one spike is insufficient");
        Require(SmartBoostBalance.MeasurePressure(a, b, S(5, 25, 100, 100)) is
            { Sustained: true, MinimumPercent: 85 }, "inclusive boundary");
        Require(SmartBoostBalance.MeasurePressure(a, b, S(8, 20, 100, 100)) == null, "stale gap");
        Require(SmartBoostBalance.MeasurePressure(a, b, c with { At = b.At }) == null, "duplicate timestamp");
        Require(SmartBoostBalance.MeasurePressure(a, b, S(5, 5, 100, 100)) == null, "reset");
        Require(SmartBoostBalance.MeasurePressure(a, null, c) == null, "unknown");
        var p = pressure!.Value;
        var candidate = new SmartBoostCpuEvidence(3, 4, true);
        Require(SmartBoostBalance.CanSuggest(p, candidate, p.At, p.At), "fresh candidate");
        Require(!SmartBoostBalance.CanSuggest(p, candidate with { Sustained = false }, p.At, p.At), "transient candidate");
        Require(!SmartBoostBalance.CanSuggest(p with { MinimumPercent = double.NaN }, candidate, p.At, p.At), "nonfinite pressure");
        Require(!SmartBoostBalance.CanSuggest(p, candidate with { MeanPercent = double.NaN }, p.At, p.At), "nonfinite candidate");
        Require(!SmartBoostBalance.CanSuggest(p, candidate, p.At + TimeSpan.FromSeconds(2), p.At + TimeSpan.FromSeconds(2)), "misaligned samples");
        Require(!SmartBoostBalance.CanSuggest(p, candidate, p.At, p.At + SmartBoostBalance.ProposalLifetime), "expiration");
        Require(!SmartBoostBalance.CanSuggest(p, candidate, p.At, p.At - TimeSpan.FromTicks(1)), "clock reversal");
    }
}
