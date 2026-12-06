using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Nexora.Core;

namespace Nexora.App;

internal sealed record WallpaperTarget(string Id, int X, int Y, int Width, int Height, string Label);

/// <summary>Target discovery and explicitly requested static wallpaper on one local display.</summary>
internal sealed class WallpaperTargetReader(bool allowMultiple = false) : IWallpaperBatchDesktop
{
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

    private DesktopWallpaperState? ReadState(IDesktopWallpaper service, string id)
    {
        var active = ListActive(service);
        if ((!allowMultiple && active.Length != 1) || active.Length > 8 || !active.Any(t => t.Id == id) ||
            System.Windows.Forms.SystemInformation.TerminalServerSession)
            return null;
        Marshal.ThrowExceptionForHR(service.GetPosition(out int position));
        Marshal.ThrowExceptionForHR(service.GetStatus(out uint status));
        if (position is < 0 or >= 5 || (status & 6u) != 0)
            return new(id, null, false);
        IntPtr value = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(service.GetWallpaper(id, out value));
            string? path = Marshal.PtrToStringUni(value);
            return new(id, path, !string.IsNullOrEmpty(path) && System.IO.Path.IsPathFullyQualified(path));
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
        var found = new List<WallpaperTarget>();
        for (uint i = 0; i < Math.Min(count, 64u); i++)
        {
            IntPtr value = IntPtr.Zero;
            try
            {
                Marshal.ThrowExceptionForHR(service.GetMonitorDevicePathAt(i, out value));
                string? id = Marshal.PtrToStringUni(value);
                if (string.IsNullOrEmpty(id)) continue;
                int status = service.GetMonitorRECT(id, out var rect);
                if (status == 1) continue; // S_FALSE: remembered but detached.
                Marshal.ThrowExceptionForHR(status);
                int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
                if (width <= 0 || height <= 0 || found.Any(x => x.Id == id)) continue;
                found.Add(new(id, rect.Left, rect.Top, width, height, ""));
            }
            finally { if (value != IntPtr.Zero) Marshal.FreeCoTaskMem(value); }
        }

        return found.OrderBy(t => t.X).ThenBy(t => t.Y).ThenBy(t => t.Id, StringComparer.Ordinal)
            .Select((t, i) => t with { Label = $"Экран {i + 1} · {t.Width} × {t.Height} · {t.X}, {t.Y}" })
            .ToArray();
    }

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
