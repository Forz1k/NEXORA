using System.Collections.Immutable;

namespace Nexora.Core;

// Only an owner's explicit session-local selection. Nothing enters layout,
// preferences, logs, network or disk. App identities never enter the view.
internal sealed record StandbyNotificationApp(string Label,string Aumid);
internal readonly record struct StandbyNotificationCount(int Slot,int Count);
internal enum StandbyNotificationAccess { Unavailable, Unspecified, Denied, Allowed }
internal enum StandbyNotificationState { Off, Unavailable, EmptyAllowlist, PermissionRequired, Denied, Waiting, Ready, Error }
internal sealed record StandbyNotificationSnapshot(StandbyNotificationState State,ImmutableArray<StandbyNotificationCount> Counts)
{
    internal static StandbyNotificationSnapshot Empty(StandbyNotificationState state)=>new(state,[]);
}

internal static class StandbyNotificationSelection
{
    internal const int MaximumApps=3,MaximumToasts=512;
    internal static bool ValidId(string? id)=>id is { Length: >=1 and <=128 }&&
        id.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-' or '_' or '!');
    internal static bool ValidIds(ImmutableArray<string> ids)=>!ids.IsDefaultOrEmpty&&ids.Length<=MaximumApps&&
        ids.All(ValidId)&&ids.Distinct(StringComparer.Ordinal).Count()==ids.Length;
    internal static ImmutableArray<StandbyNotificationApp> Parse(string text)
    {
        if(text.Length>600)return [];
        var result=ImmutableArray.CreateBuilder<StandbyNotificationApp>();
        var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var line in text.Split('\n'))
        {
            string item=line.TrimEnd('\r');
            if(item.Length==0)continue;
            int pipe=item.IndexOf('|');
            if(pipe<1||item.IndexOf('|',pipe+1)>=0||result.Count>=MaximumApps)return [];
            string label=item[..pipe],id=item[(pipe+1)..];
            if(label.Length>40||string.IsNullOrWhiteSpace(label)||label.Any(c=>char.IsControl(c)||char.IsSurrogate(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)||
                !ValidId(id)||!ids.Add(id))return [];
            result.Add(new(label,id));
        }
        return result.ToImmutable();
    }
    internal static ImmutableArray<StandbyNotificationCount> Group(ImmutableArray<string> allowed,IEnumerable<string> observed)
    {
        if(!ValidIds(allowed))
            throw new InvalidDataException("Invalid notification selection.");
        var totals=new int[allowed.Length];
        int scanned=0;
        foreach(string identity in observed)
        {
            if(++scanned>MaximumToasts||string.IsNullOrEmpty(identity))throw new InvalidDataException("Notification metadata unavailable.");
            for(int i=0;i<allowed.Length;i++)
                if(string.Equals(allowed[i],identity,StringComparison.Ordinal)){totals[i]++;break;}
        }
        return totals.Select((count,slot)=>new StandbyNotificationCount(slot,count)).Where(x=>x.Count>0).ToImmutableArray();
    }
}

internal interface IStandbyNotificationSource
{
    StandbyNotificationAccess Status();
    Task<StandbyNotificationAccess> RequestAccessFromUiAsync(CancellationToken token);
    Task<ImmutableArray<StandbyNotificationCount>> ReadCountsAsync(ImmutableArray<string> allowlist,CancellationToken token);
}

// One dispatcher-owned session. Explicit request and query never overlap;
// stale completion after hide, revoke, selection change or shutdown is ignored.
internal sealed class StandbyNotificationSession(IStandbyNotificationSource source,Func<long>? monotonic=null)
{
    private ImmutableArray<StandbyNotificationApp> allowed=[];
    private CancellationTokenSource? active;
    private bool permitted,visible,busy;
    private long epoch;
    private readonly Func<long> clock=monotonic??(()=>Environment.TickCount64);
    private long? publishedAt;
    // Leave headroom for the responsive 250 ms live dispatcher cadence.
    internal const int MaximumSnapshotAgeMilliseconds=3500;
    internal bool Permitted=>permitted;
    internal bool Busy=>busy;
    internal StandbyNotificationSnapshot Snapshot{get;private set;}=StandbyNotificationSnapshot.Empty(StandbyNotificationState.Off);
    internal string Label(int slot)=>slot>=0&&slot<allowed.Length?allowed[slot].Label:"";
    internal void Revoke(StandbyNotificationState state=StandbyNotificationState.Off)
    {
        permitted=false;visible=false;allowed=[];Invalidate(state);
    }
    private void Invalidate(StandbyNotificationState state)
    {
        ++epoch;publishedAt=null;Snapshot=StandbyNotificationSnapshot.Empty(state);
        try{active?.Cancel();}catch(AggregateException){/* publication already invalidated */}
    }
    internal void Suspend()
    {
        visible=false;Invalidate(permitted?StandbyNotificationState.Waiting:Snapshot.State);
    }
    internal async Task EnableAsync(string selection,Func<bool> uiCurrent)
    {
        if(busy||!uiCurrent())return;
        Revoke();
        allowed=StandbyNotificationSelection.Parse(selection);
        if(allowed.IsDefaultOrEmpty){Revoke(StandbyNotificationState.EmptyAllowlist);return;}
        var current=epoch;
        busy=true;
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(60));active=cts;
        try
        {
            var status=Access();
            if(status==StandbyNotificationAccess.Unspecified)
                status=await source.RequestAccessFromUiAsync(cts.Token);
            if(current!=epoch)return;
            if(cts.IsCancellationRequested||!uiCurrent()){Revoke();return;}
            if(status==StandbyNotificationAccess.Allowed&&Access()==StandbyNotificationAccess.Allowed)
            {permitted=true;Snapshot=StandbyNotificationSnapshot.Empty(StandbyNotificationState.Waiting);}
            else Revoke(ToState(status==StandbyNotificationAccess.Allowed?Access():status));
        }
        catch(Exception){if(current==epoch)Revoke(StandbyNotificationState.Error);}
        finally{active=null;busy=false;}
    }
    // Called at the live-window tick, independently from the asynchronous poll.
    // Time alone cannot authorize publication; all ordinary gate checks remain.
    internal bool ExpireFreshness()
    {
        if(publishedAt is not long stamp)return false;
        long age=unchecked(clock()-stamp);
        if(age>=0&&age<MaximumSnapshotAgeMilliseconds)return false;
        publishedAt=null;Snapshot=StandbyNotificationSnapshot.Empty(StandbyNotificationState.Waiting);
        return true;
    }
    internal async Task RefreshAsync(Func<bool> currentSurface)
    {
        if(!permitted||allowed.IsDefaultOrEmpty)return;
        if(!currentSurface()){Suspend();return;}
        visible=true;
        var access=Access();
        if(access!=StandbyNotificationAccess.Allowed){Revoke(ToState(access));return;}
        ExpireFreshness();
        if(busy)return;
        long current=epoch;
        var ids=allowed.Select(x=>x.Aumid).ToImmutableArray();
        busy=true;
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(4));active=cts;
        try
        {
            // Keep only a still-fresh result from this exact permitted
            // selection/surface generation, after the independent status check.
            var results=await source.ReadCountsAsync(ids,cts.Token);
            if(current!=epoch)return;
            if(cts.IsCancellationRequested||!visible||!currentSurface()){Suspend();return;}
            access=Access();
            if(access!=StandbyNotificationAccess.Allowed){Revoke(ToState(access));return;}
            if(results.IsDefault||results.Length>ids.Length||results.Any(x=>x.Slot<0||x.Slot>=ids.Length||x.Count is <1 or >StandbyNotificationSelection.MaximumToasts)||
                results.Select(x=>x.Slot).Distinct().Count()!=results.Length||results.Sum(x=>x.Count)>StandbyNotificationSelection.MaximumToasts)
            {Revoke(StandbyNotificationState.Error);return;}
            publishedAt=clock();Snapshot=new(StandbyNotificationState.Ready,results);
        }
        catch(Exception){if(current==epoch)Revoke(StandbyNotificationState.Error);}
        finally{active=null;busy=false;}
    }
    private StandbyNotificationAccess Access()
    {
        try{return source.Status();}catch{return StandbyNotificationAccess.Unavailable;}
    }
    private static StandbyNotificationState ToState(StandbyNotificationAccess access)=>access switch {
        StandbyNotificationAccess.Unavailable=>StandbyNotificationState.Unavailable,
        StandbyNotificationAccess.Unspecified=>StandbyNotificationState.PermissionRequired,
        StandbyNotificationAccess.Denied=>StandbyNotificationState.Denied,
        _=>StandbyNotificationState.Error};
}
