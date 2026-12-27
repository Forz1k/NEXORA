using System;
using System.Collections.Generic;
using System.Linq;
using Nexora.Core;
using Forms=System.Windows.Forms;

namespace Nexora.App;

// One immutable opt-in and one closed registry of exact children in this
// worker process. No discovery/adoption of any other application window.
internal sealed class DesktopWallpaperPairScope
{
    private readonly DesktopWallpaperSelectionStore store;
    private readonly DesktopWallpaperPair snapshot;
    private readonly string identity;
    private readonly WallpaperSessions<Target> reservations=new();
    private bool invalid;
    internal Target[] Targets=>snapshot.Entries.Select(x=>reservations.Get(x.Display)!).ToArray();
    internal IReadOnlySet<IntPtr> Registered=>Targets.Select(x=>x.Handle).Where(x=>x!=IntPtr.Zero).ToHashSet();
    internal DesktopWallpaperPairScope(DesktopWallpaperSelectionStore store,DesktopWallpaperPair pair,string identity)
    {
        if(!pair.Valid||identity.Length!=64)throw new System.IO.InvalidDataException("Invalid pair scope.");
        this.store=store;snapshot=pair;this.identity=identity;
        foreach(var choice in pair.Entries)
            if(!reservations.TryAdd(choice.Display,new Target(this,choice)))throw new System.IO.InvalidDataException("Duplicate pair reservation.");
    }
    internal bool Authority()
    {
        if(invalid)return false;
        try{if(snapshot.Matches(store.LoadConfiguration(),identity))return true;}
        catch(Exception ex)when(DesktopWorkerWallpaper.Expected(ex)){}
        invalid=true;return false;
    }
    internal void Invalidate()=>invalid=true;
    internal bool Available(Target target)
    {
        try
        {
            if(!snapshot.MatchesTarget(target.Choice,DesktopWorkerWallpaper.DisplayToken(target.Choice.Display)))return false;
            var screens=Forms.Screen.AllScreens;
            var own=screens.SingleOrDefault(x=>x.DeviceName==target.Choice.Display);
            if(own is null||own.Bounds.Width<=0||own.Bounds.Height<=0)return false;
            // Do not require the other target to remain connected. Never put
            // two surfaces on a cloned/overlapping monitor arrangement.
            var other=Targets.Single(x=>!ReferenceEquals(x,target)).Choice.Display;
            var sibling=screens.SingleOrDefault(x=>x.DeviceName==other);
            return sibling is null||!own.Bounds.IntersectsWith(sibling.Bounds);
        }
        catch(Exception ex)when(DesktopWorkerWallpaper.Expected(ex)){return false;}
    }
    internal sealed class Target(DesktopWallpaperPairScope scope,DesktopWallpaperSelection choice)
    {
        internal DesktopWallpaperPairScope Scope=>scope;
        internal DesktopWallpaperSelection Choice=>choice;
        internal IntPtr Handle {get;private set;}
        internal bool Available()=>scope.Available(this);
        internal bool Register(IntPtr own)
        {
            if(scope.invalid||!scope.reservations.IsCurrent(choice.Display,this)||own==IntPtr.Zero||
                Handle!=IntPtr.Zero||scope.Registered.Contains(own)||
                DesktopWallpaperLayer.GetWindowThreadProcessId(own,out uint owner)==0||owner!=(uint)Environment.ProcessId)return false;
            Handle=own;return true;
        }
        // The caller must first hide, dispose and verify that the exact HWND
        // is gone. An unconfirmed retirement poisons the entire registry.
        internal bool Retire(IntPtr own,bool destroyed)
        {
            if(own!=IntPtr.Zero&&DesktopWallpaperLayer.GetWindowThreadProcessId(own,out _)!=0)destroyed=false;
            if(Handle==IntPtr.Zero){if(!destroyed)scope.Invalidate();return destroyed;}
            if(own!=Handle||!destroyed){scope.Invalidate();return false;}
            Handle=IntPtr.Zero;return true;
        }
    }
}
