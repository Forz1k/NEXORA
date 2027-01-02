using System.Runtime.InteropServices;

namespace Nexora.Core;

internal sealed record CpuSchedulerSnapshot(CpuSetRow[] Rows, ushort Groups, ulong? OwnAffinityMask, ulong? SystemAffinityMask);
internal enum CpuSchedulerProbeResult { Unavailable, Busy, Verified, Failed, RestoreUnverified, TimedOut }

internal static class CpuSchedulerNative
{
    private const int InsufficientBuffer = 122;
    private static int activeProbe;

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemCpuSetInformation([Out] byte[]? info, uint length, out uint returned, IntPtr process, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern ushort GetActiveProcessorGroupCount();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetActiveProcessorCount(ushort group);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessAffinityMask(IntPtr process, out UIntPtr processMask, out UIntPtr systemMask);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadSelectedCpuSets(IntPtr thread, [Out] uint[] ids, uint count, out uint required);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadSelectedCpuSets(IntPtr thread, [In] uint[]? ids, uint count);

    private static bool MissingApi(Exception ex) =>
        ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException;

    internal static CpuSchedulerSnapshot? Capture()
    {
        if (!OperatingSystem.IsWindows() || IntPtr.Size != 8) return null;
        try
        {
            ushort groups = GetActiveProcessorGroupCount();
            uint total = GetActiveProcessorCount(ushort.MaxValue);
            if (groups == 0 || groups > CpuSchedulerPlan.Limit || total == 0 || total > CpuSchedulerPlan.Limit) return null;
            // NULL target: allocated flags are observed without claiming any reservation for ourselves.
            if (GetSystemCpuSetInformation(null, 0, out uint needed, IntPtr.Zero, 0) ||
                Marshal.GetLastPInvokeError() != InsufficientBuffer || needed < 32 || needed > CpuSchedulerPlan.BufferLimit)
                return null;
            var buffer = new byte[(int)needed];
            if (!GetSystemCpuSetInformation(buffer, needed, out uint actual, IntPtr.Zero, 0) || actual > needed) return null;
            var rows = CpuSchedulerPlan.Parse(buffer.AsSpan(0, (int)actual));
            if (rows == null || rows.Length != total || rows.Any(x => x.Group >= groups)) return null;
            for (ushort group = 0; group < groups; group++)
            {
                uint count = GetActiveProcessorCount(group);
                if (count == 0 || rows.Count(x => x.Group == group) != count) return null;
            }
            if (GetActiveProcessorGroupCount() != groups || GetActiveProcessorCount(ushort.MaxValue) != total) return null;
            ulong? owned = null, system = null;
            // A legacy mask is not a whole-machine mask on multi-group systems.
            if (groups == 1 && GetProcessAffinityMask(GetCurrentProcess(), out var p, out var s))
            {
                ulong pm = p.ToUInt64(), sm = s.ToUInt64();
                ulong topology = rows.Aggregate(0UL, (mask, x) => mask | (1UL << x.Logical));
                if (pm != 0 && sm == topology && (pm & ~sm) == 0) { owned = pm; system = sm; }
            }
            return new(rows, groups, owned, system);
        }
        catch (Exception ex) when (MissingApi(ex)) { return null; }
    }

    private static uint[]? ReadSelection(IntPtr thread)
    {
        var ids = new uint[CpuSchedulerPlan.Limit];
        return GetThreadSelectedCpuSets(thread, ids, (uint)ids.Length, out uint count) && count <= ids.Length
            ? ids.Take((int)count).Order().ToArray() : null;
    }

    // Only the newly created thread can call SetThreadSelectedCpuSets, with its own pseudo-handle.
    // No target PID, no process-wide assignment, no existing UI/thread-pool affinity changes.
    internal static CpuSchedulerProbeResult ProbeOwnedThread(byte trial)
    {
        if (!CpuSchedulerPlan.ValidTrial(trial) || trial == CpuSchedulerPlan.WindowsDefault ||
            !OperatingSystem.IsWindows() || IntPtr.Size != 8) return CpuSchedulerProbeResult.Unavailable;
        if (Interlocked.CompareExchange(ref activeProbe, 1, 0) != 0) return CpuSchedulerProbeResult.Busy;
        CpuSchedulerProbeResult result = CpuSchedulerProbeResult.Failed;
        var worker = new Thread(() =>
        {
            try { result = ProbeOnNewThread(trial); }
            catch (Exception ex) when (MissingApi(ex)) { result = CpuSchedulerProbeResult.Unavailable; }
            finally { Volatile.Write(ref activeProbe, 0); }
        }) { IsBackground = true, Name = "NEXORA owned CPU-set probe" };
        try { worker.Start(); }
        catch (Exception ex) when (ex is ThreadStateException or OutOfMemoryException)
        { Volatile.Write(ref activeProbe, 0); return CpuSchedulerProbeResult.Failed; }
        return worker.Join(TimeSpan.FromSeconds(5)) ? result : CpuSchedulerProbeResult.TimedOut;
    }

    private static CpuSchedulerProbeResult ProbeOnNewThread(byte trial)
    {
        var snapshot = Capture();
        if (snapshot == null || snapshot.Groups != 1) return CpuSchedulerProbeResult.Unavailable;
        var selected = CpuSchedulerPlan.Select(snapshot.Rows, trial);
        if (!CpuSchedulerPlan.CanProbe(selected, snapshot.OwnAffinityMask)) return CpuSchedulerProbeResult.Unavailable;
        var thread = GetCurrentThread();
        var before = ReadSelection(thread);
        if (before == null || before.Length != 0) return CpuSchedulerProbeResult.Unavailable;
        var expected = selected.Select(x => x.Id).Order().ToArray();
        if (!SetThreadSelectedCpuSets(thread, expected, (uint)expected.Length)) return CpuSchedulerProbeResult.Failed;
        bool matched = false, restored = false;
        try { matched = ReadSelection(thread) is { } observed && observed.SequenceEqual(expected); }
        finally
        {
            restored = SetThreadSelectedCpuSets(thread, null, 0) && ReadSelection(thread) is { Length: 0 };
        }
        return !restored ? CpuSchedulerProbeResult.RestoreUnverified :
            matched ? CpuSchedulerProbeResult.Verified : CpuSchedulerProbeResult.Failed;
    }
}
