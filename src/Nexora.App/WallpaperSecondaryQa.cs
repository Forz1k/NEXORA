using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class App
{
    private void StartWallpaperSecondaryQa(string supplied, bool videoProbe = false)
    {
        if (Environment.OSVersion.Version.Build != 19045 || Forms.SystemInformation.TerminalServerSession)
        { Stop(2); return; }
        try
        {
            string target = Path.GetFullPath(supplied);
            string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (!string.Equals(Path.GetDirectoryName(target), temp, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(target).StartsWith("NEXORA-wallpaper-secondary-", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(temp)!).DriveType != DriveType.Fixed ||
                File.Exists(target) || Directory.Exists(target))
            { Stop(2); return; }
            for (DirectoryInfo? part = new(temp); part is not null; part = part.Parent)
                if ((part.Attributes & FileAttributes.ReparsePoint) != 0) { Stop(2); return; }

            var displays = Forms.Screen.AllScreens.Where(x => !x.Primary).ToArray();
            if (displays.Length != 1 || displays[0].WorkingArea.Width < 680 || displays[0].WorkingArea.Height < 620)
            { Stop(2); return; }
            Directory.CreateDirectory(target);
            var store = new SettingsStore(target);
            var log = new LocalLog(target);
            var window = new MainWindow(store, log, store.Load(), true)
                { Title = "NEXORA · тест предпросмотра обоев", ShowActivated = false,
                    ShowInTaskbar = false, IsHitTestVisible = false };
            MainWindow = window;
            var guard = window.PlaceWallpaperQaWindow(displays[0]);
            if (guard is null) { log.Write("wallpaper_secondary_no_safe_window"); Stop(2); return; }
            window.ContentRendered += (_, _) => Dispatcher.BeginInvoke((Action)(async () =>
            {
                string phase = "window";
                try
                {
                    if (!guard()) throw new InvalidOperationException();
                    if (!videoProbe)
                    {
                        phase = "png";
                        window.VerifyWallpaperPngQa(target);
                        phase = "gif";
                        window.VerifyWallpaperGifQa();
                    }
                    else
                    {
                        phase = "video";
                        await window.VerifyWallpaperVideoQaAsync(target, guard);
                    }
                    phase = "final-window";
                    if (!guard()) throw new InvalidOperationException();
                    log.Write(!videoProbe ? "wallpaper_secondary_png_gif_verified" : "wallpaper_secondary_mp4_verified");
                    Stop(0);
                }
                catch (Exception ex) { log.Write("wallpaper_secondary_failed_" + phase + "_" + ex.GetType().Name); Stop(1); }
            }), DispatcherPriority.ApplicationIdle);
            window.Show();
        }
        catch (Exception) { Stop(2); }
    }
}

public partial class MainWindow
{
    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow", ExactSpelling = true)]
    private static extern IntPtr GetWallpaperQaForegroundWindow();

    internal Func<bool>? PlaceWallpaperQaWindow(Forms.Screen display)
    {
        ContentRendered -= CenterFirstRender;
        var foreground = GetWallpaperQaForegroundWindow();
        var area = display.WorkingArea;
        int width = Math.Min(1040, area.Width - 16), height = Math.Min(740, area.Height - 16);
        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (foreground == IntPtr.Zero || !SetWindowPos(handle, IntPtr.Zero,
            area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2,
            width, height, 0x0014) || !Guard()) return null;
        return Guard;

        bool Guard()
        {
            var current = Forms.Screen.FromHandle(handle);
            return !IsActive && !ShowInTaskbar && GetWallpaperQaForegroundWindow() == foreground &&
                !current.Primary && current.DeviceName == display.DeviceName && current.WorkingArea == area &&
                IsWithinWorkArea();
        }
    }

    internal void VerifyWallpaperPngQa(string directory) => SmokeWallpaper(directory);
    internal void VerifyWallpaperGifQa() => SmokeGif();
}
