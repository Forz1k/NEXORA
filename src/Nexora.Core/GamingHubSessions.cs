using System.Diagnostics;
using System.Text.Json;

namespace Nexora.Core;

internal enum HubEnd { NoLongerRunning=1, GenerationChanged, ObservationStopped }
internal sealed record HubRecord(Guid Id,string Game,DateTimeOffset StartUtc,int ElapsedSeconds,int ForegroundSeconds,HubEnd End);
internal sealed record HubLive(Guid Id,string Game,GameProcessGeneration Generation,GameFocusState Focus,string? MatchedExecutable,int ElapsedSeconds,int ForegroundSeconds,DateTimeOffset LastConfirmedUtc,long LastConfirmedTick)
{ internal DateTimeOffset StartUtc {get;init;} internal Guid RecoveryGrant {get;init;} }
internal sealed record HubUpdate(HubLive[] Live, HubRecord[] Ended);

// Session observations are independent of whether NEXORA currently owns a Boost hold.
// Wall time is display metadata. Durations use one monotonic clock, never wall-clock differences.
internal sealed class GamingHubSessions
{
    private sealed class Slot
    {
        internal GameProcessGeneration Confirming, Active;
        internal Guid Id,Grant,Scope;
        internal string Name="";
        internal string? Matched;
        internal DateTimeOffset PendingUtc, Start, LastConfirmedUtc;
        internal long PendingTick, StartTick, LastVerified, FocusTicks;
        internal bool Absent, PreviousObserved;
        internal GameFocusState Focus;
    }
    private readonly Dictionary<string,Slot> slots=new(StringComparer.OrdinalIgnoreCase);
    private readonly List<GameScopeReceipt> endedScopes=[];
    internal GameScopeReceipt[] TakeEndedScopes(){var items=endedScopes.ToArray();endedScopes.Clear();return items;}
    internal static bool IsSupported(GameProfile p)=>!p.ExcludedFromDetection && !p.Paths().Any(GamingExecutableCatalog.IsInfrastructure);
    private static int Seconds(long a,long b)=>(int)Math.Clamp(Stopwatch.GetElapsedTime(a,b).TotalSeconds,0,31_536_000);
    internal HubUpdate Advance(IReadOnlyList<GameProfileObservation> batch,bool consecutive,DateTimeOffset utc,long tick)
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var live=new List<HubLive>(); var ended=new List<HubRecord>();
        foreach(var sample in batch.Take(GameLibraryData.Limit))
        {
            var p=sample.Profile;
            if(!p.RecordSessions || !IsSupported(p) || !seen.Add(p.Executable))continue;
            if(!slots.TryGetValue(p.Executable,out var s))slots.Add(p.Executable,s=new());
            if(s.Scope!=p.ComparisonScope)s.Scope=Guid.Empty;
            if(!consecutive){s.Confirming=default;s.Absent=false;s.PreviousObserved=false;}
            if(sample.Presence==GamePresence.Running && sample.Generation.IsVerified && !sample.HubAmbiguous)
            {
                s.Absent=false;
                if(s.Active!=sample.Generation)
                {
                    if(s.Confirming==sample.Generation)
                    {
                        End(s,HubEnd.GenerationChanged,ended);
                        s.Active=sample.Generation;s.Id=Guid.NewGuid();s.Name=p.Name;s.Scope=p.ComparisonScope;
                        s.Start=s.PendingUtc;s.StartTick=s.PendingTick;s.FocusTicks=0;
                        s.Confirming=default;s.PreviousObserved=false;
                    }
                    else
                    {
                        s.Confirming=sample.Generation;s.PendingUtc=utc;s.PendingTick=tick;
                        s.PreviousObserved=false;s.Focus=GameFocusState.Unknown;
                        if(s.Active.IsVerified)live.Add(Snapshot(s));continue;
                    }
                }
                else s.Confirming=default;
                if(s.PreviousObserved && s.Focus==GameFocusState.Foreground && sample.Focus==s.Focus &&
                    tick>=s.LastVerified && Stopwatch.GetElapsedTime(s.LastVerified,tick)<=TimeSpan.FromSeconds(9))
                    s.FocusTicks+=tick-s.LastVerified;
                if(s.Scope!=p.ComparisonScope||!string.Equals(sample.MatchedExecutable,p.Executable,StringComparison.OrdinalIgnoreCase))s.Scope=Guid.Empty;
                s.Grant=p.RecoveryGrant;s.Matched=sample.MatchedExecutable;s.Focus=sample.Focus;s.LastConfirmedUtc=utc;s.LastVerified=tick;s.PreviousObserved=true;
            }
            else
            {
                s.Confirming=default;s.Focus=GameFocusState.Unknown;s.PreviousObserved=false;
                if(s.Absent && sample.Presence==GamePresence.NotRunning)End(s,HubEnd.NoLongerRunning,ended);
                s.Absent=sample.Presence==GamePresence.NotRunning;
            }
            if(s.Active.IsVerified)live.Add(Snapshot(s));
        }
        // Revocation or deletion ends collection immediately; no last-minute history write.
        foreach(var key in slots.Keys.Where(k=>!seen.Contains(k)).ToArray())slots.Remove(key);
        return new(live.ToArray(),ended.ToArray());
    }
    internal HashSet<Guid> Retain(IEnumerable<GameProfile> armed)
    {
        var allowed=armed.Where(p=>p.RecordSessions && IsSupported(p)).ToDictionary(p=>p.Executable,StringComparer.OrdinalIgnoreCase);
        foreach(var (key,s) in slots.ToArray())
            if(!allowed.TryGetValue(key,out var p) || (s.Matched is {} image && !p.Paths().Contains(image,StringComparer.OrdinalIgnoreCase)))
                slots.Remove(key);
            else if(s.Scope!=p.ComparisonScope)s.Scope=Guid.Empty;
        return slots.Values.Where(s=>s.Active.IsVerified).Select(s=>s.Id).ToHashSet();
    }
    internal HubRecord[] Stop()
    {
        var ended=new List<HubRecord>();foreach(var s in slots.Values)End(s,HubEnd.ObservationStopped,ended);
        slots.Clear();return ended.ToArray();
    }
    private static HubLive Snapshot(Slot s)=>new(s.Id,s.Name,s.Active,s.Focus,s.PreviousObserved?s.Matched:null,Seconds(s.StartTick,s.LastVerified),Seconds(0,s.FocusTicks),s.LastConfirmedUtc,s.LastVerified){StartUtc=s.Start,RecoveryGrant=s.Grant};
    private void End(Slot s,HubEnd why,List<HubRecord> ended)
    {
        if(!s.Active.IsVerified)return;
        var v=Snapshot(s);ended.Add(new(v.Id,v.Game,s.Start,v.ElapsedSeconds,v.ForegroundSeconds,why));
        if(s.Scope!=Guid.Empty && why==HubEnd.NoLongerRunning){endedScopes.Add(new(s.Id,s.Scope));
            if(endedScopes.Count>GameLibraryData.HistoryLimit)endedScopes.RemoveAt(0);}
        s.Active=default;
    }
}

public sealed partial class GameLibraryStore
{
    // Bounded sidecar: an older Studio can save a v1 Boost history without erasing Hub records.
    private sealed record HubHistory(int Schema,HubRecord[] Entries);
    internal HubRecord[] LoadHubHistory()
    {
        var file=Path.Combine(Path.GetDirectoryName(path)!,"gaming-hub-history-v1.json");
        WallpaperLibrary.RequireLocal(file,false);
        try {
            using var f=File.OpenRead(file);
            if(f.Length is <=0 or > FileLimit)throw new InvalidDataException("Hub history size");
            var h=JsonSerializer.Deserialize<HubHistory>(f,ReadJournal);
            if(h is not {Schema:1} || !ValidHub(h.Entries))throw new InvalidDataException("Hub history format");
            return h.Entries;
        }catch(FileNotFoundException){return [];}catch(DirectoryNotFoundException){return [];}
    }
    private static bool ValidHub(HubRecord[]? rows)=>rows!=null && rows.Length<=GameLibraryData.HistoryLimit &&
        rows.All(r=>r!=null && r.Id!=Guid.Empty && Valid(r.Game,120) && r.StartUtc!=default &&
        r.ElapsedSeconds is >=0 and <=31_536_000 && r.ForegroundSeconds>=0 && r.ForegroundSeconds<=r.ElapsedSeconds &&
        Enum.IsDefined(r.End)) && rows.Select(r=>r.Id).Distinct().Count()==rows.Length;
    internal void SaveHubHistory(HubRecord[] rows)
    {
        if(!ValidHub(rows))throw new InvalidDataException("Hub history values");
        WriteAtomic(Path.Combine(Path.GetDirectoryName(path)!,"gaming-hub-history-v1.json"),
            JsonSerializer.SerializeToUtf8Bytes(new HubHistory(1,rows)));
    }
}
