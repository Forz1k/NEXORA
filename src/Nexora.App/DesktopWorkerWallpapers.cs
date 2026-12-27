using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

// The legacy worker stays a single renderer/playlist unless the user
// explicitly saves schema4. This coordinator owns either one legacy worker
// or two bounded target workers; no mode overlaps during replacement.
internal sealed class DesktopWorkerWallpapers(string profileRoot,bool onlySyntheticSecondary):IAsyncDisposable
{
    private readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
    private readonly DesktopWallpaperSelectionStore store=new(profileRoot);
    private DesktopWorkerWallpaper? single;
    private DesktopWorkerWallpaper[] pair=[];
    private bool held,disposed,poisoned,reloadPending;
    private Task? retirement;
    internal int PairedTargets=>pair.Length;
    internal bool AnyAttached=>single?.IsAttached==true||pair.Any(x=>x.IsAttached);
    internal bool HasConfiguration=>!disposed&&!poisoned&&(single?.HasConfiguration==true||pair.Any(x=>x.HasConfiguration));

    internal async Task<bool> ApplyConfiguredAsync()
    {
        dispatcher.VerifyAccess();
        if(disposed||poisoned||reloadPending)return false;
        reloadPending=true;
        try{return await ApplyCore()&&!disposed;}
        finally{reloadPending=false;}
    }
    private async Task<bool> ApplyCore()
    {
        if(onlySyntheticSecondary)
        {
            single??=NewSingle();
            return await single.ApplyConfiguredAsync();
        }
        DesktopWallpaperConfiguration configured;
        try{configured=store.LoadConfiguration();}
        catch(Exception ex)when(DesktopWorkerWallpaper.Expected(ex))
        {
            // Preserve the established single-mode malformed/absent config
            // behavior. A former pair must be explicitly retired.
            if(pair.Length==0){single??=NewSingle();return await single.ApplyConfiguredAsync();}
            await RetirePrevious();return false;
        }
        if(configured.Pair is not {} snapshot)
        {
            if(pair.Length!=0&&!await RetirePrevious())return false;
            if(disposed||poisoned)return false;
            single??=NewSingle();
            return await single.ApplyConfiguredAsync();
        }
        // Explicit reload is a new bounded generation. Old single, playlist
        // or pair must retire before even creating a new decoder/window.
        if(!await RetirePrevious()||disposed||poisoned)return false;
        var scope=new DesktopWallpaperPairScope(store,snapshot,configured.Identity);
        if(!scope.Authority())return false;
        pair=scope.Targets.Select(x=>new DesktopWorkerWallpaper(profileRoot,pairTarget:x)).ToArray();
        try
        {
            foreach(var target in pair){target.SetPaused(held);target.ConfigurePair();}
        }
        catch(Exception ex)when(DesktopWorkerWallpaper.Expected(ex))
        {scope.Invalidate();await RetirePrevious();return false;}
        // Native channel acknowledges only a valid configuration. Actual
        // two-window attachment/first frames occur independently later.
        return false;
    }

    private DesktopWorkerWallpaper NewSingle()
    {
        var worker=new DesktopWorkerWallpaper(profileRoot,onlySyntheticSecondary);
        worker.SetPaused(held);return worker;
    }
    private async Task<bool> RetirePrevious()
    {
        var previous=single is {} current?new[]{current}:pair;
        single=null;pair=[];
        var ownedRetirement=Task.WhenAll(previous.Select(x=>x.RetireForModeSwitchAsync().AsTask()));
        retirement=ownedRetirement;
        try{await ownedRetirement;return true;}
        catch(Exception ex)when(DesktopWorkerWallpaper.Expected(ex)||ex is TimeoutException)
        {poisoned=true;return false;}
        finally{if(ReferenceEquals(retirement,ownedRetirement))retirement=null;}
    }
    internal void SetPaused(bool value)
    {dispatcher.VerifyAccess();held=value;single?.SetPaused(value);ForEachPair(x=>x.SetPaused(value));}
    internal void RefreshTopology()
    {dispatcher.VerifyAccess();single?.RefreshTopology();ForEachPair(x=>x.RefreshTopology());}
    private void ForEachPair(Action<DesktopWorkerWallpaper> update)
    {
        Exception? first=null;
        foreach(var target in pair)
            try{update(target);}
            catch(Exception ex)when(DesktopWorkerWallpaper.Expected(ex)){first??=ex;}
        if(first!=null)throw new InvalidOperationException("Paired wallpaper lifecycle failed.",first);
    }
    public async ValueTask DisposeAsync()
    {
        dispatcher.VerifyAccess();
        if(disposed)return;disposed=true;
        // The private channel serializes reload and STOP. Defensively drain
        // any already started retirement before a future caller could
        // acknowledge disposal; the pending reload cannot create a new mode.
        if(retirement is {} pending)await pending;
        var previous=single is {} current?new[]{current}:pair;
        single=null;pair=[];
        // Preserve the existing single/V19 stop deadline and semantics.
        await Task.WhenAll(previous.Select(x=>x.DisposeAsync().AsTask()));
        if(poisoned)throw new InvalidOperationException("Prior wallpaper mode teardown was not confirmed.");
    }
}
