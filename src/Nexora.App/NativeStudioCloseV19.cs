using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Nexora.App;

internal static partial class NamedRuntimePilot
{
    // Only the explicit verified persistent tray opt-in affects the normal Studio close
    // policy. Selecting a temporary telemetry Host or losing the original Host revokes it.
    private static HostFence? trayCloseFence;
    private static void SelectTrayFence(HostFence fence)
    {
        ReplaceFence(fence);
        Volatile.Write(ref trayCloseFence, fence);
    }
    internal static bool LiveTrayOwnsClose
    {
        get
        {
            var f = Volatile.Read(ref trayCloseFence);
            return HasDesktopWorkerPackage && f is not null && ReferenceEquals(f, Volatile.Read(ref runtimeFence)) &&
                !f.Stopped.IsCancellationRequested;
        }
    }
}

public partial class MainWindow
{
    private NamedRuntimePilot.DesktopOwner? originalTrayCreator;
    private bool UseNativeClose => !safeMode && !readOnly && IsEnabled &&
        (NamedRuntimePilot.LiveTrayOwnsClose || originalTrayCreator is { Stopped.IsCancellationRequested: false }) &&
        !cacheCareBusy && diskScan is null && !batchBusy && !importInProgress && !videoOpening &&
        !launcherScanBusy && !gaming;

    // The byte channel exists only on a Studio created by the verified persistent native
    // tray. There is deliberately no command to close a caller-supplied PID or other Studio.
    internal async Task ObserveVerifiedTrayCloseV19()
    {
        if (safeMode || readOnly || !NamedRuntimePilot.HasDesktopWorkerPackage || !Console.IsInputRedirected) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            uint creator = DesktopWorkerV19.ReadParent();
            using var owner = await NamedRuntimePilot.AcquireDesktopOwner(creator, timeout.Token);
            if (owner is null || owner.Stopped.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
            originalTrayCreator = owner;
            using var input = Console.OpenStandardInput();
            // The one-byte command can be queued before Host ends; actual receipt on this
            // original child's private inherited pipe, not EOF or a PID lookup, is required.
            int action = await Task.Run(input.ReadByte);
            if (action == 0x53 && !Dispatcher.HasShutdownStarted && IsLoaded && IsEnabled &&
                !cacheCareBusy && diskScan is null && !batchBusy && !importInProgress && !videoOpening &&
                !launcherScanBusy && !gaming && Keyboard.FocusedElement is not TextBoxBase &&
                Application.Current is App { Exiting: false } app && ReferenceEquals(app.MainWindow, this))
                app.ExitStudioKeepingNativeRuntime();
        }
        catch (Exception ex) when (NamedRuntimePilot.IsExpected(ex) || ex is IOException or ObjectDisposedException) { }
        finally { originalTrayCreator = null; }
    }
}
