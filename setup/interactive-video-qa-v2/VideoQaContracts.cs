using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

internal static class Contract
{
    internal const int Version = 2;
    internal const string WorkerSchema = "nexora.videoqa.worker";
    internal const string RunnerSchema = "nexora.videoqa.runner";
    internal const string MetricsScope = "application-wall-time";
    internal sealed record Clip(string Name, int NominalRate, int ExpectedFrames);
    internal static readonly Clip[] Clips =
    [
        new("1920x1080-30.mp4", 30, 210), new("1920x1080-60.mp4", 60, 420),
        new("2560x1440-30.mp4", 30, 210), new("2560x1440-60.mp4", 60, 420)
    ];
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    internal sealed record Check(string Status, string Reason);
    internal sealed record ClipMetrics(
        string ClipName, int ExpectedFrames, string Observation, string RendererObserved,
        long QpcStart, long QpcEnd, long QpcFrequency, int FrameObservations, int AppCommits,
        long DecoderFrameCount, long ScheduledCount, long AttemptedCount, long SuccessfulCount, long SkippedCount,
        long LockTimeoutCount, long DroppedCount, int LastPresentStatus, double? LastPtsSeconds,
        double? AppUpdatesPerSecond, double? P95AppUpdateIntervalMs, double? P99AppUpdateIntervalMs,
        double? P95DecodeMs, double? P95UpdateWorkMs, double? ProcessCpuOneCorePercent,
        long? ProcessWorkingSetBytes, long? ProcessPrivateBytes, int? ProcessHandleCount);
    internal sealed record WorkerReport(
        string Schema, int SchemaVersion, string RunId, string Mode, int ProcessId,
        string WorkerOutcome, ClipMetrics[] Clips);
    internal sealed record ClipResult(
        string ClipName, Check Functional, Check AppPerformance, ClipMetrics? AppMetrics);
    internal sealed record ModeResult(
        int Repeat, string Mode, int? ExitCode, Check Collection, ClipResult[] Clips, string? WorkerReportFile);
    internal sealed record RunReport(
        string Schema, int SchemaVersion, string RunId, string Build, DateTimeOffset StartedUtc,
        DateTimeOffset FinishedUtc, string PerformanceScope, object? Display, int RequestedRepeats, Check RunnerOutcome,
        Check PresentMon, Check BakedVideo, List<ModeResult> Runs);

    internal static void WriteAtomic<T>(string path, T data)
    {
        string partial = path + ".partial";
        using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, data, Json);
            stream.Flush(flushToDisk: true);
        }
        File.Move(partial, path);
    }

    internal static void WriteMetricCsv(string path, IEnumerable<ModeResult> runs)
    {
        using var stream = new FileStream(path + ".partial", FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream);
        writer.WriteLine("schema_version,repeat_index,requested_renderer,clip_name,functional_status,functional_reason,app_performance_status,app_performance_reason,expected_decoder_frames,observed_decoder_frames,app_commit_count,app_updates_per_second,p95_app_update_interval_ms,p99_app_update_interval_ms");
        foreach (var run in runs)
            foreach (var clip in run.Clips)
            {
                var m = clip.AppMetrics;
                // Only canonical mode/fixture/status/reason values are exported. No user paths or console output.
                writer.WriteLine(FormattableString.Invariant(
                    $"{Version},{run.Repeat},{run.Mode},{clip.ClipName},{clip.Functional.Status},{clip.Functional.Reason},{clip.AppPerformance.Status},{clip.AppPerformance.Reason},{m?.ExpectedFrames},{m?.DecoderFrameCount},{m?.AppCommits},{m?.AppUpdatesPerSecond},{m?.P95AppUpdateIntervalMs},{m?.P99AppUpdateIntervalMs}"));
            }
        writer.Flush();
        stream.Flush(true);
        writer.Dispose();
        File.Move(path + ".partial", path);
    }

    internal static WorkerReport ReadWorker(string path, string runId, string mode, int pid)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 2 or > 131072) throw new InvalidDataException("Worker report length");
        using var doc = JsonDocument.Parse(stream, new() { MaxDepth = 16 });
        RejectAliases(doc.RootElement);
        // All scalars, including value types, must exist. Missing numeric fields may otherwise become 0.
        RequireShape(doc.RootElement, typeof(WorkerReport));
        var report = doc.RootElement.Deserialize<WorkerReport>(Json) ?? throw new InvalidDataException("Missing worker report");
        if (report.Schema != WorkerSchema || report.SchemaVersion != Version || report.RunId != runId ||
            report.Mode != mode || report.ProcessId != pid || report.Clips == null)
            throw new InvalidDataException("Worker identity mismatch");
        if (report.WorkerOutcome is not ("complete" or "desktop_changed"))
            throw new InvalidDataException("Unknown worker outcome");
        if (report.WorkerOutcome == "complete" && report.Clips.Length != Clips.Length ||
            report.Clips.Length > Clips.Length)
            throw new InvalidDataException("Wrong number of clip rows");
        for (int i = 0; i < report.Clips.Length; i++)
        {
            var r = report.Clips[i];
            if (r == null || r.ClipName != Clips[i].Name || r.ExpectedFrames != Clips[i].ExpectedFrames)
                throw new InvalidDataException("Unexpected clip row");
            ValidateMetrics(r);
        }
        return report;
    }

    private static void RejectAliases(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in element.EnumerateObject())
            {
                if (!names.Add(p.Name)) throw new InvalidDataException("Duplicate field");
                RejectAliases(p.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var value in element.EnumerateArray()) RejectAliases(value);
    }

    private static void RequireShape(JsonElement element, Type record)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid object");
        foreach (var property in record.GetProperties())
        {
            var name = JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name);
            if (!element.TryGetProperty(name, out var value)) throw new InvalidDataException("Missing field: " + name);
            if (property.PropertyType == typeof(ClipMetrics[]))
            {
                if (value.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Invalid clip rows");
                foreach (var row in value.EnumerateArray()) RequireShape(row, typeof(ClipMetrics));
            }
        }
    }

    private static void ValidateMetrics(ClipMetrics r)
    {
        if (r.Observation is not ("ended" or "media_failed" or "timeout" or "worker_error") ||
            r.RendererObserved is not ("rgb" or "shared" or "native" or "unknown") ||
            r.QpcFrequency is < 1 or > 100_000_000_000 || r.QpcStart < 0 || r.QpcEnd <= r.QpcStart ||
            r.QpcEnd - r.QpcStart > r.QpcFrequency * 30 ||
            r.FrameObservations < 0 || r.AppCommits < 0 || r.AppCommits > r.FrameObservations ||
            r.DecoderFrameCount < 0 || r.ScheduledCount < 0 || r.AttemptedCount < 0 || r.SuccessfulCount < 0 ||
            r.SkippedCount < 0 || r.LockTimeoutCount < 0 || r.DroppedCount < 0 ||
            r.ScheduledCount > r.DecoderFrameCount || r.AttemptedCount > r.ScheduledCount ||
            r.SuccessfulCount > r.AttemptedCount || r.FrameObservations > r.ScheduledCount ||
            r.ProcessWorkingSetBytes < 0 || r.ProcessPrivateBytes < 0 || r.ProcessHandleCount < 0)
            throw new InvalidDataException("Inconsistent metrics");
        foreach (double? sample in new[] {r.LastPtsSeconds, r.AppUpdatesPerSecond, r.P95AppUpdateIntervalMs,
                     r.P99AppUpdateIntervalMs, r.P95DecodeMs, r.P95UpdateWorkMs, r.ProcessCpuOneCorePercent})
            if (sample.HasValue && (!double.IsFinite(sample.Value) || sample.Value < 0))
                throw new InvalidDataException("Invalid metric value");
        if (r.AppUpdatesPerSecond.HasValue && Math.Abs(r.AppUpdatesPerSecond.Value -
             r.AppCommits * (double)r.QpcFrequency / (r.QpcEnd - r.QpcStart)) > .00001)
            throw new InvalidDataException("Rate does not match count and time");
    }

    internal static ClipResult Classify(string mode, Clip clip, ClipMetrics r)
    {
        ClipResult NoPerf(string state, string reason) =>
            new(clip.Name, new(state, reason), new("NOT_RUN", "invalid_functional_sample"), r);
        if (r.Observation != "ended")
            return NoPerf("FAIL", r.Observation);
        if (r.DecoderFrameCount != clip.ExpectedFrames || r.FrameObservations != clip.ExpectedFrames ||
            r.ScheduledCount != clip.ExpectedFrames || r.SuccessfulCount != r.AppCommits ||
            r.LastPtsSeconds is null || Math.Abs(r.LastPtsSeconds.Value - (7d - 1d / clip.NominalRate)) > .08)
            return NoPerf("FAIL", "incomplete_or_mixed_decode");
        if (r.AppCommits == 0) return NoPerf("FAIL", "no_app_update");
        if (mode == "shared" && r.RendererObserved == "rgb")
            return NoPerf("NOT_RUN", "shared_fell_back_to_rgb");
        if (mode != r.RendererObserved)
            return NoPerf("FAIL", "requested_renderer_not_observed");

        var functional = new Check("PASS", "complete_decoder_and_app_updates");
        var rate = r.AppUpdatesPerSecond;
        var performance = rate is null || r.AppCommits < 2 || r.P95AppUpdateIntervalMs is null ||
            r.P99AppUpdateIntervalMs is null
            ? new Check("NOT_RUN", "insufficient_app_intervals")
            : mode == "rgb" ? new Check("MEASURED", "comparison_only_no_rgb_rate_gate")
            : r.AppCommits * 100 >= 95 * clip.ExpectedFrames && rate.Value >= .9 * clip.NominalRate
                ? new Check("PASS", "application_rate_gate")
                : new Check("FAIL", "below_application_rate_gate");
        return new(clip.Name, functional, performance, r);
    }
}
