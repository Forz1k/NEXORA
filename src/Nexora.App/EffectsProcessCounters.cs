using System;
using System.Runtime.InteropServices;

namespace Nexora.App;

internal readonly record struct EffectsProcessCounters(ulong? TimeTicks, ulong? Cycles)
{
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit,
        out ulong kernel, out ulong user);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryProcessCycleTime(IntPtr process, out ulong cycles);

    internal static EffectsProcessCounters Read()
    {
        IntPtr process = GetCurrentProcess(); // Pseudo-handle: not owned and must never be closed.
        ulong? ticks = GetProcessTimes(process, out _, out _, out ulong kernel, out ulong user) &&
            ulong.MaxValue - kernel >= user ? kernel + user : null;
        return new(ticks, QueryProcessCycleTime(process, out ulong cycles) ? cycles : null);
    }

    internal static ulong? Delta(ulong? start, ulong? end) =>
        start is ulong before && end is ulong after && after >= before ? after - before : null;
}
