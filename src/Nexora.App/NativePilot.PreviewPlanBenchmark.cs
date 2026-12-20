using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class NativePilot
{
    // One scenario measures the complete real product plans. The second keeps the
    // existing managed limit and explicitly demonstrates incomparable results.
    private bool MeasurePreviewPlanFixture(string parent)
    {
        const int trials = 12;
        var evidence = new List<object>();
        byte[] bytes = new byte[64]; // Deterministic metadata-only cache stand-ins.
        long cutoff = DateTime.UtcNow.AddDays(-7).ToFileTimeUtc();
        var lastWrite = DateTime.FromFileTimeUtc(cutoff).AddDays(-1);
        using var process = Process.GetCurrentProcess();
        foreach (int count in new[] { 500, 520 })
        {
            // Put Unicode fixture contents in own root. Existing benchmark parent
            // has already passed the fixed NTFS/no-reparse checks.
            string child = Path.Combine(parent, "NEXORA-plan15-" + Guid.NewGuid().ToString("N") + " план");
            string cache = Path.Combine(child, "mp4-preview-cache");
            var ownedFiles = new List<string>(count);
            var expected = new HashSet<string>(StringComparer.Ordinal);
            bool childCreated = false, cacheCreated = false;
            try
            {
                Directory.CreateDirectory(child);
                childCreated = true;
                Directory.CreateDirectory(cache);
                cacheCreated = true;
                for (int i = 0; i < count; ++i)
                {
                    bool eligible = i % 4 != 0;
                    string leaf = eligible ? $"preview-{i:x32}-{i:x64}.mp4" : $"защищён-{i}.bin";
                    string path = Path.Combine(cache, leaf);
                    using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        ownedFiles.Add(path);
                        stream.Write(bytes);
                    }
                    File.SetLastWriteTimeUtc(path, lastWrite);
                    if (eligible) _ = expected.Add(leaf);
                }
                (PreviewPlanView Plan, long Ns, long PrivateBytes, long WorkingSet, long CpuTicks) Observe(bool native)
                {
                    process.Refresh();
                    long cpu = process.TotalProcessorTime.Ticks;
                    var watch = Stopwatch.StartNew();
                    var plan = native ? ObservePreviewPlan(child, cutoff, CancellationToken.None) :
                        new PreviewCleanup(child).ObservePreviewPlan(cutoff, CancellationToken.None);
                    long ns = watch.Elapsed.Ticks * 100;
                    process.Refresh();
                    return (plan, ns, process.PrivateMemorySize64, process.WorkingSet64,
                        process.TotalProcessorTime.Ticks - cpu);
                }
                // First pair warms the code/caches without entering timing summaries.
                _ = Observe(false);
                _ = Observe(true);
                for (int trial = 0; trial < trials; ++trial)
                {
                    bool firstNative = trial % 2 == 1;
                    var first = Observe(firstNative);
                    var second = Observe(!firstNative);
                    var m = firstNative ? second : first;
                    var n = firstNative ? first : second;
                    var result = PreviewPlanComparison.Compare(m.Plan, n.Plan);
                    var names = new HashSet<string>();
                    long nBytes = 0;
                    foreach (var fact in n.Plan.Files)
                    {
                        if (fact.LogicalBytes != bytes.Length || !names.Add(fact.Name)) return false;
                        nBytes += fact.LogicalBytes;
                    }
                    if (!n.Plan.Complete || n.Plan.Blocked != 0 || !names.SetEquals(expected) ||
                        n.Plan.Excluded != count / 4 || m.Plan.Blocked != 0 || m.Plan.Complete != (count == 500) ||
                        (count == 500 && (result.State != PreviewPlanState.Match || m.Plan.Excluded != count / 4)) ||
                        (count == 520 && result.State != PreviewPlanState.Incomplete)) return false;
                    evidence.Add(new
                    {
                        trial, count, order = firstNative ? "rust,csharp" : "csharp,rust",
                        outcome = result.State.ToString(),
                        expectedFiles = expected.Count, logicalBytes = nBytes,
                        csharp = new { m.Ns, m.PrivateBytes, m.WorkingSet, m.CpuTicks, selected = m.Plan.Files.Count },
                        rust = new { n.Ns, n.PrivateBytes, n.WorkingSet, n.CpuTicks, selected = n.Plan.Files.Count }
                    });
                }
                foreach (string file in ownedFiles)
                    if (!File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes)) return false;
            }
            finally
            {
                // Remove only the original fixture paths. No recursive deletion.
                foreach (string path in ownedFiles) File.Delete(path);
                if (cacheCreated) Directory.Delete(cache);
                if (childCreated) Directory.Delete(child);
            }
        }

        Console.WriteLine("NEXORA_V15_SCAN_BENCH " + JsonSerializer.Serialize(new
        {
            schema = "nexora.scanner-product-path.v15",
            scope = "MP4 cache metadata planning engines only; hosted Windows; owned immutable Unicode fixture; warmed AB/BA; excludes DLL verification/load and UI",
            sampling = "process-wide snapshots, not per-backend peak; CPU ticks can be below timer resolution; no p99",
            physicalAcceptance = false, outcome = "PASS", evidence
        }));
        return true;
    }
}
