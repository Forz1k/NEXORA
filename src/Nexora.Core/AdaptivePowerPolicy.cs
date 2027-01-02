namespace Nexora.Core;

internal readonly record struct PowerCpuPolicy(byte? Minimum, byte? Maximum, byte? Epp)
{
    internal static PowerCpuPolicy Normalize(uint? min, uint? max, uint? epp)
    {
        static byte? Percent(uint? x) => x is <= 100 ? (byte)x.Value : null;
        byte? lo = Percent(min), hi = Percent(max);
        if (lo.HasValue && hi.HasValue && lo.Value > hi.Value) { lo = null; hi = null; }
        return new(lo, hi, Percent(epp));
    }

    internal byte?[] Values() => [Minimum, Maximum, Epp];
}

internal readonly record struct AdaptivePowerSnapshot(Guid Scheme, byte? AcLine, PowerCpuPolicy Ac, PowerCpuPolicy Dc);
internal enum AdaptivePowerMatch { Changed, Partial, MatchObservedFields }
internal readonly record struct AdaptivePowerComparison(AdaptivePowerMatch Result, int Compared, int Missing, bool SchemeChanged, bool SourceChanged);
internal enum AdaptivePowerAdvice { UnknownSource, Battery, ReviewMaximum, ReviewMinimum, NoSpecificWarning }

internal static class AdaptivePowerPolicy
{
    internal static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    internal static readonly Guid Performance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    internal static readonly Guid Saver = new("a1841308-3541-4fab-bc81-f71556f20b4a");

    internal static string SchemeLabel(Guid scheme) => scheme == Balanced ? "баланс" :
        scheme == Performance ? "производительность" : scheme == Saver ? "экономия" : "другая схема";

    internal static byte? Source(WidgetPowerReading? source) =>
        source is { AcLine: <= 1 } value ? value.AcLine : null;

    // Two identical observations are a consistency check only, not an atomic OS snapshot.
    internal static AdaptivePowerSnapshot? Stable(AdaptivePowerSnapshot? first, AdaptivePowerSnapshot? second, TimeSpan elapsed)
        => first is { } a && a.Scheme != Guid.Empty && second == a &&
            elapsed >= TimeSpan.Zero && elapsed <= TimeSpan.FromSeconds(2) ? a : null;

    // No assignment, write, or proof of full restoration is inferred from these six fields.
    internal static AdaptivePowerComparison Compare(AdaptivePowerSnapshot baseline, AdaptivePowerSnapshot current)
    {
        bool schemeChanged = baseline.Scheme != current.Scheme;
        bool sourceChanged = baseline.AcLine.HasValue && current.AcLine.HasValue && baseline.AcLine != current.AcLine;
        bool changed = schemeChanged || sourceChanged;
        int compared = 0, missing = 0;
        var a = baseline.Ac.Values().Concat(baseline.Dc.Values()).ToArray();
        var b = current.Ac.Values().Concat(current.Dc.Values()).ToArray();
        for (int i = 0; i < a.Length; i++)
        {
            if (!a[i].HasValue || !b[i].HasValue) { missing++; continue; }
            compared++;
            if (a[i] != b[i]) changed = true;
        }
        return new(changed ? AdaptivePowerMatch.Changed :
            missing != 0 || baseline.AcLine is not (0 or 1) || current.AcLine is not (0 or 1) ||
            baseline.Scheme == Guid.Empty ? AdaptivePowerMatch.Partial : AdaptivePowerMatch.MatchObservedFields,
            compared, missing, schemeChanged, sourceChanged);
    }

    internal static AdaptivePowerAdvice Advise(AdaptivePowerSnapshot snapshot) => snapshot.AcLine switch
    {
        0 => AdaptivePowerAdvice.Battery,
        1 when snapshot.Ac.Maximum is < 100 => AdaptivePowerAdvice.ReviewMaximum,
        1 when snapshot.Ac.Minimum is >= 80 => AdaptivePowerAdvice.ReviewMinimum,
        1 => AdaptivePowerAdvice.NoSpecificWarning,
        _ => AdaptivePowerAdvice.UnknownSource
    };
}
