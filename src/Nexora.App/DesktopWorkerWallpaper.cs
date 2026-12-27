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
internal sealed partial class DesktopWorkerWallpaper(string profileRoot, bool onlySyntheticSecondary = false, DesktopWallpaperPairScope.Target? pairTarget=null) : IAsyncDisposable
{
    private readonly DesktopWallpaperSelectionStore config = new(profileRoot);
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DesktopActivityHolds activity = new();
    private sealed class Session(DesktopWallpaperSelection choice,bool playlist=false)
    {
        internal readonly DesktopWallpaperSelection Choice = choice;
        internal readonly bool Playlist=playlist;
        internal readonly CancellationTokenSource Cancel = new();
        internal readonly TaskCompletionSource<bool> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // Covers the entire open/attach continuation, including disposal of
        // pins obtained by a late open after this session was cancelled.
        internal readonly TaskCompletionSource StartupFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal FileStream? File;
        internal DesktopVideoDirectoryPins? Pins;
        internal IntPtr Shell, Parent, SurfaceHandle;
        internal HwndSource? Surface;
        internal SilentVideo? Movie;
        internal DesktopGifPlayback? Gif;
        internal long GifDeadline;
        internal DispatcherTimer? Watch, Capture;
        internal DesktopWallpaperEvidenceV19? Evidence;
        internal bool Opened, Held, GifPresented;
        internal readonly DesktopWallpaperResumeWatchdog Resume = new();
        internal long Loops, NextCheckpoint;
        internal int HoldReasons; // grouped/manual=1, gaming=2, session=4, covered/unavailable=8
    }
    private Session? session;
    private DesktopWallpaperSelection? requested;
    private int recoveryEpoch, startupEpoch;
    private Task? retiringDecoder;
    private bool recoveryPending, teardownUncertain, playlistTeardownUncertain, decoderFailure;
    private bool disposed, listening, manualHold, gameHold;
    internal string Status { get; private set; } = "disabled";
    internal bool HasConfiguration { get; private set; }
    internal bool IsAttached => session is { Opened: true, Surface.IsDisposed: false } s &&
        (s.Gif is null || s.GifPresented) && GetShellWindow() == s.Shell && GetParent(s.Surface.Handle) == s.Parent;
    internal long CommittedFrames => session?.Gif?.CommittedFrames ?? session?.Movie?.Counters[3] ?? 0;
    internal long Loops => session?.Gif?.Loops ?? session?.Loops ?? 0;
    internal bool DecoderReleased => session is {Held:true,Gif:{} gif} ? gif.DecoderReleased :
        session is { Held: true, Movie: { Source: null } video } && video.Completion.IsCompletedSuccessfully;
    internal string OutputPath => session?.Gif is {} gif ?
        IsAttached && gif.Frame is not null ? "gif_cpu_frozen_bitmap" : "unavailable" :
        session?.Movie is not { } m || !IsAttached ? "unavailable" :
        m.UsingGpu ? "d3d11_shared_surface" : "media_foundation_rgb"; // not proof of hardware decode

    internal async Task<bool> ApplyConfiguredAsync()
    {
        dispatcher.VerifyAccess();
        if (disposed) return false;
        recoveryEpoch++; recoveryPending = false;
        try
        {
            var configured = config.LoadConfiguration();
            if(configured.Pair!=null)
            {EndPlaylist();HasConfiguration=false;requested=null;Stop("scope_rejected");return false;}
            if(configured.Playlist is {} playlist)
            {
                // The old isolated V19 physical protocol admits exactly its
                // MP4 specimen, never a production playlist or GIF.
                if(onlySyntheticSecondary){EndPlaylist();HasConfiguration=false;requested=null;Stop("scope_rejected");return false;}
                return ConfigurePlaylist(playlist,configured.Identity);
            }
            bool leavingRotation=rotation!=null;
            EndPlaylist();
            var next=configured.Selection;
            HasConfiguration = next is not null && ScopeAllows(next);
            requested = HasConfiguration ? next : null;
            if (!HasConfiguration || next is null) { Stop(next is null ? "disabled" : "scope_rejected"); return false; }
            if(session is {} existing&&DesktopWallpaperRotation.MayReuseSingle(existing.Choice,existing.Playlist,leavingRotation,next))
                return await existing.Ready.Task;
            return await StartAsync(next);
        }
        catch (Exception ex) when (Expected(ex)) { EndPlaylist();HasConfiguration = false; requested = null; Stop("selection_unavailable"); return false; }
    }

    internal static bool Expected(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException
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
        (choice.SourceKind == DesktopWallpaperSource.Mp4 && DesktopWallpaperEvidenceV19.Allowed(choice.VideoHash) &&
         Forms.Screen.AllScreens.Count(s => !s.Primary && s.DeviceName == choice.Display) == 1);

    private async Task<bool> StartAsync(DesktopWallpaperSelection choice,DesktopWallpaperRotation? run=null)
    {
        int boundary=run?.Boundary??0;
        Stop("starting");
        int entry = startupEpoch;
        if (retiringDecoder is { } previous)
        {
            try { await previous.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (Exception ex) when (ex is TimeoutException || Expected(ex))
            {
                if (entry == startupEpoch) Status = "previous_decoder_not_released";
                return false;
            }
        }
        if (disposed || entry != startupEpoch) return false;
        // If a former playlist's exact child could not be retired, do not
        // accept a later single-selection reload as a workaround. Pure
        // legacy single-mode lifecycle semantics otherwise remain unchanged.
        if(playlistTeardownUncertain&&run is null){Status="playlist_previous_surface_unverified_stop_worker_required";return false;}
        if(run!=null && !MayOpenPlaylist(run,choice,boundary))return false;
        if(!PairMayOpen(choice))return false;
        if (!choice.Valid || !Environment.UserInteractive || Forms.SystemInformation.TerminalServerSession ||
            Environment.OSVersion.Version is not { Major: 10, Build: 19045 } || !InputDesktopIsDefault())
        { Status = "interactive_desktop_unavailable"; return false; }
        var s = session = new Session(choice,run!=null);
        try
        {
            if (onlySyntheticSecondary && ScopeAllows(choice))
                s.Evidence = new DesktopWallpaperEvidenceV19(profileRoot, choice.VideoHash);
            if (DisplayToken(choice.Display) != choice.TargetToken) { Stop("display_changed"); return false; }
            var discovery = DesktopWallpaperLayer.Observe(IntPtr.Zero, choice.Display,pairTarget?.Scope.Registered);
            var layer = discovery.Layer;
            s.Evidence?.SetAttachment(discovery);
            s.Shell = discovery.Shell;
            if (layer.Parent == IntPtr.Zero || s.Shell == IntPtr.Zero) { Stop("desktop_layer_unavailable"); return false; }
            s.Parent = layer.Parent;
            Listen();
            var token = s.Cancel.Token;
            DesktopWorkerMedia.Lease result;
            try
            {
                result = await DesktopWorkerMedia.OpenAsync(profileRoot,config,choice,run!=null,token,pair:pairTarget!=null);
            }
            catch(Exception ex) when((run!=null||pairTarget!=null)&&Expected(ex))
            {if(s==session)Stop(pairTarget!=null?"pair_source_rejected":"playlist_source_rejected");return false;}
            if (s != session)
            {
                try { result.File.Dispose(); } finally { result.Pins.Dispose(); }
                return false;
            }
            s.File = result.File;
            s.Pins = result.Pins;
            if(run!=null&&!MayOpenPlaylist(run,choice,boundary)){if(s==session)Stop(Status);return false;}
            if(!PairMayOpen(choice)){if(s==session)Stop(Status);return false;}
            if (!ScopeAllows(choice) || activity.Held || !InputDesktopIsDefault() || GetShellWindow() != s.Shell ||
                DisplayToken(choice.Display) != choice.TargetToken ||
                DesktopWidgetHost.WallpaperLayer(IntPtr.Zero, choice.Display,pairTarget?.Scope.Registered) != layer)
            { Stop("desktop_changed_before_open"); return false; }
            var bounds = layer.Bounds;
            var source = s.Surface = new HwndSource(new HwndSourceParameters(choice.SourceKind==DesktopWallpaperSource.Gif?"NEXORA Desktop GIF":"NEXORA Desktop Video", bounds.Width, bounds.Height)
            {
                ParentWindow = layer.Parent, PositionX = bounds.X, PositionY = bounds.Y, WindowStyle = 0x48000000, // child | disabled
                ExtendedWindowStyle = 0x08000020, RestoreFocusMode = System.Windows.Input.RestoreFocusMode.None,
                AcquireHwndFocusInMenuMode = false
            });
            s.SurfaceHandle=source.Handle;
            if(pairTarget!=null&&!pairTarget.Register(s.SurfaceHandle)){Stop("pair_owned_registry_rejected");return false;}
            if (!VerifyPlacement(s)) { Stop("attachment_geometry_unverified"); return false; }
            if(result.Gif is {} gifSource)return await StartGifAsync(s,source,gifSource);
            var movie = s.Movie = new SilentVideo
            {
                Accelerated = choice.Accelerated, FrameLimit = choice.Fps, SpeedRatio = choice.Speed,
                TrackDecoderLifecycle = true,
                Focusable = false, IsHitTestVisible = false,
                Stretch = choice.Fit switch { 1 => Stretch.Uniform, 2 => Stretch.Fill, _ => Stretch.UniformToFill }
            };
            source.RootVisual = movie;
            movie.MediaOpened += (_, _) =>
            {
                try
                {
                    if (s != session) return;
                    if(!PlaylistMayPresent(s)||!PairMayPresent(s))return;
                    if (!VerifyPlacement(s)) { Stop("attachment_lost"); return; }
                    s.Opened = true;
                    decoderFailure = false; // a verified replacement opened; this does not certify playback
                    Status = "playing";
                    ApplyHold(s);
                    if (s != session) return;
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
                    Note(s, "clip_loop_completed");
                if (!s.Held) { if(pairTarget!=null&&!PairMayPresent(s))return; movie.Play(); }
            };
            long deadline = Environment.TickCount64 + 15000;
            s.Watch = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1) };
            s.Watch.Tick += (_, _) =>
            {
                if (s != session) return;
                try
                {
                    if (!CanKeep(s)) { Stop("display_or_layer_changed"); ArmRecovery(); return; }
                    if(run!=null && !s.Opened && PlaylistHeld(run)){run.CrossHoldBoundary(PlaylistNow());Stop("playlist_activation_held");return;}
                    if(pairTarget!=null&&!s.Opened&&PairHeld()){Stop("pair_activation_held");return;}
                    if (!s.Opened && Environment.TickCount64 >= deadline) { Stop("decoder_timeout"); return; }
                    long now = Environment.TickCount64;
                    if (s.Opened)
                    {
                        ApplyHold(s);
                        if (s != session) return;
                        if(pairTarget!=null&&!s.Held&&!s.Resume.Pending&&movie.Source!=null&&CommittedFrames>0&&OwnVisible(s))PairFrameConfirmed();
                        if (Status == "pause_decoder_release_pending" && DecoderReleased)
                        {
                            Status = "paused_resources_released";
                            Note(s, Status);
                        }
                        if (!s.Held && s.Resume.Pending)
                        {
                            var phase = s.Resume.Phase;
                            switch (s.Resume.Observe(now, CommittedFrames, movie.Counters[5], DecoderDrained(movie), movie.Source is not null))
                            {
                                case DesktopWallpaperResumeWatchdog.Action.Show:
                                    if(!PlaylistMayPresent(s)||!PairMayPresent(s))return;
                                    if (!VerifyPlacement(s) || !SetWindowPos(source.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0057))
                                    { Stop("attachment_lost"); ArmRecovery(); return; }
                                    Status = "playing";
                                    Note(s, Status);
                                    break;
                                case DesktopWallpaperResumeWatchdog.Action.DrainGpu:
                                    // Keep the own child hidden; there is still only one reader.
                                    Status = "resuming_draining_gpu";
                                    movie.ReleasePlayback();
                                    Note(s, Status);
                                    break;
                                case DesktopWallpaperResumeWatchdog.Action.StartRgb:
                                    if(pairTarget!=null&&!PairMayPresent(s))return;
                                    movie.Accelerated = false;
                                    Status = "resuming_rgb_fallback";
                                    movie.Play();
                                    Note(s, Status);
                                    break;
                                case DesktopWallpaperResumeWatchdog.Action.Timeout:
                                    string cause = phase == DesktopWallpaperResumeWatchdog.Stage.DrainingGpu
                                        ? "rgb_retry_previous_decoder_not_released" : movie.CurrentDecodeStage.ToString().ToLowerInvariant();
                                    // User can explicitly reload; a topology event must not
                                    // start a new decoder automatically after this failure.
                                    requested = null;
                                    Stop("resume_timeout_" + cause);
                                    return;
                            }
                        }
                    }
                    if (s.Evidence != null && now >= s.NextCheckpoint)
                    {
                        s.NextCheckpoint = now + 5_000;
                        Note(s, Status, archive: false);
                    }
                }
                catch (Exception ex) when (Expected(ex)) { Stop("desktop_unavailable"); }
            };
            s.Watch.Start();
            movie.Open(result.PlaybackPath!);
            movie.Play();
            return await s.Ready.Task;
        }
        catch (OperationCanceledException) { if (s == session) Stop("cancelled"); return false; }
        catch (Exception ex) when (Expected(ex)) { if (s == session) Stop("start_failed"); return false; }
        finally { s.StartupFinished.TrySetResult(); }
    }

    private bool CanKeep(Session s)
    {
        if (!ScopeAllows(s.Choice) || s.Surface is not { IsDisposed: false } window || GetShellWindow() != s.Shell ||
            GetParent(window.Handle) != s.Parent) return false;
        if(rotation is {} run&&!PlaylistTargetPresent(s,run))return false;
        if(!PairMayKeep(s))return false;
        var current = DesktopWidgetHost.WallpaperLayer(window.Handle, s.Choice.Display,pairTarget?.Scope.Registered);
        if (current.Parent != s.Parent) return false;
        return true;
    }

    private bool VerifyPlacement(Session s)
    {
        if (!ScopeAllows(s.Choice) || s.Surface is not { IsDisposed: false } own ||
            GetShellWindow() != s.Shell || GetParent(own.Handle) != s.Parent) return false;
        if(!PairMayKeep(s))return false;
        var layer = DesktopWallpaperLayer.Observe(own.Handle, s.Choice.Display,pairTarget?.Scope.Registered);
        bool verified = layer.Parent == s.Parent && GetWindowRect(own.Handle, out var rect) &&
            System.Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom) == layer.Target;
        s.Evidence?.SetAttachment(layer, verified);
        return verified;
    }

    private void StartEvidenceTimer(Session s)
    {
        if (s.Evidence is not { } evidence || s.Movie is null) return;
        Note(s, "attached");
        if (!config.AllowsSyntheticSurfaceCapture()) return;
        var timer = s.Capture = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            { Interval = TimeSpan.FromMilliseconds(333) };
        long deadline = Environment.TickCount64 + 18000;
        timer.Tick += (_, _) =>
        {
            if (s != session || Environment.TickCount64 >= deadline || evidence.Done) { timer.Stop(); return; }
            if (!s.Held && !s.Resume.Pending)
                evidence.Sample(s.Movie.Source, CommittedFrames,
                    () => s == session && IsAttached && OwnVisible(s) && VerifyPlacement(s));
            if (evidence.Done)
            {
                timer.Stop();
                Note(s, "owned_surface_capture_finished");
            }
        };
        timer.Start();
    }

    internal void SetGameMode(bool active) { dispatcher.VerifyAccess(); if(gameHold!=active){gameHold = active;PlaylistBoundary();PairBoundary();} if (session is { Opened: true } s) ApplyHold(s); }
    internal void SetPaused(bool paused) { dispatcher.VerifyAccess(); if(manualHold!=paused){manualHold = paused;PlaylistBoundary();PairBoundary();} if (session is { Opened: true } s) ApplyHold(s); }

    private void ApplyHold(Session s)
    {
        bool covered = MainWindow.FullScreenForeground(s.Choice.Display);
        s.HoldReasons = (manualHold ? 1 : 0) | (gameHold ? 2 : 0) | (activity.Held ? 4 : 0) | (covered ? 8 : 0);
        bool held = WallpaperPlaybackLimits.ShouldPause(manualHold, gameHold, activity.Held, covered) ||
            (rotation!=null||pairTarget!=null)&&!InputDesktopIsDefault();
        if (held == s.Held) return;
        s.Held = held;
        if(rotation is {} rotationRun)rotationRun.CrossHoldBoundary(PlaylistNow());
        if(!held&&(!PlaylistMayPresent(s)||!PairMayPresent(s)))return;
        if(s.Gif is {} gif){ApplyGifHold(s,gif,held);return;}
        if (s.Movie is not { } movie) return;
        if (held)
        {
            // Do not display a blank child during a hold or on a failed native hide.
            if (s.Surface is not { IsDisposed: false } own ||
                !SetWindowPos(own.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0097))
            { Stop("hold_hide_failed"); return; }
            s.Resume.Reset();
            movie.ReleasePlayback();
        }
        else
        {
            s.Resume.Begin(Environment.TickCount64, CommittedFrames, movie.Counters[5], movie.Accelerated);
            movie.Play();
        }
        Status = held ? DecoderReleased ? "paused_resources_released" : "pause_decoder_release_pending" : "resuming";
        Note(s, Status);
    }

    private static bool DecoderDrained(SilentVideo movie) => movie.Source is null && movie.Completion.IsCompletedSuccessfully;
    private static bool OwnVisible(Session s) => s.Surface is { IsDisposed: false } source && IsWindowVisible(source.Handle);

    private void Note(Session s, string state, bool archive = true, bool terminal = false)
    {
        if (s.Evidence is not { } evidence) return;
        var movie = s.Movie;
        evidence.Record(state, !terminal && IsAttached, movie?.Counters[3] ?? 0, s.Loops, terminal ? "not_attached" : OutputPath,
            new { surfaceVisible = !terminal && OwnVisible(s), holdReasons = s.HoldReasons, held = s.Held,
                resume = s.Resume.Phase.ToString(), decoder = movie?.CurrentDecodeStage.ToString(),
                requestedAcceleration = movie?.Accelerated, decoderTaskFinished = movie?.Completion.IsCompletedSuccessfully,
                decoded = movie is null ? 0 : Interlocked.Read(ref movie.Counters[0]), gpuCommitMisses = movie?.Counters[5] ?? 0 }, archive);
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
            Post(() => { if(activity.SetLocked(e.Reason == SessionSwitchReason.SessionLock)){PlaylistBoundary();PairBoundary();} if (session is { Opened: true } s) ApplyHold(s); });
    }
    private void OnPower(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is PowerModes.Suspend or PowerModes.Resume)
            Post(() => { if(activity.SetSuspended(e.Mode == PowerModes.Suspend)){PlaylistBoundary();PairBoundary();} if (session is { Opened: true } s) ApplyHold(s); });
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
        var layer = DesktopWidgetHost.WallpaperLayer(surface.Handle, s.Choice.Display,pairTarget?.Scope.Registered);
        var b = layer.Bounds;
        if (layer.Parent != s.Parent || !SetWindowPos(surface.Handle, IntPtr.Zero, b.Left, b.Top, b.Width, b.Height, 0x0014))
        { Stop("resize_failed"); ArmRecovery(); }
    }

    private async void ArmRecovery()
    {
        if(rotation is {} run){ArmPlaylistRecovery(run);return;}
        if(pairTarget!=null)return; // its own finite recovery timer is armed by PairStopped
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
        startupEpoch++;
        var s = session;
        if (s != null)
        {
            // MediaFailed is an event: its Task can still have completed normally.
            // A later STOP must not certify a failed generation as a successful run.
            if (reason is "decoder_failed" or "decoder_timeout" or "start_failed" or "gif_decoder_failed" or "gif_decoder_timeout" ||
                reason.StartsWith("resume_timeout_", StringComparison.Ordinal)) decoderFailure = true;
            Note(s, "stopping_" + reason);
        }
        session = null;
        Status = reason;
        if(s!=null){PlaylistStopped(s,reason);PairStopped(s,reason);}
        if (s is null) return;
        s.Cancel.Cancel();
        s.Ready.TrySetResult(false);
        s.Capture?.Stop();
        s.Watch?.Stop();
        try
        {
            // Hide only the HWND we own, before destroying its redirected
            // surface. Never repaint Explorer or overwrite a wallpaper assignment.
            if (s.Surface is { IsDisposed: false } own)
            {
                if (!SetWindowPos(own.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0097) || IsWindowVisible(own.Handle))
                    MarkSurfaceUncertain(s); // do not throw from topology/session event callbacks
            }
        }
        finally
        {
            try { s.Gif?.Dispose(); s.Movie?.Close(); }
            finally
            {
                try
                {
                    if (s.Surface is { IsDisposed: false } own)
                    {
                        try { own.RootVisual = null; }
                        finally
                        {
                            try { own.Dispose(); }
                            catch { if(s.Playlist||pairTarget!=null||strictModeRetirement)MarkSurfaceUncertain(s);throw; }
                        }
                    }
                }
                finally
                {
                    // A playlist must not open another renderer if the old
                    // exact child is not confirmed destroyed, even when its
                    // decode task and source pins did retire successfully.
                    bool destroyed=s.SurfaceHandle==IntPtr.Zero||!IsWindow(s.SurfaceHandle);
                    if(!destroyed)MarkSurfaceUncertain(s);
                    if(pairTarget!=null&&!pairTarget.Retire(s.SurfaceHandle,destroyed))MarkSurfaceUncertain(s);
                    retiringDecoder = RetireAsync(s);
                    Note(s, "stopped_" + reason, terminal: true);
                }
            }
        }
    }

    private void MarkSurfaceUncertain(Session s)
    {
        teardownUncertain=true;
        if(s.Playlist)playlistTeardownUncertain=true;
        pairTarget?.Scope.Invalidate();
    }

    private static Task RetireAsync(Session s) =>
        DesktopSessionRetirement.Drain(s.StartupFinished.Task, s.Gif?.Completion ?? s.Movie?.Completion ?? Task.CompletedTask,
            s.Cancel.Token, () =>
            {
                try { s.File?.Dispose(); }
                finally { try { s.Pins?.Dispose(); } finally { s.Cancel.Dispose(); } }
            });

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        recoveryEpoch++;
        EndPlaylist();EndPair();
        requested = null;
        if (listening)
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch; SystemEvents.PowerModeChanged -= OnPower;
            SystemEvents.DisplaySettingsChanged -= OnDisplay; listening = false;
        }
        Stop();
        // Keep pumping this dispatcher so in-flight WPF/open continuations can
        // finish. A timeout is a failed STOP, not a successful acknowledgement.
        if (retiringDecoder is { } retiring)
            await retiring.WaitAsync(strictModeRetirement?TimeSpan.FromSeconds(2):TimeSpan.FromMilliseconds(850));
        if (teardownUncertain) throw new InvalidOperationException("Desktop surface hide/destruction was not confirmed.");
        // A normal STOP still reports a failed decoder as failure. Explicit
        // mode replacement only certifies its teardown, not its playback:
        // a fully retired failed source may be replaced by the user.
        if (decoderFailure&&!strictModeRetirement) throw new InvalidOperationException("The selected desktop decoder did not recover.");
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
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr hwnd);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
}
