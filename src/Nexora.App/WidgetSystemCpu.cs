using System;
using System.Runtime.InteropServices;
using Nexora.Core;
using FileTime = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace Nexora.App;

public partial class MainWindow
{
    private WidgetCpuSample? previousCpu;
    private const string CpuUnavailable = "Нет данных";

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern ushort GetActiveProcessorGroupCount();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    private static ulong ReadCpuCounter(FileTime value) =>
        ((ulong)(uint)value.dwHighDateTime << 32) | (uint)value.dwLowDateTime;

    private void RenderSystemCpu()
    {
        if (safeMode)
        {
            WidgetCpu.Text = "Недоступно в безопасном режиме";
            return;
        }
        // Avoid mislabeling counters for a single processor group as whole-system readings.
        if (GetActiveProcessorGroupCount() != 1 || !GetSystemTimes(out var idle, out var kernel, out var user))
        {
            previousCpu = null;
            WidgetCpu.Text = CpuUnavailable;
            return;
        }
        var now = new WidgetCpuSample(ReadCpuCounter(idle), ReadCpuCounter(kernel), ReadCpuCounter(user));
        int? usage = previousCpu is { } before ? now.UsageSince(before) : null;
        WidgetCpu.Text = usage is int percent ? $"{percent} %" : CpuUnavailable;
        previousCpu = now;
    }
}
