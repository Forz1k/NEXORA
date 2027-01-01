using System.Text.Json;

namespace Nexora.Core;

// A grant is a local random profile revision, never a PID, process path, or right to restart anything.
// Only metadata up to a verified endpoint is journaled. No source frames or sensors are stored here.
internal sealed record HubEndpoint(Guid Grant,HubRecord Last);
public sealed partial class GameLibraryStore
{
    private sealed record EndpointFile(int Schema,HubEndpoint[] Entries);
    private string EndpointPath=>Path.Combine(Path.GetDirectoryName(path)!,"gaming-hub-interrupted-v1.json");
    private static bool ValidEndpoints(HubEndpoint[]? rows)=>rows!=null && rows.Length<=GameLibraryData.Limit &&
        rows.All(x=>x!=null && x.Grant!=Guid.Empty && x.Last?.End==HubEnd.ObservationStopped) &&
        rows.Select(x=>x.Grant).Distinct().Count()==rows.Length && ValidHub(rows.Select(x=>x.Last).ToArray());
    internal HubEndpoint[] LoadEndpoints()
    {
        var file=EndpointPath;WallpaperLibrary.RequireLocal(file,false);
        try{
            using var f=File.OpenRead(file);if(f.Length is <=0 or >FileLimit)throw new InvalidDataException("checkpoint size");
            var d=JsonSerializer.Deserialize<EndpointFile>(f,ReadJournal);
            return d is {Schema:1} && ValidEndpoints(d.Entries)?d.Entries:throw new InvalidDataException("checkpoint format");
        }catch(FileNotFoundException){return [];}catch(DirectoryNotFoundException){return [];}
    }
    internal void ReplaceEndpoints(HubEndpoint[] expected,HubEndpoint[] next)
    {
        if(!ValidEndpoints(next))throw new InvalidDataException("checkpoint values");
        if(!LoadEndpoints().SequenceEqual(expected))throw new IOException("checkpoint changed");
        if(!next.SequenceEqual(expected))WriteAtomic(EndpointPath,JsonSerializer.SerializeToUtf8Bytes(new EndpointFile(1,next)));
    }
    // Main product owns its existing single-instance mutex. The journal's expected value is
    // also checked before replace to reject unexpected edits; a corrupt file is never overwritten.
    internal (HubRecord[] History,int Added) RecoverEndpoints(GameProfile[] profiles)
    {
        var journal=LoadEndpoints();var old=LoadHubHistory();if(journal.Length==0)return(old,0);
        var allowed=profiles.Where(x=>x.RecordSessions && x.RecoveryGrant!=Guid.Empty && GamingHubSessions.IsSupported(x))
            .GroupBy(x=>x.RecoveryGrant).Where(group=>group.Count()==1).Select(g=>g.Key).ToHashSet();
        var ids=old.Select(r=>r.Id).ToHashSet();
        var append=journal.Where(x=>allowed.Contains(x.Grant)&&ids.Add(x.Last.Id))
            .Select(x=>x.Last).OrderByDescending(x=>x.StartUtc).ToArray();
        // Keep the stored complete row if a crash happened between history commit and journal ack.
        var next=append.Concat(old).Take(GameLibraryData.HistoryLimit).ToArray();
        if(append.Length!=0){if(!LoadHubHistory().SequenceEqual(old))throw new IOException("history changed");SaveHubHistory(next);}
        ReplaceEndpoints(journal,[]);return(next,append.Length);
    }
}

// One writer and one replaceable pending batch, not one task/file write per hardware sample.
// A failed write is reported, not retried until the next eligible tick or explicit user action.
internal sealed class HubEndpointWorker(GameLibraryStore store)
{
    private readonly object gate=new(),disk=new();
    private HubEndpoint[] committed=[],requested=[];
    private bool running;
    internal bool Failed { get { lock(gate)return failure; } } private bool failure;
    internal void Queue(HubEndpoint[] latest)
    {
        lock(gate){
            requested=latest;if(running)return;running=true;
        }
        _=Task.Run(Pump);
    }
    private void Pump()
    {
        while(true){
            lock(disk){
                HubEndpoint[] target;lock(gate)target=requested;
                try {store.ReplaceEndpoints(committed,target);committed=target;lock(gate)failure=false;}
                catch(Exception e) when(Expected(e)){lock(gate){failure=true;running=false;}return;}
                lock(gate){if(ReferenceEquals(requested,target)){running=false;return;}}
            }
        }
    }
    internal bool Flush(HubEndpoint[] latest)
    {
        // Rare user revoke/clear. Serialize against any in-flight anonymous batch and
        // install only the latest authorised endpoint set before reporting success.
        lock(disk){
            lock(gate)requested=latest;
            try{store.ReplaceEndpoints(committed,latest);committed=latest;lock(gate)failure=false;return true;}
            catch(Exception e) when(Expected(e)){lock(gate)failure=true;return false;}
        }
    }
    private static bool Expected(Exception e)=>e is IOException or UnauthorizedAccessException or InvalidDataException or
        JsonException or NotSupportedException or System.Security.SecurityException or ArgumentException or InvalidOperationException;
}
