namespace Nexora.Core;

// Select immutable, retained windows by identity. The lab never captures or changes a process.
internal readonly record struct BenchmarkWindowKey(Guid Session, Guid Window);
internal sealed record BenchmarkWindow(HubRecord Record, HubFrameWindow Window, Guid Scope);
internal enum BenchmarkBlock { None, Missing, Scope, Order, Duration, Conditions }
internal readonly record struct BenchmarkMetric(double A, double B)
{
    internal double Difference => B - A;
    internal double? Percent => A > 0 && double.IsFinite(100 * (B / A - 1)) ? 100 * (B / A - 1) : null;
}
internal sealed record BenchmarkPair(BenchmarkMetric MeanFps, BenchmarkMetric MeanMs, BenchmarkMetric? Low1,
    BenchmarkMetric? Low01, BenchmarkMetric SlowSeconds, BenchmarkMetric Hitches);
internal readonly record struct BenchmarkResult(BenchmarkBlock Block, BenchmarkPair? Pair);
internal sealed record BenchmarkMachineSide(double Peak, int Samples, double SampledSeconds);
internal sealed record BenchmarkMachinePair(BenchmarkMachineSide? A, BenchmarkMachineSide? B, bool ComparableCoverage);

internal static class BenchmarkLab
{
    // Same receipt boundary as the original GamingSessionComparison. A common game title
    // or manually entered label is never a substitute for an opt-in scope receipt.
    internal static BenchmarkWindow? Resolve(BenchmarkWindowKey key, HubRecord[] history,
        HubFrameReport[] reports, GameScopeReceipt[] receipts)
    {
        if (key.Session == Guid.Empty || key.Window == Guid.Empty ||
            history.Length > GameLibraryData.HistoryLimit || reports.Length > GameLibraryData.HistoryLimit ||
            receipts.Length > GameLibraryData.HistoryLimit) return null;
        var rows = history.Where(x => x.Id == key.Session).ToArray();
        var stored = reports.Where(x => x.Session == key.Session).ToArray();
        var scopes = receipts.Where(x => x.Session == key.Session).ToArray();
        if (rows.Length != 1 || stored.Length != 1 || scopes.Length != 1 ||
            scopes[0].Scope == Guid.Empty || stored[0].Windows is not { Length: >= 1 and <= HubFrameAnalysis.PerSession })
            return null;
        var windows = stored[0].Windows;
        if (!windows.All(HubFrameAnalysis.Valid) || windows.Select(x => x.Key).Distinct().Count() != windows.Length ||
            reports.Sum(x => x.Windows.Count(w => w.Key == key.Window)) != 1) return null;
        var w = windows.FirstOrDefault(x => x.Key == key.Window);
        return w != null && Qualified(rows[0], w) ? new(rows[0], w, scopes[0].Scope) : null;
    }

    // This is intentionally a *window* experiment, not a whole-session comparison.
    // A short measured episode in a long game session can qualify independently.
    private static bool Qualified(HubRecord row, HubFrameWindow w)
    {
        if (row.Id == Guid.Empty || row.StartUtc == default || row.End != HubEnd.NoLongerRunning ||
            row.ElapsedSeconds is < 10 or > 31_536_000 || row.ForegroundSeconds < 0 ||
            row.ForegroundSeconds > row.ElapsedSeconds || !HubFrameAnalysis.Valid(w) ||
            w.Seconds is < 10 or > 35 || w.Frames < 300 ||
            w.Excluded > .05 * ((double)w.Frames + w.Excluded)) return false;
        double end = (w.EndUtc - row.StartUtc).TotalSeconds;
        return end >= w.Seconds - 1 && end <= row.ElapsedSeconds + 1 &&
            row.ForegroundSeconds + 1 >= w.Seconds && double.IsFinite(w.MeanFps) && w.MeanFps > 0;
    }

    internal static BenchmarkResult Compare(BenchmarkWindow? a, BenchmarkWindow? b, bool confirmed)
    {
        if (a == null || b == null || !Qualified(a.Record, a.Window) || !Qualified(b.Record, b.Window))
            return new(BenchmarkBlock.Missing, null);
        if (a.Scope == Guid.Empty || a.Scope != b.Scope) return new(BenchmarkBlock.Scope, null);
        if (a.Record.Id == b.Record.Id || a.Window.Key == b.Window.Key ||
            a.Record.StartUtc >= b.Record.StartUtc ||
            (b.Record.StartUtc - a.Record.StartUtc).TotalSeconds < a.Record.ElapsedSeconds - 1 ||
            a.Window.EndUtc >= b.Window.EndUtc)
            return new(BenchmarkBlock.Order, null);
        if (Math.Min(a.Window.Seconds, b.Window.Seconds) < .9 * Math.Max(a.Window.Seconds, b.Window.Seconds))
            return new(BenchmarkBlock.Duration, null);
        if (!confirmed) return new(BenchmarkBlock.Conditions, null);

        var x = a.Window; var y = b.Window;
        static BenchmarkMetric? Both(double? a, double? b) => a is > 0 && b is > 0
            && double.IsFinite(a.Value) && double.IsFinite(b.Value) ? new(a.Value, b.Value) : null;
        return new(BenchmarkBlock.None, new(new(x.MeanFps, y.MeanFps),
            new(1000 / x.MeanFps, 1000 / y.MeanFps),
            Both(x.Low1, y.Low1), Both(x.Low01, y.Low01),
            new(x.SlowSeconds, y.SlowSeconds), new(x.RepeatedHitches, y.RepeatedHitches)));
    }

    // Existing machine receipts have no per-window alignment or verified adapter identity.
    // Even comparable sampled coverage permits only a descriptive peak comparison.
    internal static BenchmarkMachinePair Machine(BenchmarkWindow a, BenchmarkWindow b, MachineSummary[] reports, HubSensor sensor)
    {
        BenchmarkMachineSide? Side(BenchmarkWindow w)
        {
            if (reports.Length > GameLibraryData.HistoryLimit) return null;
            var found = reports.Where(x => x.Session == w.Record.Id).ToArray();
            if (found.Length != 1 || !MachineCapture.Valid(found[0])) return null;
            var m = found[0].Metrics.SingleOrDefault(x => x.Sensor == sensor);
            if (m == null || m.SampledSeconds > w.Record.ForegroundSeconds + 1 ||
                m.SampledSeconds > w.Record.ElapsedSeconds + 1) return null;
            return new(m.Maximum, m.Samples, m.SampledSeconds);
        }
        var left = Side(a); var right = Side(b);
        bool coverage = left is { Samples: >= 3, SampledSeconds: >= 10 } &&
            right is { Samples: >= 3, SampledSeconds: >= 10 } &&
            Math.Min(left.SampledSeconds, right.SampledSeconds) >= .9 * Math.Max(left.SampledSeconds, right.SampledSeconds) &&
            Math.Min(left.Samples, right.Samples) >= .8 * Math.Max(left.Samples, right.Samples);
        return new(left, right, coverage);
    }
}
