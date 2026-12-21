using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using Microsoft.Win32.SafeHandles;
using Nexora.Core;

namespace Nexora.App;

// No profile path parameter or environment override. A QA app-local copy must sit in
// one unique real TEMP child beside an explicitly initialized and marked disposable profile.
// All components of that path are checked against held non-reparse NTFS handles.
internal static class DesktopQaProfileV19
{
    private static Mutex? studio;
    private static CancellationTokenRegistration hostExit;
    internal static string? Profile { get; private set; }
    internal static string? Ticket { get; private set; }
    internal static bool Isolated => Profile is not null;
    private static readonly Stack<SafeFileHandle> Held = new();
    private const string Prefix = "NEXORA-v19-desktop-";
    internal static bool TryBind()
    {
        try
        {
            if (Isolated || !NamedRuntimePilot.HasDesktopWorkerPackage) return false;
            var app = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
            if (!app.Name.Equals("app-local", StringComparison.OrdinalIgnoreCase) || app.Parent is not {} run) return false;
            string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (!string.Equals(run.Parent?.FullName, temp, StringComparison.OrdinalIgnoreCase) ||
                !run.Name.StartsWith(Prefix, StringComparison.Ordinal)) return false;
            string ticket = run.Name[Prefix.Length..];
            if (ticket.Length != 32 || !ticket.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f') ||
                ticket == NamedRuntimePilot.StudioTicket || ticket == NamedRuntimePilot.TrayTicket) return false;
            string root = Path.GetPathRoot(temp) ?? string.Empty;
            if (root.Length != 3 || new DriveInfo(root) is not { DriveType: DriveType.Fixed } drive ||
                !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase)) return false;
            var chain = new Stack<string>();
            for (var dir = run; dir?.Parent is not null; dir = dir.Parent) chain.Push(dir.FullName);
            if (chain.Count > 64) return false;
            while (chain.TryPop(out var dir)) Hold(dir, true);
            Hold(app.FullName, true);
            string profile = Path.Combine(run.FullName, "profile");
            Hold(profile, true);
            var marker = Hold(Path.Combine(profile, "v19-desktop-qa.scope"), false);
            var text = "V19-SYNTHETIC-SECONDARY"u8;
            Span<byte> actual = stackalloc byte[text.Length];
            if (RandomAccess.GetLength(marker) != text.Length || RandomAccess.Read(marker, actual, 0) != text.Length ||
                !actual.SequenceEqual(text)) throw new InvalidDataException();
            Profile = profile; Ticket = ticket;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
        { Release(); return false; }
    }

    private static SafeFileHandle Hold(string path, bool directory)
    {
        // Only directories allow concurrent writes (for their ordinary children); nobody
        // can rename these exact directory generations or replace/write the consent marker.
        var h = CreateFileW(path, directory ? 0x80u : 0x80000000u, directory ? 3u : 1u, IntPtr.Zero,
            3, directory ? 0x02200000u : 0x00200000u, IntPtr.Zero);
        Held.Push(h);
        var name = new StringBuilder(1024);
        uint n = h.IsInvalid ? 0 : GetFinalPathNameByHandleW(h, name, (uint)name.Capacity, 0);
        if (n == 0 || n >= (uint)name.Capacity || !string.Equals(name.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase) ||
            !GetFileInformationByHandleEx(h, 9, out var tags, 8) ||
            (tags.Attributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != (directory ? 0x10u : 0u))
            throw new InvalidDataException("Unsafe QA fixture path.");
        return h;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Tags { public uint Attributes; public uint Tag; }
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder name,uint capacity,uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int kind,out Tags tag,uint size);

    internal static void OpenStudio(App app)
    {
        try
        {
            studio = new Mutex(initiallyOwned: true, @"Local\NEXORA.V19.QaStudio." + Ticket, out bool own);
            if (!own) { studio.Dispose(); studio = null; app.Shutdown(3); return; }
            var store = new SettingsStore(Profile!);
            // The keyed QA instance is distinct from the ordinary Studio mutex. Never
            // acquire or change the owner's persistent settings, startup registration or tray.
            var log = new LocalLog(Profile!);
            var window = new MainWindow(store, log, store.Load(), safeMode:true, isolatedQa:true);
            app.MainWindow = window;
            window.TrayAvailable = false;
            window.Show();
            // The normal native menu opens this same Studio UI again. Initial launch may
            // start only our verified Host; an occupied ordinary tray blocks QA, it is not adopted.
            _ = StartBound(window);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { app.Shutdown(2); }
    }

    private static async System.Threading.Tasks.Task StartBound(MainWindow window)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            _ = await System.Threading.Tasks.Task.Run(() => NamedRuntimePilot.StudioTray(false, timeout.Token));
            if (window.IsLoaded && !window.Dispatcher.HasShutdownStarted)
                hostExit = NamedRuntimePilot.SelectedHostLifetime.Register(() =>
                {
                    if (!window.Dispatcher.HasShutdownStarted)
                        window.Dispatcher.BeginInvoke((Action)window.Close);
                });
        }
        catch (Exception ex) when (NamedRuntimePilot.IsExpected(ex)) { window.Title += " · QA Runtime недоступен"; }
    }
    internal static void Release()
    {
        hostExit.Dispose();
        if (studio is not null) { studio.ReleaseMutex(); studio.Dispose(); studio = null; }
        Profile = null;
        Ticket = null;
        while (Held.TryPop(out var h)) h.Dispose();
    }
}
