using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Nexora.App;

internal sealed record WallpaperTarget(string Id, int X, int Y, int Width, int Height, string Label);

/// <summary>Read-only target discovery. No method writes desktop configuration.</summary>
internal static class WallpaperTargetReader
{
    internal static WallpaperTarget[] Active()
    {
        var type = Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"), throwOnError: true)!;
        object instance = Activator.CreateInstance(type) ?? throw new InvalidOperationException("Desktop wallpaper service is unavailable.");
        try
        {
            var service = (IDesktopWallpaper)instance;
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
        finally { Marshal.ReleaseComObject(instance); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    // Only the first five slots are required; the earlier unused slots preserve SDK ordering.
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out IntPtr wallpaper);
        [PreserveSig] int GetMonitorDevicePathAt(uint monitorIndex, out IntPtr monitorId);
        [PreserveSig] int GetMonitorDevicePathCount(out uint count);
        [PreserveSig] int GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out Rect rect);
    }
}
