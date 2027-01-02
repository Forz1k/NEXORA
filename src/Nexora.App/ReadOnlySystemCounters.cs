using System;
using System.Runtime.InteropServices;
using Nexora.Core;
using FileTime = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace Nexora.App;

internal static class ReadOnlySystemCounters
{
    // One source per metric shared between the Studio page and any desktop hosts.
    private static readonly WidgetResourceSnapshot<SystemCpuCounters?> CpuSnapshots =
        new(ReadCpu, () => Environment.TickCount64, maxAgeMs: 750);
    private static readonly WidgetResourceSnapshot<(ulong Total, ulong Available)?> MemorySnapshots =
        new(ReadMemory, () => Environment.TickCount64, maxAgeMs: 4500);

    internal static WidgetResourceObservation<SystemCpuCounters?> Cpu() => Cpu(NamedRuntimePilot.ReadV14SystemOnDemand());
    internal static WidgetResourceObservation<SystemCpuCounters?> Cpu(NativeSystemTelemetry? shared) =>
        shared is { Cpu: {} counters, SampleMillis: var timestamp, ProcessGeneration: {} peer }
        ? new(timestamp, counters, FromNativeRuntime: true, ProcessGeneration: peer) : CpuSnapshots.Get();
    internal static (ulong Total, ulong Available)? Memory() => Memory(NamedRuntimePilot.ReadV14SystemOnDemand());
    internal static (ulong Total, ulong Available)? Memory(NativeSystemTelemetry? shared) => MemoryObservation(shared).Value;
    internal static WidgetResourceObservation<(ulong Total, ulong Available)?> MemoryObservation(NativeSystemTelemetry? shared) =>
        shared is { Memory: {} memory, SampleMillis: var stamp, ProcessGeneration: var peer }
            ? new(stamp, memory, FromNativeRuntime:true, ProcessGeneration:peer) : MemorySnapshots.Get();

    private static ulong ReadCounter(FileTime value) =>
        ((ulong)(uint)value.dwHighDateTime << 32) | (uint)value.dwLowDateTime;

    internal static bool SupportsWholeSystemCpu => GetActiveProcessorGroupCount() == 1;

    // A bounded explicit Smart Boost scan needs distinct uncached, same-source snapshots.
    internal static SmartBoostSystemSample? CaptureSmartBoostCpu()
    {
        var before = System.Diagnostics.Stopwatch.GetElapsedTime(0);
        var counters = ReadCpu();
        var after = System.Diagnostics.Stopwatch.GetElapsedTime(0);
        return counters is { } value && after >= before && after - before <= TimeSpan.FromMilliseconds(100)
            ? new(value, after) : null;
    }

    private static SystemCpuCounters? ReadCpu() =>
        // GetSystemTimes cannot give a whole-system measurement across processor groups.
        SupportsWholeSystemCpu && GetSystemTimes(out var idle, out var kernel, out var user)
            ? new(ReadCounter(idle), ReadCounter(kernel), ReadCounter(user)) : null;

    private static (ulong Total, ulong Available)? ReadMemory()
    {
        var stats = new MemoryNative { Length = (uint)Marshal.SizeOf<MemoryNative>() };
        return GlobalMemoryStatusEx(ref stats) && stats.TotalPhysical > 0 && stats.AvailablePhysical <= stats.TotalPhysical
            ? (stats.TotalPhysical, stats.AvailablePhysical) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryNative
    {
        internal uint Length, Load;
        internal ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile;
        internal ulong TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern ushort GetActiveProcessorGroupCount();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryNative buffer);
}
