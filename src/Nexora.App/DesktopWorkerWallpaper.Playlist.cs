using System;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class DesktopWorkerWallpaper
{
    // Awake-only monotonic milliseconds; still explicitly park on the
    // independent hold notifications. A delayed resume notification cannot
    // turn time spent in system sleep into playlist playback.
    internal static long PlaylistNow()
    {
        if(!QueryUnbiasedInterruptTime(out ulong ticks))throw new InvalidOperationException("Awake-time clock unavailable.");
        return checked((long)(ticks/10_000));
    }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool QueryUnbiasedInterruptTime(out ulong time);

    private DesktopWallpaperRotation? rotation;
    private DispatcherTimer? rotationTimer;

    private bool ConfigurePlaylist(DesktopWallpaperPlaylist playlist,string identity)
    {
        EndPlaylist();Stop("playlist_configured_start_pending");
        var run=new DesktopWallpaperRotation(playlist,identity);
        rotation=run;HasConfiguration=true;requested=null;
        Listen();
        rotationTimer=new DispatcherTimer(DispatcherPriority.Background,dispatcher){Interval=TimeSpan.FromSeconds(1)};
        rotationTimer.Tick+=PollPlaylist;
        rotationTimer.Start();
        // The native START/RELOAD protocol has a fixed deadline. The caller
        // acknowledges a valid opted-in *configuration*, not a visible frame;
        // decoding/rotation is asynchronous, one candidate at a time.
        return false;
    }

    private void EndPlaylist()
    {
        if(rotationTimer is {} timer){timer.Stop();timer.Tick-=PollPlaylist;rotationTimer=null;}
        if(rotation!=null){rotation.Terminal=true;rotation=null;requested=null;}
    }

    private bool PlaylistCurrent(DesktopWallpaperRotation run)=>!disposed&&!run.Terminal&&ReferenceEquals(run,rotation);
    private bool PlaylistAuthority(DesktopWallpaperRotation run,DesktopWallpaperSelection choice)
    {
        if(!PlaylistCurrent(run)||run.Target!=choice||onlySyntheticSecondary)return false;
        try{return run.Matches(config.LoadConfiguration());}
        catch(Exception ex)when(Expected(ex)){return false;}
    }
    private void InvalidatePlaylist(DesktopWallpaperRotation run)
    {
        if(!ReferenceEquals(rotation,run))return;
        run.Terminal=true;rotationTimer?.Stop();requested=null;HasConfiguration=false;
        Stop("playlist_snapshot_changed_reload_required");
    }
    private bool PlaylistHeld(DesktopWallpaperRotation run)=>manualHold||gameHold||activity.Held||
        !InputDesktopIsDefault()||MainWindow.FullScreenForeground(run.Playlist.Entries[0].Display);

    private bool MayOpenPlaylist(DesktopWallpaperRotation run,DesktopWallpaperSelection choice,int boundary)
    {
        if(!PlaylistCurrent(run))return false;
        if(!run.RequireRetirement(!teardownUncertain))
        {
            rotationTimer?.Stop();requested=null;
            Status="playlist_previous_surface_unverified_stop_worker_required";
            return false;
        }
        if(!PlaylistAuthority(run,choice)){InvalidatePlaylist(run);return false;}
        if(PlaylistHeld(run)||run.Boundary!=boundary){Status="playlist_activation_held";return false;}
        return true;
    }

    private bool PlaylistMayPresent(Session s)
    {
        if(rotation is not {} run)return true;
        if(!PlaylistAuthority(run,s.Choice)){InvalidatePlaylist(run);return false;}
        // A replaced display can have the same geometry/layer. Check its
        // current stable identity immediately before showing/restarting the
        // exact owned surface, not only before the asynchronous source open.
        if(!PlaylistTargetPresent(s,run)){Stop("display_changed");ArmRecovery();return false;}
        if(!InputDesktopIsDefault()){run.CrossHoldBoundary(PlaylistNow());Stop("playlist_activation_held");return false;}
        return true;
    }

    private static bool PlaylistTargetPresent(Session s,DesktopWallpaperRotation run)=>
        run.MatchesTarget(s.Choice,DisplayToken(s.Choice.Display));

    private void PlaylistBoundary()
    {
        if(rotation is not {} run||!PlaylistCurrent(run))return;
        run.CrossHoldBoundary(PlaylistNow());
        if(session is {Opened:false} opening&&opening.Choice==run.Target&&PlaylistHeld(run))
            Stop("playlist_activation_held");
    }

    private async void PollPlaylist(object? sender,EventArgs e)
    {
        if(rotation is not {} run||!PlaylistCurrent(run))return;
        try
        {
            long now=PlaylistNow();
            bool held=PlaylistHeld(run);
            run.ObserveHold(now,held);
            if(held)
            {
                run.Park(now);
                if(session is {Opened:false} opening&&opening.Choice==run.Target)Stop("playlist_activation_held");
                // Preserve the exact in-flight cancellation/failure status
                // until its startup continuation classifies the outcome.
                else if(session is null&&!run.Busy)Status="playlist_held";
                return;
            }
            if(run.Busy||recoveryPending)return;
            if(run.TopologyBlocked){ArmPlaylistRecovery(run);return;} // a held recovery resumes its finite window
            if(session is {} s)
            {
                bool visible=s.Choice==run.Target && IsAttached && OwnVisible(s) && !s.Held && !s.Resume.Pending &&
                    (s.Gif is {} gif ? gif.Frame!=null&&s.GifPresented : s.Movie is {Source:not null}&&CommittedFrames>0);
                if(!run.Observe(now,held,visible,s.Choice))return;
                if(!run.SelectNext())return;
            }
            else if(run.Target is null&&!run.SelectNext())
            {run.Terminal=true;rotationTimer?.Stop();Status="playlist_no_playable_sources";return;}
            if(run.Target is {} choice)await ActivatePlaylist(run,choice);
        }
        catch(Exception ex)when(Expected(ex))
        {if(PlaylistCurrent(run)){run.Terminal=true;rotationTimer?.Stop();Stop("playlist_failed_reload_required");}}
    }

    private async Task<bool> ActivatePlaylist(DesktopWallpaperRotation run,DesktopWallpaperSelection choice)
    {
        if(!PlaylistCurrent(run)||run.Busy)return false;
        // A consumed due event is a committed transition intent. If a hold
        // appears before the next open, retire the former source now and park
        // the next exact target; never leave an orphan old target visible.
        if(session is {} previous&&previous.Choice!=choice)Stop("playlist_transition_pending");
        if(!MayOpenPlaylist(run,choice,run.Boundary))return false;
        bool recovering=run.TopologyBlocked;
        run.Busy=true;run.TopologyBlocked=false;requested=choice;
        try
        {
            bool started=await StartAsync(choice,run);
            if(!PlaylistCurrent(run))return false;
            if(started)return true;
            if(run.Target!=choice)return false; // a rejected candidate already advanced the state
            if(Status is "playlist_activation_held" or "playlist_held")
            {run.TopologyBlocked=recovering||run.TopologyBlocked;return false;}
            if(TopologyLoss(Status)){run.TopologyBlocked=true;return false;}
            // No retries for uncertain retirement, unexpected OS/decoder
            // lifecycle failures, or unsupported interactive environments.
            if(!run.TopologyBlocked){run.Terminal=true;rotationTimer?.Stop();requested=null;}
            return false;
        }
        finally
        {
            run.Busy=false;
            if(PlaylistCurrent(run)&&run.TopologyBlocked&&!recoveryPending)ArmPlaylistRecovery(run);
        }
    }

    private static bool TopologyLoss(string state)=>state is "desktop_layer_unavailable" or "display_changed" or
        "desktop_changed_before_open" or "display_or_layer_changed" or "attachment_lost" or "resize_failed";
    private static bool SourceLoss(string state)=>state is "playlist_source_rejected" or "decoder_failed" or "decoder_timeout" or
        "gif_decoder_failed" or "gif_decoder_timeout" || state.StartsWith("resume_timeout_",StringComparison.Ordinal);

    private void PlaylistStopped(Session s,string reason)
    {
        if(rotation is not {} run||!PlaylistCurrent(run)||s.Choice!=run.Target||reason=="starting")return;
        try{run.Park(PlaylistNow());}
        catch(Exception ex)when(Expected(ex))
        {run.Terminal=true;rotationTimer?.Stop();requested=null;return;} // a clock failure cannot prevent retirement
        if(reason=="playlist_activation_held")return;
        if(SourceLoss(reason))
        {
            run.Reject(s.Choice);requested=null;
            if(run.Terminal){rotationTimer?.Stop();Status="playlist_no_playable_sources";}
            return;
        }
        if(TopologyLoss(reason)){run.TopologyBlocked=true;return;}
        run.Terminal=true;rotationTimer?.Stop();requested=null;
    }

    private async void ArmPlaylistRecovery(DesktopWallpaperRotation run)
    {
        if(!PlaylistCurrent(run)||!run.TopologyBlocked||run.Busy||recoveryPending||session!=null||run.Target is not {} choice)return;
        int originalEpoch=recoveryEpoch;
        try
        {
            if(PlaylistHeld(run))return;
            recoveryPending=true;
            // Same recovery schedule and exact selected target as the single
            // wallpaper. Never jump to another screen or create Explorer layers.
            while(run.ScheduleRecovery(PlaylistHeld(run)) is {} delay)
            {
                await Task.Delay(delay);
                if(!PlaylistCurrent(run)||recoveryEpoch!=originalEpoch||session!=null||run.Target!=choice||PlaylistHeld(run))return;
                if(!PlaylistAuthority(run,choice)){InvalidatePlaylist(run);return;}
                if(DisplayToken(choice.Display)!=choice.TargetToken||DesktopWidgetHost.WallpaperLayer(IntPtr.Zero,choice.Display).Parent==IntPtr.Zero)continue;
                if(await ActivatePlaylist(run,choice)||!PlaylistCurrent(run)||run.Target!=choice||!run.TopologyBlocked)return;
            }
            if(ReferenceEquals(rotation,run)&&run.Terminal){rotationTimer?.Stop();requested=null;Status="playlist_topology_recovery_exhausted";}
        }
        catch(Exception ex)when(Expected(ex))
        {if(PlaylistCurrent(run)){run.Terminal=true;rotationTimer?.Stop();requested=null;Status="playlist_topology_recovery_failed";}}
        finally{if(originalEpoch==recoveryEpoch)recoveryPending=false;}
    }
}
