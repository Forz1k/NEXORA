using System.Text.Json;

namespace Nexora.Core;

// Only completed metadata, no executable, pid, raw frames, hardware rows or environment.
// Studio is the only writer of canonical history. The guard serializes its durable append/ack
// and worker receipt publications; the longer producer lease fences duplicate observers.
internal sealed record WorkerHubReceipt(Guid Grant, HubRecord Row);
internal sealed record WorkerHubImport(HubRecord[] Rows,int Added,int Revoked,int AgedOut);
public sealed partial class GameLibraryStore
{
    private sealed record WorkerInbox(int Schema,WorkerHubReceipt[] Items,int AgedOut);
    private string WorkerFile(string name)=>Path.Combine(Path.GetDirectoryName(path)!,name);
    private string WorkerInboxPath=>WorkerFile("gaming-hub-worker-receipts-v1.json");
    private FileStream LockWorker(string name)
    {
        string filename=WorkerFile(name);WallpaperLibrary.RequireLocal(filename,false);
        var f=new FileStream(filename,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if(f.Length!=0){f.Dispose();throw new InvalidDataException("Invalid worker fence");}return f;
    }
    internal IDisposable OpenWorkerProducer()=>LockWorker("gaming-hub-worker-owner-v1.lock");
    internal static bool WorkerProfile(GameProfile p)=>p.RecordSessions&&p.WorkerGrant!=Guid.Empty&&GamingHubSessions.IsSupported(p);
    private WorkerInbox ReadWorker()
    {
        string file=WorkerInboxPath;WallpaperLibrary.RequireLocal(file,false);
        try{
            using var f=File.OpenRead(file);
            if(f.Length is <=0 or > FileLimit)throw new InvalidDataException("Worker receipt size");
            var q=JsonSerializer.Deserialize<WorkerInbox>(f,ReadJournal);
            if(q is not {Schema:1,Items:not null} || q.AgedOut<0||q.Items.Any(x=>x is null||x.Grant==Guid.Empty||x.Row==null)||
                 !ValidHub(q.Items.Select(x=>x.Row).ToArray()))throw new InvalidDataException("Worker receipt schema");
            return q;
        }catch(FileNotFoundException){return new(1,[],0);}catch(DirectoryNotFoundException){return new(1,[],0);}
    }
    private void SaveWorker(WorkerHubReceipt[] values,int agedOut)=>WriteAtomic(WorkerInboxPath,JsonSerializer.SerializeToUtf8Bytes(new WorkerInbox(1,values,agedOut)));
    internal void AppendWorker(WorkerHubReceipt[] added)
    {
        if(added.Length==0)return;
        if(!ValidHub(added.Select(x=>x.Row).ToArray())||added.Any(x=>x.Grant==Guid.Empty))throw new InvalidDataException("Invalid receipts");
        using var guard=LockWorker("gaming-hub-worker-transaction-v1.lock");
        var before=ReadWorker();var allowed=(Load()?.Games??[]).Where(WorkerProfile).Select(p=>p.WorkerGrant).ToHashSet();
        var next=before.Items.Where(x=>allowed.Contains(x.Grant)).ToList();
        foreach(var x in added.Where(x=>allowed.Contains(x.Grant))){
            var prior=next.Find(r=>r.Row.Id==x.Row.Id);
            if(prior!=null){if(prior!=x)throw new InvalidDataException("Conflicting receipt");continue;}

            next.Add(x);
        }
        var ordered=next.OrderByDescending(x=>x.Row.StartUtc).ThenBy(x=>x.Row.Id).ToArray();
        int dropped=Math.Max(0,ordered.Length-GameLibraryData.HistoryLimit);
        if(!before.Items.SequenceEqual(ordered))SaveWorker(ordered.Take(GameLibraryData.HistoryLimit).ToArray(),(int)Math.Min(int.MaxValue,(long)before.AgedOut+dropped));
    }
    internal WorkerHubImport ImportWorker()
    {
        var current=LoadHubHistory(); // An unreadable canonical store is not empty.
        string file=WorkerInboxPath;WallpaperLibrary.RequireLocal(file,false);
        if(!File.Exists(file))return new(current,0,0,0);
        using var guard=LockWorker("gaming-hub-worker-transaction-v1.lock");
        var inbox=ReadWorker();var q=inbox.Items;if(q.Length==0&&inbox.AgedOut==0)return new(current,0,0,0);
        var allowed=(Load()?.Games??[]).Where(WorkerProfile).Select(p=>p.WorkerGrant).ToHashSet();
        current=LoadHubHistory();var ids=current.ToDictionary(x=>x.Id);
        if(q.Any(r=>ids.TryGetValue(r.Row.Id,out var prior)&&prior!=r.Row))throw new InvalidDataException("Cannot merge different sessions");
        var accepted=q.Where(x=>allowed.Contains(x.Grant)&&!ids.ContainsKey(x.Row.Id)).Select(x=>x.Row).ToArray();
        var next=accepted.Concat(current).OrderByDescending(x=>x.StartUtc).ThenBy(x=>x.Id).Take(GameLibraryData.HistoryLimit).ToArray();
        if(accepted.Length>0)SaveHubHistory(next);else next=current;
        SaveWorker([],0); // Only after durable canonical write; duplicates are acknowledged on retry.
        return new(next,accepted.Count(x=>next.Any(y=>y.Id==x.Id)),q.Count(x=>!allowed.Contains(x.Grant)),inbox.AgedOut);
    }
}

// One state machine per delegated profile, not one process scan per profile.
// Ties each finished row to the grant captured at session entry. Rotation drops the old tracker.
internal sealed class WorkerHubSessions
{
    private readonly Dictionary<Guid,GamingHubSessions> scoped=new();
    internal void Retain(IEnumerable<GameProfile> profiles)
    {
        var allowed=profiles.Where(GameLibraryStore.WorkerProfile).Select(x=>x.WorkerGrant).ToHashSet();
        foreach(var g in scoped.Keys.Where(g=>!allowed.Contains(g)).ToArray())scoped.Remove(g);
    }
    internal WorkerHubReceipt[] Observe(GameProfileObservation[] samples,bool consecutive,DateTimeOffset utc,long tick)
    {
        var rows=new List<WorkerHubReceipt>();Retain(samples.Select(x=>x.Profile));
        foreach(var s in samples.Where(x=>GameLibraryStore.WorkerProfile(x.Profile))){
            Guid g=s.Profile.WorkerGrant;if(!scoped.TryGetValue(g,out var track))scoped[g]=track=new();
            rows.AddRange(track.Advance([s],consecutive,utc,tick).Ended.Select(r=>new WorkerHubReceipt(g,r)));
        }
        return rows.ToArray();
    }
    internal WorkerHubReceipt[] Stop()
    {
        var rows=scoped.SelectMany(p=>p.Value.Stop().Select(r=>new WorkerHubReceipt(p.Key,r))).ToArray();
        scoped.Clear();return rows;
    }
}
