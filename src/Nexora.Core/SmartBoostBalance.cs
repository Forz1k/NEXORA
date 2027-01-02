namespace Nexora.Core;

internal readonly record struct SmartBoostSystemSample(SystemCpuCounters Counters, TimeSpan At);
internal readonly record struct SmartBoostPressure(double MinimumPercent, bool Sustained, TimeSpan At);

// Advisory-only policy. No actuator, process access or persisted authorization.
internal static class SmartBoostBalance
{
    internal static readonly TimeSpan ProposalLifetime = TimeSpan.FromSeconds(15);

    internal static SmartBoostPressure? MeasurePressure(SmartBoostSystemSample? a,
        SmartBoostSystemSample? b, SmartBoostSystemSample? c)
    {
        if (a is not { } first || b is not { } middle || c is not { } last ||
            first.At < TimeSpan.Zero || first.At >= middle.At || middle.At >= last.At)
            return null;
        var x = Rate(first, middle);
        var y = Rate(middle, last);
        if (x is not double left || y is not double right) return null;
        var minimum = Math.Min(left, right);
        return new(minimum, minimum >= 85, last.At);
    }

    private static double? Rate(SmartBoostSystemSample a, SmartBoostSystemSample b)
    {
        var elapsed = b.At - a.At;
        return elapsed >= TimeSpan.FromSeconds(1) && elapsed <= TimeSpan.FromSeconds(4)
            ? SystemCpuRate.FromSamples(a.Counters, b.Counters, elapsed) : null;
    }

    internal static bool IsFresh(TimeSpan at, TimeSpan now) =>
        at >= TimeSpan.Zero && now >= at && now - at < ProposalLifetime;

    internal static bool CanSuggest(SmartBoostPressure pressure, SmartBoostCpuEvidence candidate,
        TimeSpan candidateAt, TimeSpan now) =>
        pressure.Sustained && double.IsFinite(pressure.MinimumPercent) &&
        pressure.MinimumPercent is >= 85 and <= 100 && candidate.Sustained &&
        double.IsFinite(candidate.MinimumPercent) && double.IsFinite(candidate.MeanPercent) &&
        candidate.MinimumPercent > 0 && candidate.MeanPercent >= candidate.MinimumPercent &&
        candidate.MeanPercent <= 100 && IsFresh(pressure.At, now) && IsFresh(candidateAt, now) &&
        (candidateAt - pressure.At).Duration() <= TimeSpan.FromSeconds(1);
}
