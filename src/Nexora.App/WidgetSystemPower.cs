using System;
using System.Runtime.InteropServices;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private long nextPowerUpdate;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePowerStatus
    {
        internal byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        internal uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out NativePowerStatus status);

    private void RenderSystemPower(bool force = false)
    {
        if (safeMode)
        {
            WidgetPower.Text = "Недоступно в безопасном режиме";
            return;
        }

        long now = Environment.TickCount64;
        if (!force && now < nextPowerUpdate) return;
        nextPowerUpdate = now + 30_000;

        var text = GetSystemPowerStatus(out var state)
            ? WidgetPowerLabel.Format(state.ACLineStatus, state.BatteryFlag, state.BatteryLifePercent)
            : WidgetPowerLabel.Unavailable;
        if (WidgetPower.Text != text) WidgetPower.Text = text;
    }
}
