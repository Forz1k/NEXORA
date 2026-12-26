using System;
using System.Runtime.InteropServices;
using Nexora.Core;

namespace Nexora.App;

// One read-only source for both the existing Studio tile and desktop widget
// renderer within this process. No timer or collection without an explicit consumer.
internal static class ReadOnlySystemPower
{
    private static readonly WidgetResourceSnapshot<WidgetPowerReading?> Shared = new(Read,
        () => Environment.TickCount64, WidgetPowerLabel.SampleIntervalMs);

    internal static WidgetResourceObservation<WidgetPowerReading?> Get() => Shared.Get();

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

    private static WidgetPowerReading? Read() => GetSystemPowerStatus(out var state)
        ? new(state.ACLineStatus, state.BatteryFlag, state.BatteryLifePercent) : null;
}

public partial class MainWindow
{
    private long nextPowerUpdate;

    private void RenderSystemPower(bool force = false)
    {
        if (safeMode)
        {
            WidgetPower.Text = "Недоступно в безопасном режиме";
            draftReadout.Remove("power");
            return;
        }

        long now = Environment.TickCount64;
        if (!force && now < nextPowerUpdate) return;
        var sample = ReadOnlySystemPower.Get();
        nextPowerUpdate = sample.Tick + WidgetPowerLabel.SampleIntervalMs;
        string text = sample.Value is { } state
            ? WidgetPowerLabel.Format(state.AcLine, state.BatteryFlags, state.BatteryPercent)
            : WidgetPowerLabel.Unavailable;
        if (WidgetPower.Text != text) WidgetPower.Text = text;
        // A preview never causes another OS read. The timestamp is the current
        // sample's actual monotonic acquisition time, not the UI paint time.
        var value = WidgetPowerLabel.DesktopFields(sample.Value).Value;
        long age = Environment.TickCount64 - sample.Tick;
        if (value == "—" || age < 0 || age >= WidgetPowerLabel.SampleIntervalMs) draftReadout.Remove("power");
        else draftReadout["power"] = (sample.Tick, DateTime.Now.AddMilliseconds(-age), value);
    }
}
