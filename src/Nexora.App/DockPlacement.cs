using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

internal static class DockPlacement
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(IntPtr window, out Bounds bounds);
    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();

    internal static bool Fit(DockWindow dock, string display)
    {
        var screen = Forms.Screen.AllScreens.FirstOrDefault(x => x.DeviceName == display);
        if (screen is null) return false;
        var area = screen.WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(dock);
        int width = (int)Math.Ceiling(dock.Width * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(dock.Height * dpi.DpiScaleY);
        var order = DockCatalog.Position(area.Left, area.Top, area.Right, area.Bottom, width, height, 12);
        var hwnd = new WindowInteropHelper(dock).EnsureHandle();
        const uint NoZOrderOrActivation = 0x0014;
        return order is { } p && SetWindowPos(hwnd, IntPtr.Zero, p.X, p.Y, width, height, NoZOrderOrActivation);
    }
}
