using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Nexora.Core;

internal static class HubCheckpointChecks
{
    private static void Check(bool v,string label){if(!v)throw new InvalidOperationException(label);}
    private static string PathFor(Guid id)=>Path.Combine(Path.GetTempPath(),"nexora-foundation-gaming-hub-checkpoint-"+id.ToString("N"));
    private static readonly DateTimeOffset Start=new(2020,1,1,0,0,0,TimeSpan.Zero);
    private static GameProfile Game(Guid grant)=>new("Synthetic title","game.exe"){RecordSessions=true,RecoveryGrant=grant};
    private static HubEndpoint Endpoint(Guid id,Guid grant)=>new(grant,new(id,"Synthetic title",Start,67,48,HubEnd.ObservationStopped));
    internal static int Writer(string token)
    {
        if(!Guid.TryParseExact(token,"N",out var id)||id==Guid.Empty)return 2;
        string folder=PathFor(id);WallpaperLibrary.RequireLocal(folder);
        if(File.ReadAllText(Path.Combine(folder,"owned-fixture.txt"))!=token || File.Exists(Path.Combine(folder,"gaming-hub-interrupted-v1.json")))return 2;
        var store=new GameLibraryStore(folder);var profile=store.Load()?.Games.SingleOrDefault();
        if(profile==null||profile.Name!="Synthetic title"||!profile.RecordSessions||profile.RecoveryGrant==Guid.Empty)return 2;
        if(!new HubEndpointWorker(store).Flush([Endpoint(id,profile.RecoveryGrant)]))return 3;
        Console.WriteLine("EXACT_OWN_ENDPOINT_DURABLE");Console.Out.Flush();Thread.Sleep(30_000);return 4;
    }
    internal static void Run(string root)
    {
        var id=Guid.NewGuid();var grant=Guid.NewGuid();string folder=PathFor(id);Directory.CreateDirectory(folder);
        var store=new GameLibraryStore(folder);var saved=Game(grant);var row=Endpoint(id,grant);
        string file=Path.Combine(folder,"gaming-hub-interrupted-v1.json");
        try{
            var library=new GameLibraryData([saved],[]);Check(library.Put(saved with {AlternateExecutable="variant.exe"}).Games.Single().RecoveryGrant!=grant,"different executable allowlist kept old grant");
            store.Save(library);File.WriteAllText(Path.Combine(folder,"owned-fixture.txt"),id.ToString("N"));
            var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
            if(Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            start.ArgumentList.Add("--qa-owned-hub-endpoint");start.ArgumentList.Add(id.ToString("N"));
            using(var child=Process.Start(start)??throw new InvalidOperationException()){
                try{
                    string? marker=child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
                    Check(marker=="EXACT_OWN_ENDPOINT_DURABLE"&&!child.HasExited,"writer readiness");
                }finally{if(!child.HasExited)child.Kill(false);Check(child.WaitForExit(5000),"own process stop");}
            }
            Check(store.LoadEndpoints().SequenceEqual([row]),"actual killed child lost durable endpoint");
            string raw=File.ReadAllText(file);Check(!raw.Contains("game.exe")&&!raw.Contains("Pid")&&!raw.Contains("Gpu")&&!raw.Contains("LastConfirmedTick"),"unexpected identifying fields in checkpoint");
            var result=store.RecoverEndpoints([saved]);Check(result.Added==1&&result.History.SequenceEqual([row.Last])&&result.History[0].ElapsedSeconds==67,"offline gap counted");
            Check(store.RecoverEndpoints([saved]).Added==0,"repeat duplicated");
            // If history commit already occurred, the old complete record must win and ack may be replayed.
            var completed=row.Last with { End=HubEnd.NoLongerRunning,ElapsedSeconds=75 };store.SaveHubHistory([completed]);
            store.ReplaceEndpoints([], [row]);result=store.RecoverEndpoints([saved]);Check(result.Added==0&&result.History.SequenceEqual([completed]),"completed record degraded");
            store.SaveHubHistory([]);store.ReplaceEndpoints([], [row]);Check(store.RecoverEndpoints([saved with {RecoveryGrant=Guid.NewGuid()}]).Added==0,"regrant replayed previous endpoint");
            store.ReplaceEndpoints([], [row]);Check(store.RecoverEndpoints([]).Added==0&&!store.LoadEndpoints().Any(),"removed profile recovered");
            var writer=new HubEndpointWorker(store);writer.Queue([row]);Check(writer.Flush([]),"explicit revoke flush");
            Check(store.LoadEndpoints().Length==0,"pending worker restored revoked grant");
            store.ReplaceEndpoints([], [row]);bool stale=false;try{store.ReplaceEndpoints([],[]);}catch(IOException){stale=true;}
            Check(stale&&store.LoadEndpoints().SequenceEqual([row]),"stale writer replaced");
            File.WriteAllText(file,"{\"Schema\":1,\"Entries\":[],\"Entries\":[]}");
            bool corrupt=false;try{store.RecoverEndpoints([saved]);}catch(JsonException){corrupt=true;}
            Check(corrupt&&File.ReadAllText(file).Contains("[],\"Entries\""),"corrupt journal changed");
            var history=store.LoadHubHistory();Check(history.Length==0,"invalid input changed completed history");
        }finally{
            foreach(string name in new[]{"owned-fixture.txt","gaming-library-v1.json","gaming-hub-interrupted-v1.json","gaming-hub-history-v1.json"})File.Delete(Path.Combine(folder,name));
            Directory.Delete(folder);
        }
    }
}
