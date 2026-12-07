using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class App : Application
{
    private Mutex? mutex;
    private bool ownsMutex;
    private Tray? tray;
    private PointerTrailPreview? pointerRecovery;
    internal bool Exiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 2 && e.Args[0] == "--qa-settings-hosted")
        {
            Stop(WindowsSettingsLinks.RequestPageFromButtonForHostedQa(e.Args[1]) ? 0 : 3);
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--qa-dock-hosted-entry")
        {
            Stop(DockWindow.RequestBuiltInForHostedQa(e.Args[1]));
            return;
        }
        bool smoke = e.Args.Contains("--smoke-test");
        bool restoreOnly = e.Args.Length == 1 && e.Args[0] == "--restore-pointer-preview";
        bool hostedStartupRecoveryQa = e.Args.Length == 1 && e.Args[0] == "--qa-pointer-hosted-startup-recovery";
        if (hostedStartupRecoveryQa && !DockProcessQa.IsHostedWindowsRunner)
        { Stop(2); return; }
        bool liveDockQa = e.Args.Contains("--qa-dock-hosted-notepad");
        if (liveDockQa && (!smoke || !DockProcessQa.IsHostedWindowsRunner))
        { Stop(2); return; }
        int dataIndex = Array.IndexOf(e.Args, "--data-dir");
        if (e.Args.Contains("--qa-dock-client-shell-watch"))
        {
            if (smoke || e.Args.Length != 3 || e.Args[0] != "--qa-dock-client-shell-watch" ||
                dataIndex != 1 || !Path.IsPathFullyQualified(e.Args[2]))
            { Stop(2); return; }
            StartDockShellWatch(e.Args[2], client: true);
            return;
        }
        if (e.Args.Contains("--qa-dock-hosted-shell-watch"))
        {
            if (smoke || dataIndex < 0 || dataIndex + 1 >= e.Args.Length || !Path.IsPathFullyQualified(e.Args[dataIndex + 1]))
            { Stop(2); return; }
            StartDockShellWatch(e.Args[dataIndex + 1], client: false);
            return;
        }
        if (e.Args.Contains("--qa-dock-client-hotplug-observer"))
        {
            if (smoke || e.Args.Length != 3 || dataIndex != 1 || !Path.IsPathFullyQualified(e.Args[2]))
            { Stop(2); return; }
            _ = RunClientDockHotplugObserver(e.Args[2]);
            return;
        }
        if (e.Args.Contains("--qa-dock-single-display"))
        {
            if (smoke || e.Args.Length != 3 || e.Args[0] != "--qa-dock-single-display" || dataIndex != 1 ||
                !Path.IsPathFullyQualified(e.Args[2]))
            { Stop(2); return; }
            StartDockPlacementQa(e.Args[2], singleDisplay: true);
            return;
        }
        if (e.Args.Contains("--qa-dock-secondary"))
        {
            if (smoke || e.Args.Contains("--safe-mode") || dataIndex < 0 || dataIndex + 1 >= e.Args.Length ||
                !Path.IsPathFullyQualified(e.Args[dataIndex + 1]))
            { Stop(2); return; }
            StartDockPlacementQa(e.Args[dataIndex + 1], singleDisplay: false);
            return;
        }
        if (dataIndex >= 0 && (!smoke || dataIndex + 1 >= e.Args.Length || !Path.IsPathFullyQualified(e.Args[dataIndex + 1])))
        {
            Shutdown(2);
            return;
        }
        if (!smoke)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045))
            {
                MessageBox.Show("NEXORA требует Windows 10 22H2 (сборка 19045) или новее.", "NEXORA");
                Shutdown(2);
                return;
            }
            mutex = new Mutex(initiallyOwned: true, @"Local\NEXORA.Foundation.v1", out ownsMutex);
            if (!ownsMutex)
            {
                if (restoreOnly || hostedStartupRecoveryQa) { Stop(3); return; }
                if (!e.Args.Contains("--tray"))
                    MessageBox.Show("NEXORA уже открыта. Найди её значок в области уведомлений.", "NEXORA");
                Shutdown();
                return;
            }
        }

        string directory = smoke ? (dataIndex >= 0 ? e.Args[dataIndex + 1] :
            Path.Combine(Path.GetTempPath(), $"NEXORA-smoke-{Guid.NewGuid():N}")) :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NEXORA");
        if (!smoke)
        {
            pointerRecovery = PointerTrailNative.Open(directory);
            var recovered = pointerRecovery.Restore();
            if (hostedStartupRecoveryQa)
            {
                Stop(recovered == PointerTrailResult.Restored ? 0 : 3);
                return;
            }
            if (restoreOnly)
            {
                Stop(recovered == PointerTrailResult.Unavailable ? 3 : 0);
                return;
            }
        }
        var store = new SettingsStore(directory);
        var log = new LocalLog(directory);
        var previous = store.Load();
        log.Write(smoke ? "smoke_started" : "app_started");
        log.Write($"settings_{previous.Status}");
        try
        {
            var window = new MainWindow(store, log, previous, smoke || e.Args.Contains("--safe-mode"));
            MainWindow = window;
            if (smoke)
            {
                window.ContentRendered += (_, _) => Dispatcher.BeginInvoke((Action)(async () =>
                {
                    try
                    {
                        window.RunSmoke();
                        if (liveDockQa)
                        {
                            log.Write("dock_native_notepad_started");
                            await DockProcessQa.VerifyNotepadAsync(message => log.Write(message));
                            log.Write("dock_native_notepad_window_verified_and_closed");
                            await PointerTrailQa.VerifyHostedAsync(directory);
                            log.Write("pointer_trail_native_timer_verified");
                        }
                        log.Write("smoke_passed");
                        Stop(0);
                    }
                    catch (Exception ex)
                    {
                        log.Write("smoke_failed_" + ex.GetType().Name);
                        Stop(1);
                    }
                }), DispatcherPriority.ApplicationIdle);
            }
            else
            {
                try { tray = new Tray(window.Open, () => Stop(0)); }
                catch (Exception ex) { log.Write("tray_unavailable_" + ex.GetType().Name); }
                window.TrayAvailable = tray is not null;
            }
            if (smoke || !e.Args.Contains("--tray") || tray is null) window.Show();
        }
        catch (Exception ex)
        {
            log.Write("startup_failed_" + ex.GetType().Name);
            if (!smoke) MessageBox.Show("Не удалось запустить NEXORA. Повтори запуск с параметром --safe-mode.", "NEXORA");
            Stop(1);
        }
    }

    private void Stop(int code)
    {
        Exiting = true;
        Shutdown(code);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Exiting = true;
        _ = pointerRecovery?.Restore();
        tray?.Dispose();
        if (ownsMutex) mutex?.ReleaseMutex();
        mutex?.Dispose();
        base.OnExit(e);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        Exiting = true;
        _ = pointerRecovery?.Restore();
        base.OnSessionEnding(e);
    }
}
