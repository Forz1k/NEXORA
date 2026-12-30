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
        if (!NamedRuntimePilot.HasDesktopWorkerPackage || !Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        uint parent = ReadParent();
        if (parent == 0) return 2;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var fence = await NamedRuntimePilot.AcquireDesktopOwner(parent, limit.Token);
        if (fence is null) return 2;
        using var channel = new DesktopControlV20();
        using var start = CancellationTokenSource.CreateLinkedTokenSource(fence.Stopped, limit.Token);
        var opening = await channel.ReadOpening(start.Token);
        string profile = DesktopQaProfileV19.Profile ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NEXORA");
        NamedRuntimePilot.SetSystemReadings(NamedRuntimePilot.TrayTicket);
        DesktopControlV20.Frame? stop;
        try
        {
            await using var wallpaper = new DesktopWorkerWallpapers(profile, onlySyntheticSecondary: DesktopQaProfileV19.Isolated);
            using var widgets = new DesktopWorkerWidgets(profile, onlySyntheticSecondary: DesktopQaProfileV19.Isolated);
            using var standbyLifetime = CancellationTokenSource.CreateLinkedTokenSource(fence.Stopped);
            using var standby = new StandbyWorker(profile, DesktopQaProfileV19.Isolated, standbyLifetime.Cancel);
            var holds = new Nexora.Core.DesktopRuntimeHoldsV20(held =>
            {
                wallpaper.SetPaused(held);
                widgets.SetHeld(held);
                NamedRuntimePilot.SetGamingCadence(held);
                standby.Hold(held);
            });
            void SessionChanged(object sender, SessionSwitchEventArgs e)
            {
                if (e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock))
                {Application.Current.Dispatcher.BeginInvoke((Action)(() => { _ = standby.Disarm(); }));return;}
                Application.Current.Dispatcher.BeginInvoke((Action)(() => holds.SetLocked(e.Reason == SessionSwitchReason.SessionLock)));
            }
            using var observer = new DesktopGameObserverV19(profile, holds.SetGaming);
            async Task<bool> Reload()
            {
                bool visual = await wallpaper.ApplyConfiguredAsync();
                bool panels = widgets.ApplyConfigured();
                return visual || panels || wallpaper.HasConfiguration || widgets.HasConfiguration;
            }
            try
            {
                SystemEvents.SessionSwitch += SessionChanged;
                holds.SetSuspended((opening.Flags & DesktopControlV20.Suspended) != 0);
                // StandBy-specific start must not implicitly start old saved
                // wallpaper or widget modules. Legacy START remains unchanged.
                bool standbyOnly = (opening.Flags & DesktopControlV20.StandbyArm) != 0;
                if (standbyOnly ? !standby.Arm() : !await Reload()) return 3;
                observer.Start();
                fence.Stopped.ThrowIfCancellationRequested();
                channel.Reply(opening);
                stop = await channel.Serve(async flags =>
                {
                    holds.Batch(() =>
                    {
                        if ((flags & DesktopControlV20.Power) != 0)
                            holds.SetSuspended((flags & DesktopControlV20.Suspended) != 0);
                        if ((flags & (DesktopControlV20.ManualOn | DesktopControlV20.ManualOff)) != 0)
                            observer.SetManual((flags & DesktopControlV20.ManualOn) != 0);
                    });
                    if ((flags & DesktopControlV20.StandbyDisarm) != 0 && !standby.Disarm()) return false;
                    if ((flags & DesktopControlV20.Reload) != 0)
                    {
                        // A StandBy-only worker never enters a legacy renderer mode;
                        // generic tray reload merely revokes its saved snapshot.
                        if (standbyOnly) { if (!standby.Disarm()) return false; }
                        else if (!await Reload()) return false;
                    }
                    if ((flags & DesktopControlV20.Topology) != 0)
                    {
                        wallpaper.RefreshTopology();
                        widgets.RefreshTopology();
                        standby.Boundary();
                    }
                    return true;
                }, standbyLifetime.Token);
            }
            finally { holds.Stop(); SystemEvents.SessionSwitch -= SessionChanged; }
        }
        catch (OperationCanceledException) when (fence.Stopped.IsCancellationRequested) { return 0; }
        finally
        {
            NamedRuntimePilot.SetSystemReadings(null);
            NamedRuntimePilot.SetGamingCadence(false);
        }
        if (stop is { } request) channel.Reply(request);
        return 0;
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
