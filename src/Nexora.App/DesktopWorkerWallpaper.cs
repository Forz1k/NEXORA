using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

// Runs on the STA dispatcher of the Host's single desktop child. No Studio window, shell
// restart/creation, global wallpaper setting or screen capture. Owns just its child HWND.
internal sealed class DesktopWorkerWallpaper(string profileRoot, bool onlySyntheticSecondary = false) : IDisposable
{
    private readonly DesktopWallpaperSelectionStore config = new(profileRoot);
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DesktopActivityHolds activity = new();
    private sealed class Session(DesktopWallpaperSelection choice)
    {
        internal readonly DesktopWallpaperSelection Choice = choice;
        internal readonly CancellationTokenSource Cancel = new();
        internal readonly TaskCompletionSource<bool> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal FileStream? File;
        internal DesktopVideoDirectoryPins? Pins;
        internal IntPtr Shell, Parent;
        internal HwndSource? Surface;
        internal SilentVideo? Movie;
        internal DispatcherTimer? Watch, Capture;
        internal DesktopWallpaperEvidenceV19? Evidence;
        internal bool Opened, Held;
        internal long ResumeAfterFrame = -1;
        internal long Loops;
    }
    private Session? session;
    private DesktopWallpaperSelection? requested;
    private int recoveryEpoch;
    private bool recoveryPending;
    private bool disposed, listening, manualHold, gameHold;
    internal string Status { get; private set; } = "disabled";
    internal bool HasConfiguration { get; private set; }
    internal bool IsAttached => session is { Opened: true, Surface.IsDisposed: false } s &&
        GetShellWindow() == s.Shell && GetParent(s.Surface.Handle) == s.Parent;
    internal long CommittedFrames => session?.Movie?.Counters[3] ?? 0;
    internal long Loops => session?.Loops ?? 0;
    internal bool DecoderReleased => session is { Held: true, Movie: { Source: null } video } &&
        video.Completion.IsCompletedSuccessfully;
    internal string OutputPath => session?.Movie is not { } m || !IsAttached ? "unavailable" :
        m.UsingGpu ? "d3d11_shared_surface" : "media_foundation_rgb"; // not proof of hardware decode

    internal async Task<bool> ApplyConfiguredAsync()
    {
        dispatcher.VerifyAccess();
        if (disposed) return false;
        recoveryEpoch++; recoveryPending = false;
        try
        {
            var next = config.Load();
            HasConfiguration = next is not null && ScopeAllows(next);
            requested = HasConfiguration ? next : null;
            if (!HasConfiguration || next is null) { Stop(next is null ? "disabled" : "scope_rejected"); return false; }
            if (session?.Choice == next) return await session.Ready.Task;
            return await StartAsync(next);
        }
        catch (Exception ex) when (Expected(ex)) { HasConfiguration = false; requested = null; Stop("selection_unavailable"); return false; }
    }

    private static bool Expected(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or NotSupportedException or System.Text.Json.JsonException
        or ExternalException or System.ComponentModel.Win32Exception or OverflowException;

    internal static string? DisplayToken(string display)
    {
        var monitor = Forms.Screen.AllScreens.SingleOrDefault(x => x.DeviceName == display);
        if (monitor is null) return null;
        var rect = monitor.Bounds;
        var target = WallpaperTargetReader.Active().SingleOrDefault(x => x.X == rect.X && x.Y == rect.Y &&
            x.Width == rect.Width && x.Height == rect.Height);
        return target is null ? null : DesktopWallpaperSelection.TokenFor(target.Id);
    }

    private bool ScopeAllows(DesktopWallpaperSelection choice) => !onlySyntheticSecondary ||
        (DesktopWallpaperEvidenceV19.Allowed(choice.VideoHash) &&
         Forms.Screen.AllScreens.Count(s => !s.Primary && s.DeviceName == choice.Display) == 1);

    private async Task<bool> StartAsync(DesktopWallpaperSelection choice)
    {
        Stop("starting");
        if (!choice.Valid || !Environment.UserInteractive || Forms.SystemInformation.TerminalServerSession ||
            Environment.OSVersion.Version is not { Major: 10, Build: 19045 } || !InputDesktopIsDefault())
        { Status = "interactive_desktop_unavailable"; return false; }
        var s = session = new Session(choice);
        if (onlySyntheticSecondary && ScopeAllows(choice))
            s.Evidence = new DesktopWallpaperEvidenceV19(profileRoot, choice.VideoHash);
        try
        {
            if (DisplayToken(choice.Display) != choice.TargetToken) { Stop("display_changed"); return false; }
            var discovery = DesktopWallpaperLayer.Observe(IntPtr.Zero, choice.Display);
            var layer = discovery.Layer;
            s.Evidence?.SetAttachment(discovery);
            s.Shell = discovery.Shell;
            if (layer.Parent == IntPtr.Zero || s.Shell == IntPtr.Zero) { Stop("desktop_layer_unavailable"); return false; }
            s.Parent = layer.Parent;
            Listen();
            var token = s.Cancel.Token;
            var result = await Task.Run(async () =>
            {
                var pins = DesktopVideoDirectoryPins.Acquire(profileRoot, choice.VideoHash);
                try { return (Pins: pins, File: await config.OpenImportedAsync(choice, token).ConfigureAwait(false)); }
                catch { pins.Dispose(); throw; }
            }, token);
            if (s != session) { result.File.Dispose(); result.Pins.Dispose(); return false; }
            s.File = result.File;
            s.Pins = result.Pins;
            if (!ScopeAllows(choice) || activity.Held || !InputDesktopIsDefault() || GetShellWindow() != s.Shell ||
                DisplayToken(choice.Display) != choice.TargetToken ||
                DesktopWidgetHost.WallpaperLayer(IntPtr.Zero, choice.Display) != layer)
            { Stop("desktop_changed_before_open"); return false; }
            var bounds = layer.Bounds;
            var source = s.Surface = new HwndSource(new HwndSourceParameters("NEXORA Desktop Video", bounds.Width, bounds.Height)
            {
                ParentWindow = layer.Parent, PositionX = bounds.X, PositionY = bounds.Y, WindowStyle = 0x48000000, // child | disabled
                ExtendedWindowStyle = 0x08000020, RestoreFocusMode = System.Windows.Input.RestoreFocusMode.None,
                AcquireHwndFocusInMenuMode = false
            });
            if (!VerifyPlacement(s)) { Stop("attachment_geometry_unverified"); return false; }
            var movie = s.Movie = new SilentVideo
            {
                Accelerated = choice.Accelerated, FrameLimit = choice.Fps, SpeedRatio = choice.Speed,
                Focusable = false, IsHitTestVisible = false,
                Stretch = choice.Fit switch { 1 => Stretch.Uniform, 2 => Stretch.Fill, _ => Stretch.UniformToFill }
            };
            source.RootVisual = movie;
            movie.MediaOpened += (_, _) =>
            {
                try
                {
                    if (s != session) return;
                    if (!VerifyPlacement(s)) { Stop("attachment_lost"); return; }
                    s.Opened = true;
                    Status = "playing";
                    ApplyHold(s);
                    if (!s.Held && !SetWindowPos(source.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0057))
                    { Stop("attachment_lost"); return; }
                    StartEvidenceTimer(s);
                    s.Ready.TrySetResult(true);
                }
                catch (Exception ex) when (Expected(ex)) { if (s == session) Stop("attachment_failed"); }
            };
            movie.MediaFailed += (_, _) => { if (s == session) Stop("decoder_failed"); };
            movie.MediaEnded += (_, _) =>
            {
                if (s != session) return;
                s.Loops++;
                if (s.Loops <= 3)
                    s.Evidence?.Record("clip_loop_completed", IsAttached, CommittedFrames, Loops, OutputPath);
                if (!s.Held) movie.Play();
            };
            long deadline = Environment.TickCount64 + 15000;
            s.Watch = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1) };
            s.Watch.Tick += (_, _) =>
            {
                if (s != session) return;
                try
                {
                    if (!CanKeep(s)) { Stop("display_or_layer_changed"); ArmRecovery(); return; }
                    if (!s.Opened && Environment.TickCount64 >= deadline) { Stop("decoder_timeout"); return; }
                    if (s.Opened)
                    {
                        ApplyHold(s);
                        if (Status == "pause_decoder_release_pending" && DecoderReleased)
                        {
                            Status = "paused_resources_released";
                            s.Evidence?.Record(Status, IsAttached, CommittedFrames, Loops, OutputPath);
                        }
                        if (!s.Held && s.ResumeAfterFrame >= 0 && CommittedFrames > s.ResumeAfterFrame)
                        {
                            if (!VerifyPlacement(s) || !SetWindowPos(source.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0057))
                            { Stop("attachment_lost"); ArmRecovery(); return; }
                            s.ResumeAfterFrame = -1;
                            Status = "playing";
                            s.Evidence?.Record(Status, IsAttached, CommittedFrames, Loops, OutputPath);
                        }
                    }
                }
                catch (Exception ex) when (Expected(ex)) { Stop("desktop_unavailable"); }
            };
            s.Watch.Start();
            movie.Open(s.File.Name);
            movie.Play();
            return await s.Ready.Task;
        }
        catch (OperationCanceledException) { if (s == session) Stop("cancelled"); return false; }
        catch (Exception ex) when (Expected(ex)) { if (s == session) Stop("start_failed"); return false; }
    }

    private bool CanKeep(Session s)
    {
        if (!ScopeAllows(s.Choice) || s.Surface is not { IsDisposed: false } window || GetShellWindow() != s.Shell ||
            GetParent(window.Handle) != s.Parent) return false;
        var current = DesktopWidgetHost.WallpaperLayer(window.Handle, s.Choice.Display);
        if (current.Parent != s.Parent) return false;
        return true;
    }

    private bool VerifyPlacement(Session s)
    {
        if (!ScopeAllows(s.Choice) || s.Surface is not { IsDisposed: false } own ||
            GetShellWindow() != s.Shell || GetParent(own.Handle) != s.Parent) return false;
        var layer = DesktopWallpaperLayer.Observe(own.Handle, s.Choice.Display);
        bool verified = layer.Parent == s.Parent && GetWindowRect(own.Handle, out var rect) &&
            System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom) == layer.Target;
        s.Evidence?.SetAttachment(layer, verified);
        return verified;
    }

    private void StartEvidenceTimer(Session s)
    {
        if (s.Evidence is not { } evidence || s.Movie is null) return;
        evidence.Record("attached", IsAttached, CommittedFrames, Loops, OutputPath);
        if (!config.AllowsSyntheticSurfaceCapture()) return;
        var timer = s.Capture = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            { Interval = TimeSpan.FromMilliseconds(333) };
        long deadline = Environment.TickCount64 + 18000;
        timer.Tick += (_, _) =>
        {
            if (s != session || Environment.TickCount64 >= deadline || evidence.Done) { timer.Stop(); return; }
            if (!s.Held)
                evidence.Sample(s.Movie.Source, CommittedFrames, () => s == session && IsAttached && VerifyPlacement(s));
            if (evidence.Done)
            {
                timer.Stop();
                evidence.Record("owned_surface_capture_finished", IsAttached, CommittedFrames, Loops, OutputPath);
            }
        };
        timer.Start();
    }

    internal void SetGameMode(bool active) { dispatcher.VerifyAccess(); gameHold = active; if (session is { Opened: true } s) ApplyHold(s); }
    internal void SetPaused(bool paused) { dispatcher.VerifyAccess(); manualHold = paused; if (session is { Opened: true } s) ApplyHold(s); }

    private void ApplyHold(Session s)
    {
        bool held = WallpaperPlaybackLimits.ShouldPause(manualHold, gameHold, activity.Held, MainWindow.FullScreenForeground(s.Choice.Display));
        if (held == s.Held) return;
        s.Held = held;
        // Dropping decoder resources, rather than a loop waiting on a paused clock, keeps
        // the worker quiet under game/lock/fullscreen. Resume uses the verified source.
        if (held)
        {
            // The original wallpaper remains visible during a long resource release. Never
            // leave a black child on the monitor while its GPU surface is detached.
            if (s.Surface is { IsDisposed: false } own) SetWindowPos(own.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0097);
            s.ResumeAfterFrame = -1;
            s.Movie?.ReleasePlayback();
        }
        else { s.ResumeAfterFrame = CommittedFrames; s.Movie?.Play(); }
        Status = held ? DecoderReleased ? "paused_resources_released" : "pause_decoder_release_pending" : "resuming";
        s.Evidence?.Record(Status, IsAttached, CommittedFrames, Loops, OutputPath);
    }

    private void Listen()
    {
        if (listening) return;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        try
        {
            SystemEvents.PowerModeChanged += OnPower;
            try { SystemEvents.DisplaySettingsChanged += OnDisplay; }
            catch { SystemEvents.PowerModeChanged -= OnPower; throw; }
        }
        catch { SystemEvents.SessionSwitch -= OnSessionSwitch; throw; }
        listening = true;
    }
    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
            Post(() => { activity.SetLocked(e.Reason == SessionSwitchReason.SessionLock); if (session is { Opened: true } s) ApplyHold(s); });
    }
    private void OnPower(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is PowerModes.Suspend or PowerModes.Resume)
            Post(() => { activity.SetSuspended(e.Mode == PowerModes.Suspend); if (session is { Opened: true } s) ApplyHold(s); });
    }
    private void OnDisplay(object? sender, EventArgs e) => Post(RefreshTopology);
    internal void RefreshTopology()
    {
        dispatcher.VerifyAccess();
        if (disposed) return;
        if (session is not { } s) { ArmRecovery(); return; }
        if (s.Surface is null) return; // still validating and checking target again before attach
        try { Reconcile(s); }
        catch (Exception ex) when (Expected(ex)) { Stop("display_or_layer_changed"); ArmRecovery(); }
    }
    private void Reconcile(Session s)
    {
        if (s.Surface is not { IsDisposed: false } surface || DisplayToken(s.Choice.Display) != s.Choice.TargetToken || !CanKeep(s))
        { Stop("display_or_layer_changed"); ArmRecovery(); return; }
        var layer = DesktopWidgetHost.WallpaperLayer(surface.Handle, s.Choice.Display);
        var b = layer.Bounds;
        if (layer.Parent != s.Parent || !SetWindowPos(surface.Handle, IntPtr.Zero, b.Left, b.Top, b.Width, b.Height, 0x0014))
        { Stop("resize_failed"); ArmRecovery(); }
    }

    private async void ArmRecovery()
    {
        // Only a shell/display event or observed loss of a running surface may restart the
        // bounded recovery window. The physical specimen never reattaches itself implicitly.
        if (disposed || onlySyntheticSecondary || recoveryPending || session != null || requested is not { } choice ||
            gameHold || manualHold || activity.Held) return;
        int originalEpoch = recoveryEpoch;
        recoveryPending = true;
        try
        {
            for (int attempt=0; DesktopWidgetRecovery.NextDelay(attempt) is { } delay; attempt++)
            {
                await Task.Delay(delay);
                if (disposed || recoveryEpoch != originalEpoch || session != null || requested != choice ||
                    gameHold || manualHold || activity.Held || config.Load() != choice || !InputDesktopIsDefault()) return;
                // Never reselect the primary or another newly mapped monitor; never ask Explorer
                // to create a layer. Decoder/media failures wait for a new explicit user action.
                if (DisplayToken(choice.Display) != choice.TargetToken ||
                    DesktopWidgetHost.WallpaperLayer(IntPtr.Zero, choice.Display).Parent == IntPtr.Zero) continue;
                if (await StartAsync(choice) || Status is not ("desktop_layer_unavailable" or "display_changed" or
                    "desktop_changed_before_open" or "display_or_layer_changed" or "attachment_lost")) return;
            }
        }
        catch (Exception ex) when (Expected(ex)) { }
        finally { if (originalEpoch == recoveryEpoch) recoveryPending = false; }
    }
    private void Post(Action action)
    {
        if (dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke((Action)(() => { if (!disposed) try { action(); } catch (Exception ex) when (Expected(ex)) { Stop("system_event_failed"); } }));
    }

    internal void Stop(string reason = "stopped")
    {
        dispatcher.VerifyAccess();
        var s = session;
        s?.Evidence?.Record("stopping_" + reason, IsAttached, CommittedFrames, Loops, OutputPath);
        session = null;
        Status = reason;
        if (s is null) return;
        s.Cancel.Cancel();
        s.Ready.TrySetResult(false);
        s.Capture?.Stop();
        s.Watch?.Stop();
        try { s.Movie?.Close(); }
        finally
        {
            try { s.Surface?.Dispose(); } // remove our overlay; the system wallpaper was never changed
            finally
            {
                var heldFile=s.File; var heldDirectories=s.Pins;
                if (s.Movie?.Completion is { IsCompleted:false } finishing)
                    _=finishing.ContinueWith(_ => { heldFile?.Dispose(); heldDirectories?.Dispose(); }, TaskScheduler.Default);
                else { heldFile?.Dispose(); heldDirectories?.Dispose(); }
                s.Cancel.Dispose();
                s.Evidence?.Record("stopped_" + reason, false, s.Movie?.Counters[3] ?? 0, s.Loops, "not_attached");
                // DestroyWindow invalidates the uncovered parent area. Do not write the previous
                // wallpaper path back: that could overwrite an independent settings change.
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return; disposed = true;
        if (listening)
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch; SystemEvents.PowerModeChanged -= OnPower;
            SystemEvents.DisplaySettingsChanged -= OnDisplay; listening = false;
        }
        Stop();
    }

    internal static bool InputDesktopIsDefault()
    {
        IntPtr desktop = OpenInputDesktop(0, false, 1); // DESKTOP_READOBJECTS
        if (desktop == IntPtr.Zero) return false;
        try
        {
            var name = new System.Text.StringBuilder(256);
            return GetUserObjectInformationW(desktop, 2, name, 512, out _) &&
                string.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseDesktop(desktop); }
    }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetUserObjectInformationW(IntPtr handle, int index, System.Text.StringBuilder text, uint bytes, out uint needed);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [StructLayout(LayoutKind.Sequential)] private struct Rect32 { public int Left, Top, Right, Bottom; }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr hwnd, out Rect32 rect);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
}
