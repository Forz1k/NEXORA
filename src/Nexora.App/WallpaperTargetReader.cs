using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Nexora.Core;

namespace Nexora.App;

internal sealed record WallpaperTarget(string Id, int X, int Y, int Width, int Height, string Label);

/// <summary>Target discovery and explicitly requested static wallpaper on a verified local topology.</summary>
internal sealed class WallpaperTargetReader(bool allowMultiple = false, WallpaperTarget[]? exactTopology = null,
    bool requireFixedStatic = false) : IWallpaperBatchDesktop
{
    private const int EFail = unchecked((int)0x80004005);

    internal static WallpaperTarget[] Active() => WithDesktop(ListActive);

    public string[] ActiveDisplayIds() => Active().Select(t => t.Id).ToArray();

    public DesktopWallpaperState? Read(string displayId) => WithDesktop(service => ReadState(service, displayId));

    public void Set(string displayId, string localPath) => WithDesktop(service =>
    {
        if (ReadState(service, displayId) is not { IsRestorable: true })
            throw new InvalidOperationException("The selected wallpaper target is no longer supported.");
        Marshal.ThrowExceptionForHR(service.SetWallpaper(displayId, localPath));
        return true;
    });

    public bool TrySet(DesktopWallpaperState expected, string localPath) => WithDesktop(service =>
    {
        if (!WallpaperTransaction.SameState(expected, ReadState(service, expected.DisplayId))) return false;
        if (requireFixedStatic && !IsFixedLocalFile(localPath)) return false;
        // Never pass null/empty monitor ID: per-display SetWallpaper only. Windows
        // does not expose an atomic compare-and-set, so make this the final COM-side
        // check and keep the original durable snapshot until post-verification.
        Marshal.ThrowExceptionForHR(service.SetWallpaper(expected.DisplayId, localPath));
        return true;
    });

    private static bool IsFixedLocalFile(string path)
    {
        var root = System.IO.Path.GetPathRoot(path);
        return root is { Length: 3 } && root[1] == ':' &&
            new System.IO.DriveInfo(root).DriveType == System.IO.DriveType.Fixed;
    }

    internal sealed record LiveBackdrop(WallpaperTarget[] Topology, StaticBackdropRefresh Image);

    internal LiveBackdrop? CaptureLiveBackdrop(System.Drawing.Rectangle screen) => WithDesktop(service =>
    {
        var topology = ListActive(service);
        var target = topology.SingleOrDefault(x => x.X == screen.X && x.Y == screen.Y &&
            x.Width == screen.Width && x.Height == screen.Height);
        if (target is null) return null;
        var state = ReadState(service, target.Id);
        Marshal.ThrowExceptionForHR(service.GetPosition(out int position));
        Marshal.ThrowExceptionForHR(service.GetStatus(out uint status));
        return StaticBackdropRefresh.Capture(state, position, status) is { } image ? new LiveBackdrop(topology, image) : null;
    });

    internal bool RefreshLiveBackdrop(LiveBackdrop snapshot, Func<bool> sameShell) => WithDesktop(service =>
    {
        if (!sameShell() || !snapshot.Topology.SequenceEqual(ListActive(service))) return false;
        var state = ReadState(service, snapshot.Image.DisplayId);
        Marshal.ThrowExceptionForHR(service.GetPosition(out int position));
        Marshal.ThrowExceptionForHR(service.GetStatus(out uint status));
        if (!snapshot.Image.Matches(state, position, status) || !sameShell()) return false;
        // IDesktopWallpaper has no atomic compare-and-set. Recheck the assignment in the same COM
        // session before setting only that same path on only this display.
        if (!snapshot.Image.Matches(ReadState(service, snapshot.Image.DisplayId), position, status) || !sameShell())
            return false;
        Marshal.ThrowExceptionForHR(service.SetWallpaper(snapshot.Image.DisplayId, snapshot.Image.Path));
        return string.Equals(ReadState(service, snapshot.Image.DisplayId)?.Path, snapshot.Image.Path, StringComparison.OrdinalIgnoreCase);
    });

    private DesktopWallpaperState? ReadState(IDesktopWallpaper service, string id)
    {
        var active = ListActive(service);
        if ((!allowMultiple && active.Length != 1) || active.Length > 8 || !active.Any(t => t.Id == id) ||
            (exactTopology is not null && !active.SequenceEqual(exactTopology)) ||
            System.Windows.Forms.SystemInformation.TerminalServerSession)
            return null;
        Marshal.ThrowExceptionForHR(service.GetPosition(out int position));
        Marshal.ThrowExceptionForHR(service.GetStatus(out uint status));
        if (requireFixedStatic ? !StaticWallpaperPolicy.AllowsStaticMode(position, status) : position is < 0 or >= 5 || (status & 6u) != 0)
            return new(id, null, false);
        IntPtr value = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(service.GetWallpaper(id, out value));
            string? path = Marshal.PtrToStringUni(value);
            return new(id, path, !string.IsNullOrEmpty(path) && System.IO.Path.IsPathFullyQualified(path) &&
                (!requireFixedStatic || IsFixedLocalFile(path)), requireFixedStatic ? position : null);
        }
        finally { if (value != IntPtr.Zero) Marshal.FreeCoTaskMem(value); }
    }

    private static T WithDesktop<T>(Func<IDesktopWallpaper, T> action)
    {
        var type = Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"), throwOnError: true)!;
        object instance = Activator.CreateInstance(type) ?? throw new InvalidOperationException("Desktop wallpaper service is unavailable.");
        try { return action((IDesktopWallpaper)instance); }
        finally { Marshal.ReleaseComObject(instance); }
    }

    private static WallpaperTarget[] ListActive(IDesktopWallpaper service)
    {
        Marshal.ThrowExceptionForHR(service.GetMonitorDevicePathCount(out uint count));
        if (count > 64) throw new InvalidOperationException("Windows returned too many wallpaper targets.");
        var found = new List<WallpaperTarget>();
        var wallpaperBounds = new List<PlaybackBounds>();
        for (uint i = 0; i < count; i++)
        {
            IntPtr value = IntPtr.Zero;
            try
            {
                Marshal.ThrowExceptionForHR(service.GetMonitorDevicePathAt(i, out value));
                string? id = Marshal.PtrToStringUni(value);
                if (string.IsNullOrEmpty(id)) continue;
                int status = service.GetMonitorRECT(id, out var rect);
                // A disconnected adapter may be remembered as S_FALSE or E_FAIL (observed after a virtual GPU change).
                // Reject the entire topology below unless an independent active-monitor enumeration agrees.
                if (status is 1 or EFail) continue;
                Marshal.ThrowExceptionForHR(status);
                int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
                if (width <= 0 || height <= 0 || found.Any(x => x.Id == id)) continue;
                found.Add(new(id, rect.Left, rect.Top, width, height, ""));
                wallpaperBounds.Add(new(rect.Left, rect.Top, rect.Right, rect.Bottom));
            }
            finally { if (value != IntPtr.Zero) Marshal.FreeCoTaskMem(value); }
        }

        var activeBounds = new List<PlaybackBounds>();
        bool enumerated = EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
            (IntPtr monitor, IntPtr dc, ref Rect rect, IntPtr state) =>
            {
                if (activeBounds.Count >= 64) return false;
                activeBounds.Add(new(rect.Left, rect.Top, rect.Right, rect.Bottom));
                return true;
            }, IntPtr.Zero);
        if (!enumerated || !WallpaperPreviewLayout.MatchesInteractiveDesktop(wallpaperBounds, activeBounds))
            throw new InvalidOperationException("Windows display and wallpaper topologies do not match.");

        return found.OrderBy(t => t.X).ThenBy(t => t.Y).ThenBy(t => t.Id, StringComparer.Ordinal)
            .Select((t, i) => t with { Label = $"Экран {i + 1} · {t.Width} × {t.Height} · {t.X}, {t.Y}" })
            .ToArray();
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, ref Rect rect, IntPtr state);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr state);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    // Unused methods are declared only to preserve the SDK's IUnknown slot order.
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out IntPtr wallpaper);
        [PreserveSig] int GetMonitorDevicePathAt(uint monitorIndex, out IntPtr monitorId);
        [PreserveSig] int GetMonitorDevicePathCount(out uint count);
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out Rect rect);
        [PreserveSig] int SetBackgroundColor(uint color);
        [PreserveSig] int GetBackgroundColor(out uint color);
        [PreserveSig] int SetPosition(int position);
        [PreserveSig] int GetPosition(out int position);
        [PreserveSig] int SetSlideshow(IntPtr items);
        [PreserveSig] int GetSlideshow(out IntPtr items);
        [PreserveSig] int SetSlideshowOptions(uint options, uint tick);
        [PreserveSig] int GetSlideshowOptions(out uint options, out uint tick);
        [PreserveSig] int AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string monitorId, int direction);
        [PreserveSig] int GetStatus(out uint state);
    }
}
