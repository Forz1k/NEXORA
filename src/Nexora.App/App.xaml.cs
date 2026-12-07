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
    internal bool Exiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool smoke = e.Args.Contains("--smoke-test");
        int dataIndex = Array.IndexOf(e.Args, "--data-dir");
        bool loadProbe = e.Args.Contains("--qa-effects-secondary-load");
        if (loadProbe || e.Args.Contains("--qa-effects-secondary"))
        {
            string flag = loadProbe ? "--qa-effects-secondary-load" : "--qa-effects-secondary";
            if (smoke || e.Args.Length != 3 || e.Args[0] != flag || dataIndex != 1 ||
                !Path.IsPathFullyQualified(e.Args[2])) { Stop(2); return; }
            StartEffectsSecondaryQa(e.Args[2], loadProbe);
            return;
        }
        bool effectsMotionProbe = e.Args.Contains("--qa-effects-motion");
        if (effectsMotionProbe && (!smoke || e.Args.Length != 4 || dataIndex != 2 ||
                Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
                Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows"))
        { Stop(2); return; }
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
                if (!e.Args.Contains("--tray"))
                    MessageBox.Show("NEXORA уже открыта. Найди её значок в области уведомлений.", "NEXORA");
                Shutdown();
                return;
            }
        }

        string directory = smoke ? (dataIndex >= 0 ? e.Args[dataIndex + 1] :
            Path.Combine(Path.GetTempPath(), $"NEXORA-smoke-{Guid.NewGuid():N}")) :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NEXORA");
        var store = new SettingsStore(directory);
        var log = new LocalLog(directory);
        var previous = store.Load();
        log.Write(smoke ? "smoke_started" : "app_started");
        log.Write($"settings_{previous.Status}");
        try
        {
            var window = new MainWindow(store, log, previous, (smoke && !effectsMotionProbe) || e.Args.Contains("--safe-mode"));
            MainWindow = window;
            if (smoke)
            {
                window.ContentRendered += (_, _) => Dispatcher.BeginInvoke((Action)(async () =>
                {
                    try
                    {
                        if (effectsMotionProbe)
                        {
                            await window.RunEffectsMotionSmokeAsync(directory);
                            log.Write("effects_motion_hosted_verified");
                            await window.RunEffectsBenchmarkAsync(directory, "windows-server-ci", hosted: true);
                            log.Write("effects_benchmark_hosted_verified");
                            await window.RunDesktopEffectSurfaceSmokeAsync(directory);
                            log.Write("effects_desktop_layer_hosted_verified");
                            await window.ObserveRealHostedDesktopAsync(directory);
                        }
                        else window.RunSmoke();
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
        tray?.Dispose();
        if (ownsMutex) mutex?.ReleaseMutex();
        mutex?.Dispose();
        base.OnExit(e);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        Exiting = true;
        base.OnSessionEnding(e);
    }
}
