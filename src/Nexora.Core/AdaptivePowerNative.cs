using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Nexora.Core;

// Read-only native source shared by the existing power widget, resource sampler and explicit lab.
internal static class AdaptivePowerNative
{
    private static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid Minimum = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
    private static readonly Guid Maximum = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    private static readonly Guid EnergyPreference = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePowerStatus
    {
        internal byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        internal uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out NativePowerStatus status);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PowerReadACValueIndex(IntPtr root, in Guid scheme, in Guid subgroup, in Guid setting, out uint value);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint PowerReadDCValueIndex(IntPtr root, in Guid scheme, in Guid subgroup, in Guid setting, out uint value);

    private static bool MissingApi(Exception ex) =>
        ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException;

    internal static WidgetPowerReading? ReadSource()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            return GetSystemPowerStatus(out var state)
                ? new(state.ACLineStatus, state.BatteryFlag, state.BatteryLifePercent) : null;
        }
        catch (Exception ex) when (MissingApi(ex)) { return null; }
    }

    internal static Guid? ReadActiveScheme()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0 || ptr == IntPtr.Zero) return null;
            try
            {
                var scheme = Marshal.PtrToStructure<Guid>(ptr);
                return scheme == Guid.Empty ? null : scheme;
            }
            finally { LocalFree(ptr); }
        }
        catch (Exception ex) when (MissingApi(ex)) { return null; }
    }

    private static uint? Index(Guid scheme, Guid setting, bool ac)
    {
        try
        {
            uint value;
            uint error = ac ? PowerReadACValueIndex(IntPtr.Zero, in scheme, in Processor, in setting, out value)
                : PowerReadDCValueIndex(IntPtr.Zero, in scheme, in Processor, in setting, out value);
            return error == 0 ? value : null;
        }
        catch (Exception ex) when (MissingApi(ex)) { return null; }
    }

    private static PowerCpuPolicy ReadPolicy(Guid scheme, bool ac) => PowerCpuPolicy.Normalize(
        Index(scheme, Minimum, ac), Index(scheme, Maximum, ac), Index(scheme, EnergyPreference, ac));

    private static AdaptivePowerSnapshot? ReadOnce()
    {
        var scheme = ReadActiveScheme();
        var source = AdaptivePowerPolicy.Source(ReadSource());
        if (scheme is not Guid id) return null;
        var ac = ReadPolicy(id, true);
        var dc = ReadPolicy(id, false);
        if (ReadActiveScheme() != id || AdaptivePowerPolicy.Source(ReadSource()) != source) return null;
        return new(id, source, ac, dc);
    }

    internal static AdaptivePowerSnapshot? Capture()
    {
        long started = Stopwatch.GetTimestamp();
        var first = ReadOnce();
        if (first == null) return null;
        var second = ReadOnce();
        return AdaptivePowerPolicy.Stable(first, second, Stopwatch.GetElapsedTime(started));
    }
}
