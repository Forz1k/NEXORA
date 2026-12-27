namespace Nexora.Core;

// One run of an approved immutable snapshot. The application owns the one
// renderer/session, and may enter the next selection only after retirement.
// This controller never reads a file, opens a desktop or creates a timer.
internal sealed class DesktopWallpaperRotation
{
    private readonly Dictionary<string,DesktopWallpaperSelection> entries;
    private readonly WallpaperPlaylistOrder order;
    private readonly WallpaperPlaylistClock clock;
    private readonly HashSet<string> rejected=new(StringComparer.Ordinal);
    private string? cursor,presented;
    private bool armed,observedHold;
    private int recoveryAttempts;
    internal readonly DesktopWallpaperPlaylist Playlist;
    internal readonly string Identity;
    internal DesktopWallpaperSelection? Target {get;private set;}
    internal bool Busy,TopologyBlocked,Terminal;
    internal int Boundary {get;private set;}
    internal int Rejected => rejected.Count;
    internal bool Exhausted => rejected.Count==entries.Count;
    internal bool CanRotate => entries.Count-rejected.Count>1;

    internal DesktopWallpaperRotation(DesktopWallpaperPlaylist playlist,string identity,Random? random=null)
    {
        if(!playlist.Valid||identity is not {Length:64}||!identity.All(char.IsAsciiHexDigit))throw new InvalidDataException("Invalid rotation snapshot.");
        Playlist=playlist;Identity=identity;
        entries=playlist.Entries.ToDictionary(Key,StringComparer.Ordinal);
        order=new(entries.Keys,playlist.Shuffle,random);clock=new(playlist.Seconds);
    }
    internal bool Matches(DesktopWallpaperConfiguration configured)=>configured.Playlist!=null&&configured.Identity==Identity;
    internal bool MatchesTarget(DesktopWallpaperSelection choice,string? observedToken)=>Target==choice&&observedToken==choice.TargetToken;
    // A one-shot configuration cannot adopt an opening/established session
    // whose authority came from a now-invalidated playlist snapshot, even
    // when the next selected media/options happen to be byte-identical.
    internal static bool MayReuseSingle(DesktopWallpaperSelection running,bool playlistSession,bool leavingRotation,DesktopWallpaperSelection next)=>
        !playlistSession&&!leavingRotation&&running==next;
    internal bool RequireRetirement(bool confirmed)
    {
        if(!confirmed)Terminal=true;
        return !Terminal;
    }
    private static string Key(DesktopWallpaperSelection item)=>$"{(int)item.SourceKind}:{item.VideoHash}";
    internal bool SelectNext()
    {
        if(Terminal||Exhausted)return false;
        string? next=order.Next(cursor,rejected,false).FirstOrDefault();
        // If only one source remains, retain it rather than repeatedly
        // destroying/reopening the same healthy decoder. After a reject,
        // order may legitimately select the last previously good source.
        if(next is null&&Target is null&&cursor!=null&&!rejected.Contains(cursor))next=cursor;
        if(next is null)return false;
        cursor=next;Target=entries[next];presented=null;armed=false;TopologyBlocked=false;recoveryAttempts=0;
        return true;
    }
    internal TimeSpan? ScheduleRecovery(bool held)
    {
        if(Terminal||!TopologyBlocked||held)return null;
        var delay=DesktopWidgetRecovery.NextDelay(recoveryAttempts);
        if(delay!=null)recoveryAttempts++;
        else Terminal=true;
        return delay;
    }
    internal void Reject(DesktopWallpaperSelection selection)
    {
        if(Target!=selection)return;
        rejected.Add(Key(selection));Target=null;presented=null;armed=false;TopologyBlocked=false;
        if(Exhausted)Terminal=true;
    }
    internal void Park(long now) {clock.RebaseSuspension(now,true);}
    internal void CrossHoldBoundary(long now){Boundary++;Park(now);}
    internal void ObserveHold(long now,bool held)
    {
        if(observedHold!=held){observedHold=held;CrossHoldBoundary(now);}
        else if(held)Park(now);
    }
    internal bool Observe(long now,bool held,bool visible,DesktopWallpaperSelection? actual)
    {
        if(Terminal||Target is null||actual!=Target||held||!visible)
        {Park(now);return false;}
        recoveryAttempts=0; // only an exact fresh visible source renews the recovery budget
        var key=Key(Target);
        if(presented!=key||!armed){presented=key;armed=true;clock.Reset(now,false);return false;}
        // Consume a due event only while a matching actual fresh surface is
        // visible. The same target on resume retains its remaining interval.
        if(!CanRotate){Park(now);return false;}
        if(!clock.Advance(now,false))return false;
        armed=false;return true;
    }
}
