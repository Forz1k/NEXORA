using System;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

internal sealed partial class DesktopWorkerWallpaper
{
    // Same exact selected display, parent HWND, scope, topology, single session
    // and owned child as MP4. Only the media rendering branch differs.
    private async Task<bool> StartGifAsync(Session s,HwndSource surface,GifPreviewSource bytes)
    {
        var gif=s.Gif=new DesktopGifPlayback(bytes,s.Choice,pairTarget!=null?DesktopWallpaperPair.GifBytesPerTarget:96_000_000);
        surface.RootVisual=gif.Surface;
        s.Opened=true; // owned placement established; not yet visible/decoded
        gif.FreshFrame+=()=>
        {
            if(s!=session||s.Held)return;
            try
            {
                ApplyHold(s);
                if(s!=session||s.Held||!PlaylistMayPresent(s)||!PairMayPresent(s))return;
                if(!InputDesktopIsDefault()||DisplayToken(s.Choice.Display)!=s.Choice.TargetToken||
                    !VerifyPlacement(s)||!SetWindowPos(surface.Handle,IntPtr.Zero,0,0,0,0,0x0057))
                {Stop("attachment_lost");ArmRecovery();return;}
                decoderFailure=false;
                s.GifPresented=true;
                s.GifDeadline=0;
                Status="playing_gif";PairFrameConfirmed();
                s.Ready.TrySetResult(true);
            }
            catch(Exception ex) when(Expected(ex)){Stop("attachment_failed");}
        };
        gif.Failed+=()=>
        {
            if(s!=session)return;
            requested=null; // no implicit decoder retry or fallback
            Stop("gif_decoder_failed");
        };
        s.Watch=new DispatcherTimer(DispatcherPriority.Background,dispatcher){Interval=TimeSpan.FromSeconds(1)};
        s.Watch.Tick+=(_,_) =>
        {
            if(s!=session)return;
            try
            {
                // Existing low-cadence safety observation remains necessary
                // even while hidden. No GIF frame timer or decoder retry on hold.
                if(!CanKeep(s)){Stop("display_or_layer_changed");ArmRecovery();return;}
                ApplyHold(s);
                if(s!=session)return;
                if(s.Held && gif.DecoderReleased)Status="paused_gif_frames_released";
                if(!s.Held && s.GifDeadline!=0 && Environment.TickCount64>=s.GifDeadline)
                {requested=null;Stop("gif_decoder_timeout");}
            }
            catch(Exception ex) when(Expected(ex)){Stop("desktop_unavailable");}
        };
        s.Watch.Start();
        ApplyHold(s);
        if(s!=session)return false;
        if(!s.Held)
        {
            Status="starting_gif_decoder";
            s.GifDeadline=Environment.TickCount64+15000;
            gif.SetHeld(false);
        }
        // If a hold is already active ApplyGifHold completes the configured
        // hidden surface receipt without claiming a decoder/frame succeeded.
        return await s.Ready.Task;
    }

    private void ApplyGifHold(Session s,DesktopGifPlayback gif,bool held)
    {
        if(held)
        {
            if(s.Surface is not {IsDisposed:false} own ||
                !SetWindowPos(own.Handle,IntPtr.Zero,0,0,0,0,0x0097)||IsWindowVisible(own.Handle))
            {Stop("hold_hide_failed");return;}
            gif.SetHeld(true);
            s.GifDeadline=0;
            Status=gif.DecoderReleased?"paused_gif_frames_released":"paused_gif_decoder_release_pending";
            s.Ready.TrySetResult(true); // configured and hidden, not visual playback
        }
        else
        {
            // Keep the child hidden until this exact new decoder generation
            // commits a fresh frame and revalidates the desktop placement.
            Status="resuming_gif";
            s.GifDeadline=Environment.TickCount64+15000;
            gif.SetHeld(false);
        }
    }
}
