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
                },
                () =>
                {
                    if (Application.Current is App { Exiting: false } app && ReferenceEquals(app.MainWindow, this))
                        _ = OpenWidgetEditorFromOriginalTray();
                },
                () =>
                {
                    if (Application.Current is App { Exiting: false } app && ReferenceEquals(app.MainWindow, this))
                        _ = OpenNotesLandingFromOriginalTray();
                });
        }
        catch (Exception ex) when (NamedRuntimePilot.IsExpected(ex) || ex is IOException or ObjectDisposedException) { }
        finally { originalTrayCreator = null; }
    }
    // Existing redirected stdin transport; 0x41 is fixed Aurora navigation,
    // 0x57 is fixed Widgets editor navigation, 0x4e is fixed gated Notes
    // landing, 0x53 is the original terminal close. Unknown byte/EOF fails closed.
    // The explicit close already queued by the verified original Host remains
    // valid even if the Host has just exited; navigation needs a live fence.
    internal static async Task ConsumeOriginalStudioCommands(Stream input, Func<bool> ownerLive,
        Action aurora, Action close, Action? widgets = null, Action? notes = null)
    {
        while (true)
        {
            int command = await Task.Run(input.ReadByte);
            if (command == 0x53) { close(); return; }
            Action? navigate = command switch { 0x41 => aurora, 0x57 => widgets, 0x4e => notes, _ => null };
            if (navigate is null) return;
            if (ownerLive()) navigate();
        }
    }

    private bool OpenAuroraFromOriginalTray()
    {
        // The caller already authenticated the exact Host and its original
        // inherited pipe. This operation is only local UI navigation.
        // A visible completed reply is private UI state too. Inspect only the
        // presentation flag, not its contents, and protect the common W26/27
        // active draft state before any navigation/Show. Widget controls are
        // unrelated to this route and must not be required.
        if (!CanNavigateOwnedPage || !AuroraProposalAvailable || !SettingsNav.IsEnabled ||
            AuroraReplyPanel.Visibility == Visibility.Visible) return false;
        SelectBaseStudioRoute(SettingsNav);
        // Stage the actual Settings page while this exact child can be hidden;
        // never expose a previously selected private widget view during Show.
        if (SettingsPage.Visibility != Visibility.Visible || WidgetsPage.Visibility == Visibility.Visible ||
            PortableNoteEditor.IsVisible) return false;
        Open(); // existing explicit tray activation: restore/show the same WPF Window
        if (!AuroraProposalAvailable || !IsEnabled) return false;
        AuroraProposalPanel.IsExpanded = true;
        AuroraProposalPanel.BringIntoView();
        UpdateLayout();
        return SettingsPage.IsVisible && AuroraProposalPanel.IsExpanded && AuroraProposalPanel.IsEnabled;
    }

    // Explicit remote-to-this-window navigation must not discard an active
    // Studio draft, review, decode or editing gesture. Only state/identity is
    // inspected: never read note/task/photo/offer contents. Manual navigation
    // retains its existing behavior and cancellation policy.
    private bool WidgetEditorRouteHasDraft => workflowConfirming || workflowExecuting || workflowTicket is not null ||
        auroraProposalActive is not null || auroraPreview is not null ||
        auroraWorkflowActive is not null || auroraWorkflowBinding is not null || auroraWorkflowPending is not null ||
        auroraAppearanceActive is not null || auroraAppearancePending is not null || auroraAppearanceReviewing ||
        (!widgetNoteHidden && noteDraftDirty) || notePreview is not null || photoDraft is not null || photoDecode is not null ||
        mapDrag is not null || (WidgetCreatorPage.IsVisible && creatorHasContext) ||
        (BoardContent.IsVisible && (EditLayout.IsChecked == true || checklistRevealed)) ||
        (stagedTheme is not null && AppearanceApplyScene.IsEnabled) || cachePlan is not null ||
        pendingWallFiles.Length != 0 || stagedImportInFlight || CollectionEdit.IsVisible || CollectionRenameEditor.IsVisible ||
        StudioMaterialDraftActive;

    // Common state-only W26/W27 refusal for all explicit private tray navigation.
    // Widget/Notes retain their exact additional controls-availability gate.
    // Manual navigation retains its existing cancellation and consent behavior.
    private bool CanNavigateOwnedPage => ready && !safeMode && !readOnly && IsEnabled &&
        !Dispatcher.HasShutdownStarted && !desktopSessionLocked && !noteConfirmationOpen && !gaming &&
        !cacheCareBusy && diskScan is null && !batchBusy && !importInProgress && !videoOpening &&
        !launcherScanBusy && !WidgetEditorRouteHasDraft && !(IsVisible && Keyboard.FocusedElement is TextBoxBase);
    private bool CanNavigateOwnedEditor => CanNavigateOwnedPage && DesktopWidgetControls.IsEnabled;

    private bool OpenWidgetEditorFromOriginalTray()
    {
        // Exact authenticated Host + inherited byte pipe were checked by the
        // caller. This explicit action changes the open Studio page only;
        // never enable, apply, start or publish any widget automatically.
        if (!CanNavigateOwnedEditor || !WidgetsNav.IsEnabled) return false;
        Open();
        SelectBaseStudioRoute(WidgetsNav);
        SelectWidgetPane(EditorTab, new RoutedEventArgs());
        UpdateLayout();
        return WidgetsPage.IsVisible && WidgetMapEditor.IsVisible && WidgetCanvasFrame.IsVisible;
    }

    private bool OpenNotesLandingFromOriginalTray()
    {
        if (!CanNavigateOwnedEditor || !ToolsNav.IsEnabled) return false;
        // Stage the ordinary Notes gate while the verified child may still be
        // hidden/minimized. Do not Show a previously selected private surface.
        // W26 guard forbids active drafts above; only the existing empty/gated
        // editor presentation is reset. No board load, reveal, save, preview,
        // consent, or OpenToolNoteEditor call is made by this route.
        ResetToolEditor();
        SelectBaseStudioRoute(ToolsNav);
        if (ToolsPage.Visibility != Visibility.Visible || WidgetsPage.Visibility == Visibility.Visible ||
            ToolNoteSlot.Content is not null || PortableNoteEditor.IsVisible) return false;
        Open();
        if (!MayUseTool) return false;
        SelectToolRoute(61);
        UpdateLayout();
        return ToolsPage.IsVisible && ToolNotePanel.IsVisible && ToolNoteOpen.IsVisible && ToolNoteOpen.IsEnabled &&
            ToolNoteSlot.Content is null && !PortableNoteEditor.IsVisible && !WidgetNote.IsVisible && toolRoute == 61;
    }

}
