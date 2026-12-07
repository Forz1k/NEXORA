using System;
using System.Runtime.InteropServices;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

internal static class DesktopEffectInterruption
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
        public Point(int x, int y) { X = x; Y = y; }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out Rect bounds);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr window, ref Point point);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out uint data, uint size);

    internal static bool ShellPermitsEffects()
    {
        int result = SHQueryUserNotificationState(out int state);
        return DesktopEffectGate.ShellPermitsEffects(result, state);
    }

    // No application titles, names or processes are read. Uses physical client
    // coordinates rather than a maximized frame including invisible borders.
    internal static bool CoversMonitor(IntPtr hwnd, Forms.Screen display)
    {
        if (hwnd == IntPtr.Zero || IsIconic(hwnd) || !IsWindowVisible(hwnd) ||
            DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out uint flags, sizeof(uint)) != 0 ||
            flags != 0 || !GetClientRect(hwnd, out Rect client)) return false;
        Point start = new(client.Left, client.Top), end = new(client.Right, client.Bottom);
        if (!ClientToScreen(hwnd, ref start) || !ClientToScreen(hwnd, ref end)) return false;
        var monitor = display.Bounds;
        return DesktopEffectGate.ClientCoversMonitor(start.X, start.Y, end.X, end.Y,
            monitor.Left, monitor.Top, monitor.Right, monitor.Bottom);
    }
}
