using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class NativePilot
{
    // Bounded fixture oracle (one small tuple per ordinal, at most 100k). The
    // observed providers only emit pages; enumeration order does not affect parity.
    private readonly record struct FixtureIdentity(uint Volume, ulong Id, long Modified, long Bytes);
    private sealed record PlanTrial(long Ns, long PrivateBytes, long WorkingSet, long CpuTicks,
        long AllocatedManagedBytes, int Pages, int MaxPage, int Selected);

    private bool MeasurePreviewPlanFixture(string parent)
    {
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted") return false;
        var evidence = new List<object>();
        var notRun = new List<object>();
        byte[] bytes = new byte[64]; // Synthetic owned metadata-only cache stand-ins.
        long cutoff = DateTime.UtcNow.AddDays(-7).ToFileTimeUtc();
        var lastWrite = DateTime.FromFileTimeUtc(cutoff).AddDays(-1);
        using var process = Process.GetCurrentProcess();
        static string Leaf(int i) => i % 4 == 0 ? $"защищён-{i}.bin" : $"preview-{i:x32}-{i:x64}.mp4";
        foreach (int count in new[] { 500, 520, 1000, 10000, 100000 })
        {
            if (count == 100000 && (Environment.GetEnvironmentVariable("NEXORA_V16_LARGE_FIXTURE") != "hosted"
                || new DriveInfo(Path.GetPathRoot(parent)!).AvailableFreeSpace < 3L * 1024 * 1024 * 1024))
            {
                notRun.Add(new { count, reason = "Requires explicit hosted extended job and >=3 GiB free" });
                continue;
            }
            int trials = count <= 1000 ? 6 : count == 10000 ? 4 : 2;
            string child = Directory.CreateTempSubdirectory("NEXORA-plan16-").FullName;
            string cache = Path.Combine(child,"план","mp4-preview-cache");
            string profile = Path.GetDirectoryName(cache)!;
            int created = 0;
            try
            {
                Directory.CreateDirectory(cache);
                for (int i = 0; i < count; ++i)
                {
                    string path = Path.Combine(cache, Leaf(i));
                    using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        created++;
                        stream.Write(bytes);
                    }
                    File.SetLastWriteTimeUtc(path,lastWrite);
                }
                (PlanTrial Metrics, FixtureIdentity[] Facts) Observe(bool native)
                {
                    var facts = new FixtureIdentity[count];
                    int pages = 0, selected = 0, maxPage = 0;
                    void Sink(IReadOnlyList<PreviewPlanFact> page)
                    {
                        if (page.Count == 0) throw new InvalidDataException("Empty data page");
                        pages++; maxPage = Math.Max(maxPage,page.Count);
                        foreach (var fact in page)
                        {
                            // Parse only 8 known ordinal digits then compare the entire leaf.
                            if (fact.Name.Length != 109 || !int.TryParse(fact.Name.AsSpan(32,8),
                                NumberStyles.HexNumber,CultureInfo.InvariantCulture,out int i)
                                || i < 0 || i >= count || i % 4 == 0 || fact.Name != Leaf(i) || facts[i].Id != 0
                                || fact.FileId == 0 || fact.Modified <= 0 || fact.LogicalBytes != bytes.Length)
                                throw new InvalidDataException("Invalid, duplicate or unowned fact");
                            facts[i] = new(fact.Volume,fact.FileId,fact.Modified,fact.LogicalBytes);
                            selected++;
                        }
                    }
                    process.Refresh();
                    long cpu = process.TotalProcessorTime.Ticks, allocated = GC.GetTotalAllocatedBytes();
                    long stamp = Stopwatch.GetTimestamp();
                    var report = native ? ObservePreviewPages(profile,cutoff,CancellationToken.None,Sink) :
                        new PreviewCleanup(profile).ObservePlanPages(cutoff,CancellationToken.None,Sink);
                    long ns = Stopwatch.GetElapsedTime(stamp).Ticks * 100;
                    process.Refresh();
                    if (report.State != PreviewScanState.Complete || report.Visited != count || report.Blocked != 0
                        || report.Excluded != count / 4 || report.Selected != selected || selected != count - count / 4)
                        throw new InvalidDataException("Incomplete planner output for owned immutable fixture");
                    return (new(ns,process.PrivateMemorySize64,process.WorkingSet64,
                        process.TotalProcessorTime.Ticks - cpu,GC.GetTotalAllocatedBytes()-allocated,
                        pages,maxPage,selected),facts);
                }
                // Validate full metadata parity after every pair, including the unmeasured warmup.
                for (int trial = -1; trial < trials; ++trial)
                {
                    bool nativeFirst = trial >= 0 && trial % 2 == 1;
                    var first = Observe(nativeFirst); var second = Observe(!nativeFirst);
                    if (!first.Facts.AsSpan().SequenceEqual(second.Facts)) return false;
                    if (trial >= 0) evidence.Add(new {
                        trial,count,order = nativeFirst ? "rust,csharp" : "csharp,rust",outcome = "Match",
                        expectedFiles = first.Metrics.Selected,logicalBytes = (long)first.Metrics.Selected * bytes.Length,
                        csharp = nativeFirst ? second.Metrics : first.Metrics,rust = nativeFirst ? first.Metrics : second.Metrics
                    });
                }
            }
            finally
            {
                // Isolated CI directory only; never recursively delete extras.
                for (int i = 0; i < created; i++) File.Delete(Path.Combine(cache,Leaf(i)));
                if (Directory.Exists(cache)) Directory.Delete(cache);
                if (Directory.Exists(profile)) Directory.Delete(profile);
                Directory.Delete(child);
            }
        }
        Console.WriteLine("NEXORA_V16_SCAN_BENCH " + JsonSerializer.Serialize(new
        {
            schema="nexora.scanner-product-path.v16",
            scope="Both product MP4 normalized streaming providers + same exact fixture oracle, hosted Windows only; excludes packaging, cold caches, deletion and UI",
            sampling="Process-wide end snapshots, not isolated peaks. Fixed oracle arrays same size for both; managed allocation excludes Rust allocations. Warm AB/BA; no tail percentiles.",
            physicalAcceptance=false,outcome="PASS",evidence,notRun
        }));
        return true;
    }
}
