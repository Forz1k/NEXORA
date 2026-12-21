using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class NativePilot
{
    private const string IsolatedWorkerV17 = "--qa-isolated-plan-worker-v17";
    private const string BenchMarkerV17 = "NEXORA_V17_ISOLATED_PLAN ";
    private sealed record IsolatedMetrics(long ElapsedNs, long CpuTicks, long ClrAllocatedBytes,
        ulong? LogicalReadTransferBytes, ulong? LogicalWriteTransferBytes, long ProcessPeakWorkingSet,
        long WorkEndPrivateBytes, int Selected, long Excluded, string ExactPlanDigest);
    [StructLayout(LayoutKind.Sequential)]
    private struct CounterSetV17
    {
        internal ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
    }
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessIoCounters(Microsoft.Win32.SafeHandles.SafeProcessHandle process,
        out CounterSetV17 counters);

    private static bool IsolatedCountV17(string s, out int n) =>
        int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out n) &&
        n is 500 or 520 or 1000 or 10000 or 100000;

    private static string IsolatedLeafV17(int i) =>
        i % 4 == 0 ? $"защищён-{i}.bin" : $"preview-{i:x32}-{i:x64}.mp4";

    internal static int RunIsolatedPlanV17(string[] args)
    {
        try
        {
            if (!IsPackaged || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045) ||
                RuntimeInformation.ProcessArchitecture != Architecture.X64) return 2;
            if (args is [IsolatedWorkerV17, var engine, var scope, var count, var cutoff] &&
                engine is "rust" or "csharp" && IsolatedCountV17(count, out int n) &&
                long.TryParse(cutoff, NumberStyles.None, CultureInfo.InvariantCulture, out long age))
            {
                var metric = ObserveIsolatedPlanV17(engine, scope, n, age);
                Console.WriteLine(BenchMarkerV17 + JsonSerializer.Serialize(metric));
                return 0;
            }
            if (args.Length != 3 || args[0] != "--qa-isolated-plan-v17" ||
                args[2] != "--confirm-synthetic-fixture" || !IsolatedCountV17(args[1], out int size)) return 2;
            return RunIsolatedControllerV17(size);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException or JsonException
            or System.ComponentModel.Win32Exception or CryptographicException)
        {
            Console.Error.WriteLine("V17 isolated plan failed: " + ex.GetType().Name);
            return 1;
        }
    }

    private static string BenchmarkTempV17()
    {
        string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var volume = new DriveInfo(Path.GetPathRoot(temp)!);
        if (volume.DriveType != DriveType.Fixed || volume.DriveFormat != "NTFS")
            throw new InvalidDataException("A fixed NTFS fixture volume is required.");
        for (string? p = temp; p is not null; p = Path.GetDirectoryName(p))
            if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("The temp directory chain must be direct.");
        return temp;
    }

    internal static int RunPlanFrameV18(string[] args)
    {
        if (!IsPackaged || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045) ||
            RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            args is not ["--qa-plan-frame-v18", var engine, var scope, var count, var cutoff] ||
            engine is not ("rust" or "csharp") || !IsolatedCountV17(count, out int n) || n == 500 ||
            !long.TryParse(cutoff, NumberStyles.None, CultureInfo.InvariantCulture, out long age) || age <= 0)
            return 2;
        try
        {
            var frame = new byte[n * 28];
            var result = ObserveIsolatedPlanV17(engine, scope, n, age, frame);
            Span<byte> header = stackalloc byte[24];
            "NXP18MAP"u8.CopyTo(header);
            BinaryPrimitives.WriteInt64LittleEndian(header[8..], result.ElapsedNs);
            BinaryPrimitives.WriteUInt32LittleEndian(header[16..], (uint)n);
            BinaryPrimitives.WriteUInt32LittleEndian(header[20..], (uint)result.Selected);
            using var output = Console.OpenStandardOutput();
            output.Write(header);
            output.Write(frame);
            output.Flush();
            return 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or OperationCanceledException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException
            or System.ComponentModel.Win32Exception or CryptographicException)
        {
            string stage = ex.Message switch
            {
                "Not a direct benchmark fixture." => "temp_root",
                "Unsafe fixture directory." => "fixture_directory",
                "Unexpected file in owned fixture." => "entry_identity",
                "Incomplete planner output." => "incomplete_plan",
                "A fixed NTFS fixture volume is required." => "fixture_volume",
                "The temp directory chain must be direct." => "temp_ancestry",
                _ => "other"
            };
            Console.Error.WriteLine("V18 owned plan failed: " + ex.GetType().Name + "/" + stage);
            return 1;
        }
    }

    private static IsolatedMetrics ObserveIsolatedPlanV17(string engine, string scope, int count, long cutoff,
        byte[]? frame = null)
    {
        string temp = BenchmarkTempV17();
        if (!Path.IsPathFullyQualified(scope) || Path.GetFullPath(scope) != scope ||
            !string.Equals(Path.GetDirectoryName(scope), temp, StringComparison.OrdinalIgnoreCase) ||
            !(frame is null ? Path.GetFileName(scope).StartsWith("NEXORA-plan17-", StringComparison.Ordinal)
                : System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(scope), @"\ANEXORA-plan18-[a-f0-9]{32}\z")))
            throw new InvalidDataException("Not a direct benchmark fixture.");
        string profile = Path.Combine(scope, "самопроверка");
        string cache = Path.Combine(profile, "mp4-preview-cache");
        foreach (var path in new[] {scope, profile, cache})
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint))
                != FileAttributes.Directory) throw new InvalidDataException("Unsafe fixture directory.");
        var proof = new FixtureIdentity[count];
        int selected = 0;
        void Sink(IReadOnlyList<PreviewPlanFact> page)
        {
            foreach (var f in page)
            {
                if (f.Name.Length != 109 || !int.TryParse(f.Name.AsSpan(32,8),
                    NumberStyles.HexNumber,CultureInfo.InvariantCulture,out int i) ||
                    i < 0 || i >= count || i % 4 == 0 || f.Name != IsolatedLeafV17(i) ||
                    proof[i].Id != 0 || f.FileId == 0 || f.Modified <= 0 || f.LogicalBytes != 64)
                    throw new InvalidDataException("Unexpected file in owned fixture.");
                proof[i] = new(f.Volume, f.FileId, f.Modified, f.LogicalBytes);
                selected++;
            }
        }
        using var native = engine == "rust" ? OpenPackaged() : null;
        using var process = Process.GetCurrentProcess();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        long allocated = GC.GetTotalAllocatedBytes(precise:true);
        long cpu = process.TotalProcessorTime.Ticks;
        bool before = GetProcessIoCounters(process.SafeHandle, out var ioBefore);
        long start = Stopwatch.GetTimestamp();
        var report = native is not null ? native.ObservePreviewPages(profile,cutoff,deadline.Token,Sink) :
            new PreviewCleanup(profile).ObservePlanPages(cutoff,deadline.Token,Sink);
        long ns = Stopwatch.GetElapsedTime(start).Ticks * 100;
        bool after = GetProcessIoCounters(process.SafeHandle, out var ioAfter);
        process.Refresh();
        long cpuTicks = process.TotalProcessorTime.Ticks - cpu;
        long allocatedDelta = GC.GetTotalAllocatedBytes(precise:true) - allocated;
        if (report.State != PreviewScanState.Complete || report.Visited != count ||
            report.Blocked != 0 || report.Excluded != count / 4 || report.Selected != selected ||
            selected != count - count / 4) throw new InvalidDataException("Incomplete planner output.");
        using var digest = frame is null ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        Span<byte> record = stackalloc byte[28];
        for (int i = 0; i < proof.Length; ++i)
        {
            var f = proof[i];
            BinaryPrimitives.WriteUInt32LittleEndian(record, f.Volume);
            BinaryPrimitives.WriteUInt64LittleEndian(record[4..], f.Id);
            BinaryPrimitives.WriteInt64LittleEndian(record[12..], f.Modified);
            BinaryPrimitives.WriteInt64LittleEndian(record[20..], f.Bytes);
            if (frame is null) digest!.AppendData(record);
            else record.CopyTo(frame.AsSpan(i * 28, 28));
        }
        return new(ns,cpuTicks,allocatedDelta,
            before && after && ioAfter.ReadBytes >= ioBefore.ReadBytes ? ioAfter.ReadBytes - ioBefore.ReadBytes : null,
            before && after && ioAfter.WriteBytes >= ioBefore.WriteBytes ? ioAfter.WriteBytes - ioBefore.WriteBytes : null,
            process.PeakWorkingSet64,process.PrivateMemorySize64,selected,report.Excluded,
            digest is null ? string.Empty : Convert.ToHexString(digest.GetHashAndReset()));
    }

    private static Microsoft.Win32.SafeHandles.SafeFileHandle PinIsolatedDirectoryV17(string path)
    {
        var handle = CreateFileW(path,ReadAttributes,3,IntPtr.Zero,3,OpenReparsePoint | BackupSemantics,IntPtr.Zero);
        try { RequireExact(handle,path,directory:true); return handle; }
        catch { handle.Dispose(); throw; }
    }

    private static int RunIsolatedControllerV17(int count)
    {
        string temp = BenchmarkTempV17();
        if (new DriveInfo(Path.GetPathRoot(temp)!).AvailableFreeSpace < 3L*1024*1024*1024) return 2;
        long cutoff = DateTime.UtcNow.AddDays(-7).ToFileTimeUtc();
        string scope = Directory.CreateTempSubdirectory("NEXORA-plan17-").FullName;
        using var rootLease = PinIsolatedDirectoryV17(scope);
        string profile = Path.Combine(scope,"самопроверка");
        Directory.CreateDirectory(profile);
        using var profileLease = PinIsolatedDirectoryV17(profile);
        string cache = Path.Combine(profile,"mp4-preview-cache");
        Directory.CreateDirectory(cache);
        using var cacheLease = PinIsolatedDirectoryV17(cache);
        Console.WriteLine("Owned fixture under TEMP (retained; never used for deletion): " + Path.GetFileName(scope));
        var writeDate = DateTime.FromFileTimeUtc(cutoff).AddDays(-1);
        byte[] bytes = new byte[64];
        for (int i = 0; i < count; ++i)
        {
            string file = Path.Combine(cache,IsolatedLeafV17(i));
            using var stream = new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            stream.Write(bytes);
            stream.Flush();
            File.SetLastWriteTimeUtc(stream.SafeFileHandle,writeDate);
        }
        (IsolatedMetrics Metrics, long? SampledPeakPrivateBytes, int Samples, long ParentElapsedMs) Observe(string engine)
        {
            string app = Environment.ProcessPath ?? throw new InvalidDataException("Missing app host.");
            var psi = new ProcessStartInfo(app){ CreateNoWindow = true,UseShellExecute = false,RedirectStandardOutput = true };
            if (Path.GetFileName(app).Equals("dotnet.exe",StringComparison.OrdinalIgnoreCase))
                psi.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            foreach (var arg in new[] {IsolatedWorkerV17,engine,scope,
                count.ToString(CultureInfo.InvariantCulture),cutoff.ToString(CultureInfo.InvariantCulture)})
                psi.ArgumentList.Add(arg);
            long start = Stopwatch.GetTimestamp();
            using var child = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start owned worker.");
            var stdout = child.StandardOutput.ReadToEndAsync();
            long? high = null;
            int samples = 0;
            try
            {
                while (!child.WaitForExit(20))
                {
                    if (Stopwatch.GetElapsedTime(start) > TimeSpan.FromMinutes(4))
                        throw new OperationCanceledException("Owned worker timed out.");
                    try
                    {
                        child.Refresh();
                        high = Math.Max(high ?? 0,child.PrivateMemorySize64);
                        samples++;
                    }
                    catch (InvalidOperationException) when (child.HasExited) { break; }
                }
                if (child.ExitCode != 0 || !stdout.Wait(TimeSpan.FromSeconds(5)))
                    throw new InvalidDataException("Owned worker failed.");
            }
            finally
            {
                if (!child.HasExited)
                {
                    child.Kill(entireProcessTree:true);
                    if (!child.WaitForExit(2000)) throw new InvalidDataException("Owned worker exit unconfirmed.");
                }
            }
            var lines = stdout.Result.Split('\n').Select(x => x.TrimEnd('\r')).Where(
                x => x.StartsWith(BenchMarkerV17,StringComparison.Ordinal)).ToArray();
            if (lines.Length != 1) throw new InvalidDataException("Missing or repeated worker receipt.");
            var metric = JsonSerializer.Deserialize<IsolatedMetrics>(lines[0][BenchMarkerV17.Length..])
                ?? throw new InvalidDataException("Missing worker result.");
            return (metric,high is null ? null : Math.Max(high.Value,metric.WorkEndPrivateBytes),samples,
                (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        string? fixtureDigest = null;
        for (int pair = -1; pair < 6; pair++)
        {
            bool rustFirst = pair >= 0 && pair % 2 == 1;
            var first = Observe(rustFirst ? "rust" : "csharp");
            var second = Observe(rustFirst ? "csharp" : "rust");
            var rust = rustFirst ? first : second;
            var csharp = rustFirst ? second : first;
            if (rust.Metrics.ExactPlanDigest != csharp.Metrics.ExactPlanDigest ||
                (fixtureDigest is not null && fixtureDigest != rust.Metrics.ExactPlanDigest))
                throw new InvalidDataException("Planner parity failed: identities, timestamps or bytes differ.");
            fixtureDigest = rust.Metrics.ExactPlanDigest;
            if (pair < 0) continue;
            Console.WriteLine(BenchMarkerV17 + JsonSerializer.Serialize(new
            {
                schema="nexora.scanner-isolated-pair.v17",count,pair,order=rustFirst ? "rust,csharp" : "csharp,rust",
                csharp=new {csharp.Metrics,csharp.SampledPeakPrivateBytes,csharp.Samples,csharp.ParentElapsedMs},
                rustFfi=new {rust.Metrics,rust.SampledPeakPrivateBytes,rust.Samples,rust.ParentElapsedMs},
                filesystemCache="warmed; cold cache not measured",nativeAllocations=(long?)null
            }));
        }
        Console.WriteLine("NEXORA_V17_ISOLATED_COMPLETE");
        return 0;
    }
}
