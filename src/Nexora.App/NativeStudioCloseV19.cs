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
    // tray. Navigation is fixed, local UI only; neither command can name a different process.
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
            // The sender is still the exact verified original Host; the byte channel
            // is private to this child. Never interpret EOF or unknown bytes as an action.
            await ConsumeOriginalStudioCommands(input, () => !Dispatcher.HasShutdownStarted &&
                !owner.Stopped.IsCancellationRequested && ReferenceEquals(originalTrayCreator, owner),
                () =>
                {
                    if (Application.Current is App { Exiting: false } app && ReferenceEquals(app.MainWindow, this))
                        _ = OpenAuroraFromOriginalTray();
                },
                () =>
                {
                    // Preserve the old close-only safety predicate.
                    if (!Dispatcher.HasShutdownStarted && IsLoaded && IsEnabled &&
                        !cacheCareBusy && diskScan is null && !batchBusy && !importInProgress && !videoOpening &&
                        !launcherScanBusy && !gaming && Keyboard.FocusedElement is not TextBoxBase &&
                        Application.Current is App { Exiting: false } app && ReferenceEquals(app.MainWindow, this))
                        app.ExitStudioKeepingNativeRuntime();
                });
        }
        catch (Exception ex) when (NamedRuntimePilot.IsExpected(ex) || ex is IOException or ObjectDisposedException) { }
        finally { originalTrayCreator = null; }
    }
    // Existing redirected stdin transport; 0x41 is navigation, 0x53 is the
    // original terminal close. Unknown byte/EOF ends the stream fail-closed.
    // The explicit close already queued by the verified original Host remains
    // valid even if the Host has just exited; navigation needs a live fence.
    internal static async Task ConsumeOriginalStudioCommands(Stream input, Func<bool> ownerLive,
        Action aurora, Action close)
    {
        while (true)
        {
            int command = await Task.Run(input.ReadByte);
            if (command == 0x53) { close(); return; }
            if (command != 0x41) return;
            if (ownerLive()) aurora();
        }
    }

    private bool OpenAuroraFromOriginalTray()
    {
        // The caller already authenticated the exact Host and its original
        // inherited pipe. This operation is only local UI navigation.
        if (!AuroraProposalAvailable || !IsEnabled || Dispatcher.HasShutdownStarted) return false;
        Open(); // existing explicit tray activation: restore/show the same WPF Window
        SelectBaseStudioRoute(SettingsNav);
        AuroraProposalPanel.IsExpanded = true;
        AuroraProposalPanel.BringIntoView();
        UpdateLayout();
        return SettingsPage.IsVisible && AuroraProposalPanel.IsExpanded && AuroraProposalPanel.IsEnabled;
    }

}
