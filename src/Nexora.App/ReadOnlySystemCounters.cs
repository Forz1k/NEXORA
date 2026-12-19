using System.Runtime.InteropServices;
using Nexora.Core;

namespace Nexora.App;

internal static class ReadOnlySystemCounters
{
    internal static SystemCpuCounters? Cpu() =>
        GetSystemTimes(out ulong idle, out ulong kernel, out ulong user) ? new(idle, kernel, user) : null;

    internal static (ulong Total, ulong Available)? Memory()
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

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryNative buffer);
}
