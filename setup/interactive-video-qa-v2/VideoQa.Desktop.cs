using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class DesktopProbe
{
    private const uint OnlyActivePaths = 2;
    private const int InsufficientBuffer = 122;
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);
    internal static bool PrepareProcess()
    {
        var perMonitorV2 = new IntPtr(-4);
        return SetProcessDpiAwarenessContext(perMonitorV2) ||
            AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), perMonitorV2);
    }
    // DISPLAYCONFIG_PATH_SOURCE_INFO ends at byte 20, with LUID alignment of 4.
    [StructLayout(LayoutKind.Sequential)] private struct Path
    {
        public int SourceAdapterLow, SourceAdapterHigh;
        public uint SourceId, SourceModeIndex, SourceStatusFlags;
        public int TargetAdapterLow, TargetAdapterHigh;
        public uint TargetId, TargetModeIndex, OutputTechnology, Rotation, Scaling, RefreshNumerator,
            RefreshDenominator, ScanLineOrdering, TargetAvailable, TargetStatusFlags, Flags;
    }
    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint pathCount,
        [Out] Path[] paths, ref uint modeCount, IntPtr modes, IntPtr topology);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint desired);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(
        IntPtr handle, int index, StringBuilder buffer, int bytes, out int required);
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y,
        int width, int height, uint flags);
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr window);

    internal sealed record Snapshot(string Selection, int ActiveTargetPaths, int LogicalMonitors, int Left,
        int Top, int Width, int Height, int DesktopWidth, int DesktopHeight,
        uint RefreshNumerator, uint RefreshDenominator, string TopologyFingerprint);

    internal static Snapshot? Read(string selection, out string reason)
    {
        reason = "interactive_desktop_required";
        if (!Environment.UserInteractive || SystemInformation.TerminalServerSession ||
            Name(GetProcessWindowStation()) != "WinSta0" || Name(GetThreadDesktop(GetCurrentThreadId())) != "Default" ||
            GetShellWindow() == IntPtr.Zero || GetForegroundWindow() == IntPtr.Zero) return null;
        var input = OpenInputDesktop(0, false, 1);
        try { if (Name(input) != "Default") return null; }
        finally { if (input != IntPtr.Zero) CloseDesktop(input); }
        reason = "display_paths_unavailable";
        var paths = ReadPaths();
        if (paths == null) return null;
        var screens = Screen.AllScreens;
        reason = selection == "single" ? "exactly_one_active_target_required" : "one_primary_and_one_secondary_required";
        if (selection == "single" ? paths.Length != 1 || screens.Length != 1 :
            paths.Length != 2 || screens.Length != 2 || paths.Select(p => (p.SourceAdapterLow, p.SourceAdapterHigh, p.SourceId)).Distinct().Count() != 2)
            return null;
        var screen = selection == "single" ? screens[0] : screens.SingleOrDefault(x => !x.Primary);
        if (screen == null) return null;
        var rect = screen.WorkingArea;
        reason = "insufficient_work_area";
        if (rect.Width < 800 || rect.Height < 600) return null;
        // Exact target rational is known for single-display only; a multi-target fingerprint is still compared.
        var fp = string.Join("|", paths.Select(p =>
            FormattableString.Invariant($"{p.SourceAdapterHigh}:{p.SourceAdapterLow}:{p.SourceId}:{p.TargetAdapterHigh}:{p.TargetAdapterLow}:{p.TargetId}:{p.Rotation}:{p.RefreshNumerator}/{p.RefreshDenominator}"))
            .Order(StringComparer.Ordinal));
        reason = "ok";
        return new(selection, paths.Length, screens.Length, rect.Left, rect.Top, rect.Width, rect.Height,
            screen.Bounds.Width, screen.Bounds.Height, selection == "single" ? paths[0].RefreshNumerator : 0,
            selection == "single" ? paths[0].RefreshDenominator : 0, fp);
    }

    private static string? Name(IntPtr handle)
    {
        var b = new StringBuilder(128);
        return handle != IntPtr.Zero && GetUserObjectInformation(handle, 2, b, b.Capacity * 2, out _) ? b.ToString() : null;
    }

    private static Path[]? ReadPaths()
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var rc = GetDisplayConfigBufferSizes(OnlyActivePaths, out var count, out var modeCount);
            if (rc != 0 || count is 0 or > 64 || modeCount is 0 or > 256) return null;
            var paths = new Path[count];
            // DISPLAYCONFIG_MODE_INFO is 64 bytes on x64; records are not consumed.
            var modes = Marshal.AllocHGlobal(checked((int)modeCount * 64));
            try
            {
                rc = QueryDisplayConfig(OnlyActivePaths, ref count, paths, ref modeCount, modes, IntPtr.Zero);
                if (rc == 0) return paths.Take((int)count).ToArray();
                if (rc != InsufficientBuffer) return null;
            }
            finally { Marshal.FreeHGlobal(modes); }
        }
        return null;
    }
}
