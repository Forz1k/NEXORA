using System;
using System.IO;
using System.Security;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private long nextDiskUpdate;

    private void RenderSystemDisk(bool force = false)
    {
        if (safeMode)
        {
            WidgetDisk.Text = "Недоступно в безопасном режиме";
            return;
        }

        long now = Environment.TickCount64;
        if (!force && now < nextDiskUpdate) return;
        nextDiskUpdate = now + 30_000;

        WidgetDisk.Text = DesktopWidgetDisk.Shared.Get().Value;
    }

}

internal static class DesktopWidgetDisk
{
    internal static readonly WidgetResourceSnapshot<string> Shared = new(ReadSystemDiskLabel,
        () => Environment.TickCount64, 30_000);

    private static string ReadSystemDiskLabel()
    {
        string label = WidgetDiskLabel.Unavailable;
        try
        {
            // Only the Windows system volume. Never enumerate drives, directories, or user files.
            string? root = Path.GetPathRoot(Environment.SystemDirectory);
            if (root is { Length: 3 } && root[1] == ':' && root[2] == Path.DirectorySeparatorChar)
            {
                var disk = new DriveInfo(root);
                if (disk.DriveType == DriveType.Fixed)
                    label = WidgetDiskLabel.Format(disk.TotalSize, disk.AvailableFreeSpace);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            // A missing/unavailable volume is not zero free space.
        }

        return label;
    }
}
