using System.Diagnostics;
using Nexora.Core;

internal static class WorkerHubChecks
{
    internal static void Run(string root)
    {
        void Check(bool v,string why){if(!v)throw new InvalidOperationException(why);}
        string dir=Directory.CreateDirectory(Path.Combine(root,"worker-hub-scope")).FullName;
        var store=new GameLibraryStore(dir);var grant=Guid.NewGuid();
        var profile=new GameProfile("Synthetic observer","character.exe"){RecordSessions=true,WorkerGrant=grant};
        var disabled=profile with{WorkerGrant=Guid.Empty};
        var library=new GameLibraryData([profile],[]);store.Save(library);
        Check(store.ImportWorker().Rows.Length==0 && Directory.GetFiles(dir).Length==1,"missing inbox must have no side effects");
        using var owner=store.OpenWorkerProducer();bool blocked=false;
        try{using var other=store.OpenWorkerProducer();}catch(IOException){blocked=true;}
        Check(blocked,"two simultaneous producers");
        var tracker=new WorkerHubSessions();long t=Stopwatch.Frequency;var utc=DateTimeOffset.UtcNow;
        WorkerHubReceipt[] O(GameProfile p,GamePresence v,GameFocusState f,int at)=>tracker.Observe([new(p,v,v==GamePresence.Running?new(17,21):default,f,v==GamePresence.Running?p.Executable:null)],true,utc.AddSeconds(at),t*at);
        Check(O(profile,GamePresence.Running,GameFocusState.Foreground,0).Length==0&&O(profile,GamePresence.Running,GameFocusState.Foreground,4).Length==0,"early completion");
        O(profile,GamePresence.Running,GameFocusState.Foreground,8);
        Check(O(profile,GamePresence.Running,GameFocusState.Background,12).Length==0,"alt tab loss");
        O(profile,GamePresence.NotRunning,GameFocusState.Unknown,16);
        var row=O(profile,GamePresence.NotRunning,GameFocusState.Unknown,20).Single();
        Check(row.Grant==grant&&row.Row.ElapsedSeconds==12&&row.Row.ForegroundSeconds==4&&row.Row.End==HubEnd.NoLongerRunning,"verified end span/focus");
        store.AppendWorker([row]);store.AppendWorker([row]);
        Check(store.LoadHubHistory().Length==0,"worker edits canonical store");
        Check(!File.ReadAllText(Path.Combine(dir,"gaming-hub-worker-receipts-v1.json")).Contains(profile.Executable),"persisted executable");
        var merged=store.ImportWorker();Check(merged.Added==1&&merged.Rows.SequenceEqual([row.Row]),"import");
        store.AppendWorker([row]);Check(store.ImportWorker().Added==0&&store.LoadHubHistory().Length==1,"durable ack idempotency");
        var old=row with{Row=row.Row with{Id=Guid.NewGuid()}};store.AppendWorker([old]);
        store.Save(new([disabled],[]));var denied=store.ImportWorker();Check(denied.Added==0&&denied.Revoked==1&&denied.Rows.Length==1,"revoked import");
        store.AppendWorker([old]);Check(store.ImportWorker().Rows.Length==1,"revoked producer");
        var changed=library.Put(profile with{AlternateExecutable="variant.exe"}).Games.Single();
        Check(changed.WorkerGrant!=grant&&changed.WorkerGrant!=Guid.Empty,"scope rotation");
        O(profile,GamePresence.Running,GameFocusState.Foreground,24);O(profile,GamePresence.Running,GameFocusState.Foreground,28);
        tracker.Retain([changed]);Check(tracker.Stop().Length==0,"scope change kept interrupted row");
        store.Save(library);
        var many=Enumerable.Range(0,42).Select(i=>row with{Row=row.Row with{Id=Guid.NewGuid(),StartUtc=utc.AddMinutes(i+1)}}).ToArray();
        store.AppendWorker(many.Take(39).ToArray());store.AppendWorker(many.Skip(39).ToArray());var bounded=store.ImportWorker();
        Check(bounded.Rows.Length==40&&bounded.AgedOut==2&&bounded.Rows[0].Id==many[^1].Row.Id&&!bounded.Rows.Any(r=>r.Id==many[0].Row.Id),"bounded chronology or retention disclosure");
        var unreadable=Path.Combine(dir,"gaming-hub-worker-receipts-v1.json");
        File.WriteAllText(unreadable,"future-schema");bool rejected=false;try{store.ImportWorker();}catch(System.Text.Json.JsonException){rejected=true;}
        Check(rejected&&File.ReadAllText(unreadable)=="future-schema","corrupt replaced");
    }
}
