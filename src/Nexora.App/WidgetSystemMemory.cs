using System;
using System.Runtime.InteropServices;

namespace Nexora.App;

public partial class MainWindow
{
    private long nextMemoryUpdate;

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Size, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile;
        public ulong TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus result);

    private void RenderSystemMemory(bool force = false)
    {
        if (safeMode)
        {
            WidgetMemory.Text = "Недоступно в безопасном режиме";
            return;
        }

        long now = Environment.TickCount64;
        if (!force && now < nextMemoryUpdate) return;
        nextMemoryUpdate = now + 5_000;
        var snapshot = new MemoryStatus { Size = (uint)Marshal.SizeOf<MemoryStatus>() };
        WidgetMemory.Text = GlobalMemoryStatusEx(ref snapshot)
            ? Nexora.Core.WidgetMemoryLabel.Format(snapshot.TotalPhysical, snapshot.AvailablePhysical)
            : Nexora.Core.WidgetMemoryLabel.Unavailable;
    }
}
