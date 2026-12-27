namespace Nexora.Core;

// Per-target recovery only; a lost monitor does not replace its identity or
// consume its sibling's retry budget. All terminal failures require reload.
internal sealed class DesktopWallpaperPairRecovery
{
    private int attempts;
    private long? due;
    internal bool TopologyBlocked {get;private set;}
    internal bool Terminal {get;private set;}
    internal static bool ShouldHold(bool global,bool targetAvailable,bool covered)=>global||targetAvailable&&covered;
    internal bool TryBegin(long now,bool held)
    {
        if(Terminal||held)return false;
        if(!TopologyBlocked)return true;
        if(due is null)
        {
            if(DesktopWidgetRecovery.NextDelay(attempts++) is not {} delay){Terminal=true;return false;}
            due=checked(now+(long)delay.TotalMilliseconds);
            return false;
        }
        if(now<due)return false;
        due=null;
        return true;
    }
    internal void LostTopology(){if(!Terminal)TopologyBlocked=true;}
    internal void ConfirmedFrame(){if(!Terminal){TopologyBlocked=false;due=null;attempts=0;}}
    internal void Fail(){Terminal=true;due=null;}
}
