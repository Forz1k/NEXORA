using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

const string id = "46bf88a3a5364418b5747fdf91409ae50";
const int pid = 1234;
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
var root = Path.Combine(Path.GetTempPath(), "QA [01] Илья & тест (V2) " + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var path = Path.Combine(root, "verified.v2.json");
int passed = 0;
try
{
    var clips = Contract.Clips.Select(c => Sample(c)).ToArray();
    var worker = new Contract.WorkerReport(Contract.WorkerSchema, Contract.Version, id, "native", pid, "complete", clips);
    Contract.WriteAtomic(path, worker);
    var raw = File.ReadAllText(path);
    Verify("atomic UTF-8 round trip with Cyrillic path and ru-RU decimal culture", () =>
        !File.Exists(path + ".partial") && Contract.ReadWorker(path, id, "native", pid).Clips.SequenceEqual(clips));
    Verify("correct GPU workload verifies functional and performance gates", () =>
    {
        var result = Contract.Classify("native", Contract.Clips[0], clips[0]);
        return result.Functional.Status == "PASS" && result.AppPerformance.Status == "PASS";
    });
    Verify("decoded under-count is functional FAIL and app performance NOT_RUN", () =>
        Contract.Classify("native", Contract.Clips[0], clips[0] with { DecoderFrameCount = 209 }) is
            { Functional: { Status: "FAIL" }, AppPerformance: { Status: "NOT_RUN" } });
    Verify("full decoder with poor commit rate separates functional and app performance", () =>
        Contract.Classify("native", Contract.Clips[0], clips[0] with { AppCommits = 65, SuccessfulCount = 65, AppUpdatesPerSecond = 65d / 7 }) is
            { Functional: { Status: "PASS" }, AppPerformance: { Status: "FAIL" } });
    Verify("RGB low rate is measured as comparison, not granted performance PASS", () =>
        Contract.Classify("rgb", Contract.Clips[0], clips[0] with
             { RendererObserved = "rgb", AppCommits = 65, SuccessfulCount = 65, AppUpdatesPerSecond = 65d / 7 }) is
            { Functional: { Status: "PASS" }, AppPerformance: { Status: "MEASURED" } });
    Verify("shared-mode fallback is not a shared result", () =>
        Contract.Classify("shared", Contract.Clips[0], clips[0] with { RendererObserved = "rgb" }) is
            { Functional: { Status: "NOT_RUN" }, AppPerformance: { Status: "NOT_RUN" } });
    Verify("timeout retains reason and no performance gate", () =>
        Contract.Classify("native", Contract.Clips[0], clips[0] with { Observation = "timeout" }) is
            { Functional: { Status: "FAIL", Reason: "timeout" }, AppPerformance: { Status: "NOT_RUN" } });
    Verify("zero genuinely counted does not pass", () =>
        Contract.Classify("native", Contract.Clips[0], clips[0] with
             { AppCommits = 0, SuccessfulCount = 0, AppUpdatesPerSecond = 0 }) is { Functional: { Reason: "no_app_update" } });
    Verify("valid end with null timing does not get a rate gate", () =>
        Contract.Classify("native", Contract.Clips[0], clips[0] with { P95AppUpdateIntervalMs = null }) is
            { Functional: { Status: "PASS" }, AppPerformance: { Status: "NOT_RUN" } });
    Reject("root case alias", raw.Replace("\"schema_version\": 2", "\"schema_version\": 2, \"SCHEMA_VERSION\": 2"));
    Reject("nested duplicate legacy alias", raw.Replace("\"decoder_frame_count\": 210", "\"decoder_frame_count\": 210, \"decoded\": 210, \"DECODED\": 210"));
    Reject("nested exact duplicate", raw.Replace("\"app_commits\": 210", "\"app_commits\": 211, \"app_commits\": 210"));
    Reject("truncated document", raw[..^10]);
    Reject("unknown schema", raw.Replace("\"schema_version\": 2", "\"schema_version\": 3"));
    Reject("missing required numeric metric", raw.Replace("\"app_commits\": 210,", ""));
    Reject("wrong numeric type", raw.Replace("\"decoder_frame_count\": 210", "\"decoder_frame_count\": \"210\""));
    Reject("wrong or stale run identity", raw.Replace(id, new string('a', 32)));
    Reject("wrong PID", raw.Replace("\"process_id\": 1234", "\"process_id\": 1900"));
    Reject("repeated or misordered clip", raw.Replace("2560x1440-60.mp4", "2560x1440-30.mp4"));
    Reject("fake rate", Mutate(j => j["clips"]![0]!["app_updates_per_second"] = 120));
    Reject("incomplete clip rows", Mutate(j => j["clips"]!.AsArray().RemoveAt(0)));
    Reject("unknown row property", Mutate(j => j["clips"]![0]!["unexpected"] = 50));
    Reject("invalid QPC window", Mutate(j => j["clips"]![0]!["qpc_end"] = 1));
    Reject("negative plausible counters", Mutate(j => j["clips"]![0]!["attempted_count"] = -2));
    Reject("out-of-range expected frames", Mutate(j => j["clips"]![0]!["expected_frames"] = 211));
    Verify("CSV is derived, versioned, non-aliasing and invariant in ru-RU", () =>
    {
        var csv = Path.Combine(root, "app-metrics.v2.csv");
        var fixture = Contract.Classify("native", Contract.Clips[0], clips[0]);
        Contract.WriteMetricCsv(csv, [new(1, "native", 0, new("PASS", "fixture"), [fixture], "worker.v2.json")]);
        var lines = File.ReadAllLines(csv);
        int fields = lines[0].Split(',').Length;
        return lines.Length == 2 && fields == lines[1].Split(',').Length &&
            lines[0].Split(',').Distinct(StringComparer.OrdinalIgnoreCase).Count() == fields &&
            lines[1].StartsWith("2,1,native,1920x1080-30.mp4,PASS,", StringComparison.Ordinal) &&
            !File.Exists(csv + ".partial");
    });
    Console.WriteLine($"{passed} checks passed.");

    void Verify(string name, Func<bool> test)
    {
        if (!test()) throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
        passed++;
    }

    void Reject(string name, string corrupt)
    {
        Verify(name, () =>
        {
            File.WriteAllText(path, corrupt);
            try { Contract.ReadWorker(path, id, "native", pid); return false; }
            catch (Exception ex) when (ex is InvalidDataException or JsonException) { return true; }
        });
    }

    string Mutate(Action<JsonNode> edit)
    {
        var j = JsonNode.Parse(raw)!;
        edit(j);
        return j.ToJsonString();
    }
}
finally { Directory.Delete(root, true); }

static Contract.ClipMetrics Sample(Contract.Clip clip) => new(clip.Name, clip.ExpectedFrames, "ended", "native",
    100, 7100, 1000, clip.ExpectedFrames, clip.ExpectedFrames, clip.ExpectedFrames, clip.ExpectedFrames,
    clip.ExpectedFrames, clip.ExpectedFrames, 0, 0, 0, 0, 7d - 1d / clip.NominalRate,
    clip.NominalRate, 1000d / clip.NominalRate, 1000d / clip.NominalRate, 2, 1, 25.5, 80000000, 20000000, 140);
