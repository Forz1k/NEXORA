using Nexora.Core;

internal static class AdaptivePowerChecks
{
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void Run(string _)
    {
        var ac = PowerCpuPolicy.Normalize(5, 100, 50);
        var dc = PowerCpuPolicy.Normalize(5, 80, 75);
        var a = new AdaptivePowerSnapshot(AdaptivePowerPolicy.Balanced, 1, ac, dc);
        Require(PowerCpuPolicy.Normalize(101, 0, 255) == new PowerCpuPolicy(null, 0, null), "range/zero");
        Require(PowerCpuPolicy.Normalize(90, 20, 0) == new PowerCpuPolicy(null, null, 0), "inverted range");
        Require(AdaptivePowerPolicy.Source(new WidgetPowerReading(1, 128, 255)) == 1 &&
            AdaptivePowerPolicy.Source(new WidgetPowerReading(0, 1, 10)) == 0 &&
            AdaptivePowerPolicy.Source(new WidgetPowerReading(255, 255, 255)) == null &&
            AdaptivePowerPolicy.Source(null) == null, "source and no invented battery");
        Require(AdaptivePowerPolicy.Stable(a, a, TimeSpan.FromSeconds(1)) == a, "stable snapshot");
        Require(AdaptivePowerPolicy.Stable(a, a with { AcLine = 0 }, TimeSpan.Zero) == null, "source drift");
        Require(AdaptivePowerPolicy.Stable(a, a with { Ac = ac with { Maximum = 90 } }, TimeSpan.Zero) == null, "value drift");
        Require(AdaptivePowerPolicy.Stable(a, a, TimeSpan.FromSeconds(3)) == null &&
            AdaptivePowerPolicy.Stable(a, a, TimeSpan.FromTicks(-1)) == null &&
            AdaptivePowerPolicy.Stable(null, a, TimeSpan.Zero) == null, "invalid time/missing");
        Require(AdaptivePowerPolicy.Stable(a with { Scheme = Guid.Empty }, a with { Scheme = Guid.Empty }, TimeSpan.Zero) == null, "empty GUID");
        Require(AdaptivePowerPolicy.Compare(a, a) is { Result: AdaptivePowerMatch.MatchObservedFields, Compared: 6, Missing: 0 }, "observed match");
        Require(AdaptivePowerPolicy.Compare(a, a with { Scheme = AdaptivePowerPolicy.Performance }) is { Result: AdaptivePowerMatch.Changed, SchemeChanged: true }, "different scheme");
        Require(AdaptivePowerPolicy.Compare(a, a with { AcLine = 0 }) is { Result: AdaptivePowerMatch.Changed, SourceChanged: true }, "different source");
        Require(AdaptivePowerPolicy.Compare(a, a with { Dc = dc with { Epp = 76 } }).Result == AdaptivePowerMatch.Changed, "changed inactive field");
        var incomplete = a with { Ac = ac with { Epp = null } };
        Require(AdaptivePowerPolicy.Compare(incomplete, incomplete) is { Result: AdaptivePowerMatch.Partial, Compared: 5, Missing: 1 }, "unknown must not verify return");
        Require(AdaptivePowerPolicy.Compare(a, a with { AcLine = null }).Result == AdaptivePowerMatch.Partial, "unknown source");
        Require(AdaptivePowerPolicy.Compare(incomplete, incomplete with { Dc = dc with { Maximum = 50 } }).Result == AdaptivePowerMatch.Changed, "known change dominates unknown");
        Require(AdaptivePowerPolicy.Advise(a) == AdaptivePowerAdvice.NoSpecificWarning &&
            AdaptivePowerPolicy.Advise(a with { AcLine = 0 }) == AdaptivePowerAdvice.Battery &&
            AdaptivePowerPolicy.Advise(a with { AcLine = null }) == AdaptivePowerAdvice.UnknownSource &&
            AdaptivePowerPolicy.Advise(a with { Ac = ac with { Maximum = 99 } }) == AdaptivePowerAdvice.ReviewMaximum &&
            AdaptivePowerPolicy.Advise(a with { Ac = ac with { Minimum = 80 } }) == AdaptivePowerAdvice.ReviewMinimum, "advice depends on source");
        var similar = new Guid("381b4222-0000-0000-0000-000000000000");
        Require(AdaptivePowerPolicy.SchemeLabel(similar) == "другая схема", "do not classify by prefix");
    }

    internal static void RunNative(string _)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine("ADAPTIVE_POWER_NATIVE=NOT_RUN_PLATFORM");
            return;
        }
        var before = AdaptivePowerNative.ReadActiveScheme();
        var sample = AdaptivePowerNative.Capture();
        var after = AdaptivePowerNative.ReadActiveScheme();
        if (before == null || sample == null || after == null || before != after || before != sample.Value.Scheme)
        {
            Console.WriteLine("ADAPTIVE_POWER_NATIVE=NOT_AVAILABLE_OR_CHANGED");
            return;
        }
        var comparison = AdaptivePowerPolicy.Compare(sample.Value, sample.Value);
        Console.WriteLine($"ADAPTIVE_POWER_NATIVE=VerifiedReadOnly fields={comparison.Compared}/6 source={(sample.Value.AcLine.HasValue ? "known" : "unknown")}");
        Require(sample.Value.Scheme != Guid.Empty && comparison.Result != AdaptivePowerMatch.Changed, "native snapshot consistency");
    }
}
