using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

// This is deliberately separate from desktop widgets: widgets are attached to the
// icon host, but wallpaper is never accepted on or above the icons.
internal static class DesktopWallpaperLayer
{
    internal readonly record struct Observation(WallpaperLayerState State, IntPtr Shell, uint ShellPid,
        IntPtr IconRoot, string IconRootKind, int IconRootCount, IntPtr Parent, Rectangle Bounds,
        Rectangle Target, int CandidateCount = 0, string Strategy = "none", string[]? Candidates = null)
    {
        internal (IntPtr Parent, Rectangle Bounds) Layer => State == WallpaperLayerState.Ready ? (Parent, Bounds) : default;
        internal object Evidence => new
        {
            status = State.ToString(), iconRootKind = IconRootKind, iconRoots = IconRootCount,
            shellPid = ShellPid, candidateCount = CandidateCount, candidates = Candidates ?? [],
            strategy = Strategy, target = new { x = Target.X, y = Target.Y, width = Target.Width, height = Target.Height },
            provenBelowIcons = State == WallpaperLayerState.Ready
        };
    }

    internal static Observation Observe(IntPtr own, string? display, IReadOnlySet<IntPtr>? registered = null)
    {
        var shell = IntPtr.Zero;
        uint shellPid = 0;
        var root = IntPtr.Zero;
        string rootKind = "none";
        int roots = 0;
        Rectangle target = default;
        Observation Outcome(WallpaperLayerState state, IntPtr parent = default, Rectangle bounds = default,
            int count = 0, string used = "none", string[]? candidates = null) =>
            new(state, shell, shellPid, root, rootKind, roots, parent, bounds, target, count, used, candidates);

        if (!Environment.UserInteractive || Forms.SystemInformation.TerminalServerSession)
            return Outcome(WallpaperLayerState.NonInteractive);
        var screen = display == null ? Forms.Screen.PrimaryScreen :
            Forms.Screen.AllScreens.SingleOrDefault(x => x.DeviceName == display);
        if (screen is null || screen.Bounds.Width <= 0 || screen.Bounds.Height <= 0)
            return Outcome(WallpaperLayerState.DisplayUnavailable);
        target = screen.Bounds;
        shell = GetShellWindow();
        if (shell == IntPtr.Zero || !TryPid(shell, out shellPid)) return Outcome(WallpaperLayerState.ShellUnavailable);
        // GetShellWindow (documented) identifies the Shell window, not a render layer.
        // The Windows 11 raised arrangement is only reported; it is not acted on.
        if (ClassOf(shell) != "Progman") return Outcome(WallpaperLayerState.UnknownShell);
        if ((GetWindowLong(shell, -20) & 0x00200000) != 0)
            return Outcome(WallpaperLayerState.RaisedDesktop);
        if (Environment.OSVersion.Version is not { Major: 10, Build: 19045 })
            return Outcome(WallpaperLayerState.UnsupportedBuild);

        bool enumerated = EnumWindows((potential, _) =>
        {
            if (!TryPid(potential, out uint pid) || pid != shellPid || !IsWindowVisible(potential)) return true;
            string kind = potential == shell ? "Progman" : ClassOf(potential);
            if (potential != shell && kind != "WorkerW") return true;
            var view = FindWindowEx(potential, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (view == IntPtr.Zero || !IsWindowVisible(view) || !TryPid(view, out uint viewPid) || viewPid != shellPid)
                return true;
            var icons = FindWindowEx(view, IntPtr.Zero, "SysListView32", "FolderView");
            if (icons == IntPtr.Zero || !TryPid(icons, out uint iconsPid) || iconsPid != shellPid ||
                GetParent(view) != potential || GetParent(icons) != view) return true;
            // Do not require icon item visibility: "Show desktop icons" is user policy.
            roots++;
            if (roots > 1 || FindWindowEx(potential, view, "SHELLDLL_DefView", null) != IntPtr.Zero)
            { roots = 2; return false; }
            root = potential;
            rootKind = kind;
            return true;
        }, IntPtr.Zero);
        if (roots > 1) return Outcome(WallpaperLayerState.IconRootAmbiguous);
        if (!enumerated) return Outcome(WallpaperLayerState.TopologyChanged);
        if (root == IntPtr.Zero) return Outcome(WallpaperLayerState.IconRootMissing);

        Span<WallpaperLayerState> states = stackalloc WallpaperLayerState[WallpaperLayerPolicy.CandidateLimit];
        Span<IntPtr> windows = stackalloc IntPtr[WallpaperLayerPolicy.CandidateLimit];
        Span<Rectangle> positions = stackalloc Rectangle[WallpaperLayerPolicy.CandidateLimit];
        int n = 0;
        // FindWindowEx begins after 'root' in Z order among top-level siblings.
        // Classic Progman and classic WorkerW icon roots use the same sibling proof,
        // but the Strategy in QA is never inferred from Windows build alone.
        for (var layer = FindWindowEx(IntPtr.Zero, root, "WorkerW", null); layer != IntPtr.Zero;
            layer = FindWindowEx(IntPtr.Zero, layer, "WorkerW", null))
        {
            if (n == states.Length || windows[..n].Contains(layer)) return Outcome(WallpaperLayerState.EnumerationLimit, count: n);
            windows[n] = layer;
            states[n] = Candidate(layer, shellPid, target, own, registered, out positions[n]);
            n++;
        }
        if (GetShellWindow() != shell || !TryPid(shell, out var currentPid) || currentPid != shellPid ||
            !TryPid(root, out var rootPid) || rootPid != shellPid)
            return Outcome(WallpaperLayerState.TopologyChanged, count: n);

        var state = WallpaperLayerPolicy.Select(states[..n], out int index);
        string[]? reasons = own == IntPtr.Zero && n != 0 ? new string[n] : null;
        if (reasons != null) for (int i = 0; i < reasons.Length; i++) reasons[i] = states[i].ToString();
        if (index < 0) return Outcome(state, count: n, candidates: reasons);
        // Re-run the resolved candidate after the snapshot, including its occupancy.
        if (Candidate(windows[index], shellPid, target, own, registered, out var again) != WallpaperLayerState.Ready ||
            again != positions[index])
            return Outcome(WallpaperLayerState.TopologyChanged, count: n, candidates: reasons);
        return Outcome(state, windows[index], again, n,
            rootKind == "Progman" ? "classic_progman_iconroot_sibling" : "classic_workerw_iconroot_sibling", reasons);
    }

    private static WallpaperLayerState Candidate(IntPtr layer, uint expectedPid, Rectangle target,
        IntPtr own, IReadOnlySet<IntPtr>? registered, out Rectangle bounds)
    {
        bounds = default;
        if (!TryPid(layer, out var layerPid) || layerPid != expectedPid) return WallpaperLayerState.ForeignWorkerW;
        if (!IsWindowVisible(layer)) return WallpaperLayerState.HiddenWorkerW;
        int ext = GetWindowLong(layer, -20);
        if (GetAncestor(layer, 2) != layer || (ext & (0x8 | 0x00200000 | 0x00080000)) != 0 ||
            FindWindowEx(layer, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            return WallpaperLayerState.UnsafeWorkerW;
        var origin = new Point32();
        if (!ClientToScreen(layer, ref origin) || !GetClientRect(layer, out var area) ||
            area.Right <= 0 || area.Bottom <= 0)
            return WallpaperLayerState.TopologyChanged;
        bounds = target;
        bounds.Offset(-origin.X, -origin.Y);
        if (!new Rectangle(0, 0, area.Right, area.Bottom).Contains(bounds)) return WallpaperLayerState.MonitorOutsideWorkerW;
        if (registered is null)
        {
            if (FindWindowEx(layer, IntPtr.Zero, null, null) != own || (own != IntPtr.Zero &&
                (!TryPid(own, out var ownPid) || ownPid != (uint)Environment.ProcessId ||
                 GetParent(own) != layer || FindWindowEx(layer, own, null, null) != IntPtr.Zero)))
                return WallpaperLayerState.OccupiedWorkerW;
        }
        else
        {
            if(!RegisteredChildrenAllow(layer,target,own,registered))return WallpaperLayerState.OccupiedWorkerW;
        }
        return WallpaperLayerState.Ready;
    }

    // Same exact owner/parent/rect enumeration in production and isolated
    // owned-HWND fixture. This does not certify Explorer layer discovery.
    internal static bool RegisteredChildrenAllow(IntPtr layer,Rectangle target,IntPtr own,IReadOnlySet<IntPtr> registered)
    {
        var children=new List<(IntPtr Handle,Rectangle Bounds)>();
        for(var child=FindWindowEx(layer,IntPtr.Zero,null,null);child!=IntPtr.Zero;
            child=FindWindowEx(layer,child,null,null))
        {
            if(children.Count>=WallpaperSessions<object>.Limit||!registered.Contains(child)||
                GetParent(child)!=layer||!TryPid(child,out uint owner)||owner!=(uint)Environment.ProcessId||
                !GetWindowRect(child,out var rect))return false;
            children.Add((child,Rectangle.FromLTRB(rect.Left,rect.Top,rect.Right,rect.Bottom)));
        }
        return WallpaperLayerOccupancy.Allows(own,target,registered,children);
    }

    internal static string ClassOf(IntPtr window)
    {
        var name = new StringBuilder(48);
        return GetClassName(window, name, name.Capacity) == 0 ? string.Empty : name.ToString();
    }

    private static bool TryPid(IntPtr hwnd, out uint pid) => GetWindowThreadProcessId(hwnd, out pid) != 0 && pid != 0;
    [StructLayout(LayoutKind.Sequential)] private struct Point32 { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect32 { public int Left, Top, Right, Bottom; }
    private delegate bool EnumProc(IntPtr window, IntPtr data);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EnumProc callback, IntPtr data);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] internal static extern IntPtr GetShellWindow();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? name);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int capacity);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flag);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(IntPtr hwnd, out Rect32 rect);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ClientToScreen(IntPtr hwnd, ref Point32 point);
}
