using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32.SafeHandles;
using Microsoft.Win32;

namespace Nexora.App;

// One explicitly selected desktop process for all opted-in modules. No settings window, tray,
// command strings, external executable names, arbitrary profile paths or listening endpoint.
internal static class DesktopWorkerV19
{
    internal static async Task<int> Run()
    {
        if (!NamedRuntimePilot.HasDesktopWorkerPackage || !Console.IsInputRedirected) return 2;
        uint parent = ReadParent();
        if (parent == 0) return 2;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var fence = await NamedRuntimePilot.AcquireDesktopOwner(parent, limit.Token);
        if (fence is null) return 2;
        using var input = Console.OpenStandardInput();
        var byteBuffer = new byte[1];
        // Console pipes can be synchronous on Windows. The blocking read lives off the STA;
        // read exactly one byte at a time; EOF means restore & exit, including Host loss.
        Task<int> Read() => Task.Run(() => input.Read(byteBuffer, 0, 1) == 1 ? byteBuffer[0] : -1);
        if (await Read().WaitAsync(limit.Token) != 0x19 || fence.Stopped.IsCancellationRequested) return 2;
        string profile = DesktopQaProfileV19.Profile ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NEXORA");
        NamedRuntimePilot.SetSystemReadings(NamedRuntimePilot.TrayTicket);
        try
        {
            using var wallpaper = new DesktopWorkerWallpaper(profile, onlySyntheticSecondary: DesktopQaProfileV19.Isolated);
            using var widgets = new DesktopWorkerWidgets(profile, onlySyntheticSecondary: DesktopQaProfileV19.Isolated);
            bool playing = false, suspended = false, locked = false, stopping = false;
            void UpdateHold()
            {
                wallpaper.SetGameMode(playing);
                wallpaper.SetPaused(suspended || locked);
                widgets.SetHeld(playing || suspended || locked);
                NamedRuntimePilot.SetGamingCadence(playing || suspended || locked);
            }
            void SessionChanged(object sender, SessionSwitchEventArgs e)
            {
                if (e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)) return;
                Application.Current.Dispatcher.BeginInvoke((Action)(() =>
                {
                    if (stopping) return;
                    locked = e.Reason == SessionSwitchReason.SessionLock;
                    UpdateHold();
                }));
            }
            using var observer = new DesktopGameObserverV19(profile, held => { if (!stopping) { playing = held; UpdateHold(); } });
            async Task<bool> Reload()
            {
                // Both modules dispose their own old selection. A malformed module fails
                // closed; no attempts to repair or delete owner data on the worker's behalf.
                bool visual = await wallpaper.ApplyConfiguredAsync();
                bool panels = widgets.ApplyConfigured();
                UpdateHold();
                return visual || panels || wallpaper.HasConfiguration || widgets.HasConfiguration;
            }
            try
            {
                SystemEvents.SessionSwitch += SessionChanged;
                if (!await Reload()) return 3;
                observer.Start();
                while (!fence.Stopped.IsCancellationRequested)
                {
                    int command = await Read().WaitAsync(fence.Stopped);
                    switch (command)
                    {
                        case -1: return 0;
                        case 1: if (!await Reload()) return 0; break;
                        case 2: suspended = true; UpdateHold(); break;
                        case 3: suspended = false; UpdateHold(); break;
                        case 4: observer.SetManual(true); break;
                        case 5: observer.SetManual(false); break;
                        case 6: wallpaper.RefreshTopology(); widgets.RefreshTopology(); break;
                        default: return 2;
                    }
                }
                return 0;
            } finally { stopping = true; SystemEvents.SessionSwitch -= SessionChanged; }
        }
        catch (OperationCanceledException) when (fence.Stopped.IsCancellationRequested) { return 0; }
        finally
        {
            NamedRuntimePilot.SetGamingCadence(false);
            NamedRuntimePilot.SetSystemReadings(null);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcEntry
    {
        public uint Size, Usage, Pid;
        public UIntPtr Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint process);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(SafeFileHandle h, ref ProcEntry entry);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(SafeFileHandle h, ref ProcEntry entry);

    internal static uint ReadParent()
    {
        if (Marshal.SizeOf<ProcEntry>() != 568) return 0;
        using var snapshot = CreateToolhelp32Snapshot(2, 0); // TH32CS_SNAPPROCESS
        var item = new ProcEntry { Size = 568, Name = string.Empty };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref item)) return 0;
        do { if (item.Pid == Environment.ProcessId) return item.Parent; } while (Process32NextW(snapshot, ref item));
        return 0;
    }
}

internal static partial class NamedRuntimePilot
{
    internal static bool HasDesktopWorkerPackage => IsPackaged && PortableRuntimeHash is { Length: 64 };
    internal sealed class DesktopOwner : IDisposable
    {
        private readonly IDisposable lifetime;
        internal CancellationToken Stopped { get; }
        internal DesktopOwner(IDisposable lifetime, CancellationToken stopped) { this.lifetime = lifetime; Stopped = stopped; }
        public void Dispose() => lifetime.Dispose();
    }
    internal static async Task<DesktopOwner?> AcquireDesktopOwner(uint parentPid, CancellationToken token)
    {
        if (!HasDesktopWorkerPackage || parentPid == 0 || QaV18AppLocalChild() != 0) return null;
        using var self = Process.GetCurrentProcess();
        using var expected = new VerifiedHost();
        using var pipe = await WaitConnect(expected, TrayTicket, token, waitable: true).ConfigureAwait(false);
        await pipe.Hello(token).ConfigureAwait(false);
        if (!pipe.IsPersistentTray || !pipe.IsNativeIconReady || pipe.Pid != parentPid ||
            pipe.CreationFileTime() >= self.StartTime.ToUniversalTime().ToFileTimeUtc()) return null;
        var fence = pipe.WatchExit();
        return new DesktopOwner(fence, fence.Stopped);
    }
}
