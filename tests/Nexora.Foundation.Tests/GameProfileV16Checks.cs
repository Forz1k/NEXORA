using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Nexora.Core;

internal static class GameProfileV16Checks
{
    internal static void ProfileRestrictions(string root)
    {
        var a=new GameProfile("Same",Path.Combine(root,"one.exe"),true) { PauseDetailedSampler=true };
        var b=new GameProfile("Same",Path.Combine(root,"two.exe"),true) { OwnResourcesOnly=true };
        var library=new GameLibraryData([a,b],[]);
        var store=new GameLibraryStore(Path.Combine(root,"v16-profile-limits")); store.Save(library);
        Check(store.Load() is {} loaded && loaded.Games.SequenceEqual(library.Games),"Per-game restrictions lost on disk");
        var tracker=new GameProfileTimeline(); var start=DateTimeOffset.UtcNow; long tick=Stopwatch.GetTimestamp();
        void Sample(GamePresence first,GamePresence second)
        {
            tracker.Advance([new(a,first,new(11,10)),new(b,second,new(22,20))],
                false,true,start,tick);
        }
        Sample(GamePresence.Running,GamePresence.NotRunning);
        Check(tracker.Restrictions(library)==default,"Unconfirmed game applied policy");
        Sample(GamePresence.Running,GamePresence.Running);
        Check(tracker.Restrictions(library)==new GameSessionRestrictions(true,false),"Names confused distinct games");
        Sample(GamePresence.Running,GamePresence.Running);
        Check(tracker.Restrictions(library)==new GameSessionRestrictions(true,true),"Overlapping restrictions lost");
        var updated=library.Put(a with { PauseDetailedSampler=false });
        Check(tracker.Restrictions(updated)==new GameSessionRestrictions(false,true),"An independent profile edit was ignored");
        Sample(GamePresence.NotRunning,GamePresence.Running);
        Check(tracker.Restrictions(library).PauseDetailedSampler,"Single missed observation released policy");
        Sample(GamePresence.NotRunning,GamePresence.Running);
        Check(tracker.Restrictions(library)==new GameSessionRestrictions(false,true),"One exit released both games' restrictions");
        var disabled=library.Put(b with { Auto=false });
        Check(tracker.Restrictions(disabled)==default,"Disarmed auto-profile still imposed policy");
        for (int i=0;i<4;i++) Sample(GamePresence.NotRunning,GamePresence.Unknown);
        Check(tracker.Restrictions(library)==default,"Unconfirmed title imposed permanent policy");
        var legacyFolder=Path.Combine(root,"v16-legacy-profile"); Directory.CreateDirectory(legacyFolder);
        File.WriteAllText(Path.Combine(legacyFolder,"gaming-library-v1.json"),
            """{"Games":[{"Name":"Legacy","Executable":"legacy.exe","Auto":true}],"History":[]}""");
        Check(new GameLibraryStore(legacyFolder).Load()?.Games.Single() is { OwnResourcesOnly:false,PauseDetailedSampler:false },
            "Legacy profile acquired new restrictions");
    }

    internal static void RejectAmbiguousRecovery(string root)
    {
        var directory=Path.Combine(root,"v16-journal"); Directory.CreateDirectory(directory);
        var path=Path.Combine(directory,"game-recovery.json");
        var sentinel=new NoBackend();
        var engine=new GameRecoveryEngine(directory,sentinel);
        foreach (var json in new[]{
            """{"Version":2,"Version":1,"Entries":[],"History":[]}""",
            """{"Version":1,"Entries":[],"History":[],"NewPolicy":true}""",
            """{"Version":1,"Entries":[],"History":[{"Capability":"interval","Time":"2026-01-01T00:00:00Z"}]}""",
            """{"Version":1,"Entries":[],"History":[{"Capability":"interval","Outcome":0,"Time":"0001-01-01T00:00:00Z"}]}"""
        })
        {
            File.WriteAllText(path,json);
            bool rejected=false;
            try { engine.RecoverAll(); } catch(InvalidDataException) { rejected=true; }
            Check(rejected && File.ReadAllText(path)==json && sentinel.Calls==0,
                "Ambiguous recovery journal was used, overwritten or reached the backend");
        }
    }

    // Exercise actual process termination after durable checkpoints. This is the real managed
    // transaction engine with a disk-backed test-only setting, not a native Host or a Win32 action.
    internal static void CrashRecovery(string _)
    {
        foreach (string phase in new[]{"intent","mutated","external","restored"})
        {
            Guid id=Guid.NewGuid(); string root=DirectoryFor(id);
            if (Directory.Exists(root)) throw new IOException("Fixture path already exists");
            Directory.CreateDirectory(root);
            try
            {
                var original=new GameSettingValue("normal",Guid.NewGuid());
                var backend=new DiskSetting(root); backend.Initialize(original);
                var info=new ProcessStartInfo(Environment.ProcessPath!) {UseShellExecute=false,CreateNoWindow=true};
                if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
                    info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
                info.ArgumentList.Add("--qa-v16-game-recovery");
                info.ArgumentList.Add(id.ToString("N")); info.ArgumentList.Add(phase);
                using var worker=Process.Start(info) ?? throw new InvalidOperationException("No child");
                if (!worker.WaitForExit(20_000))
                {
                    if (!worker.HasExited) { try { worker.Kill(); } catch(InvalidOperationException) when(worker.HasExited) {} }
                    worker.WaitForExit(2000); throw new TimeoutException("Recovery fixture timed out");
                }
                Check(worker.ExitCode==83,"Child did not exit at its designated checkpoint: "+phase);
                var before=backend.Read("fixture");
                Check(before.Value==(phase is "mutated" or "external"?"paused":"normal"),"Wrong pre-restart setting: "+phase);
                if (phase=="external") backend.Write(new("paused",Guid.NewGuid())); // same value, independent writer
                var independent=backend.Read("fixture");
                var restarted=new GameRecoveryEngine(root,backend);
                var result=restarted.RecoverAll();
                Check(result.PendingCount==0 && result.Outcome==(phase=="external"?GameRecoveryOutcome.ExternalChange:GameRecoveryOutcome.Released),
                    "Recovery outcome mismatch: "+phase);
                var resolved=backend.Read("fixture");
                Check(phase=="external" ? resolved==independent : resolved.Value=="normal","Invalid restore: "+phase);
                Check(restarted.RecoverAll().Outcome==GameRecoveryOutcome.Released && backend.Read("fixture")==resolved,
                    "Repeated recovery wrote again: "+phase);
            }
            finally
            {
                // No broad recursive delete: clean only files this exact isolated fixture creates.
                foreach (string name in new[]{"fixture.json","game-recovery.json","game-recovery.lock"})
                    File.Delete(Path.Combine(root,name));
                Directory.Delete(root);
            }
        }
    }

    internal static int RunWorker(string token,string phase)
    {
        if (!Guid.TryParseExact(token,"N",out var id) || id==Guid.Empty ||
            phase is not ("intent" or "mutated" or "external" or "restored")) return 2;
        string folder=DirectoryFor(id);
        WallpaperLibrary.RequireLocal(folder);
        var backend=new DiskSetting(folder);
        if (!File.Exists(backend.PathName) || backend.Read("fixture").Value!="normal") return 2;
        // The helper cannot accept arbitrary paths, targets or commands.
        var engine=new GameRecoveryEngine(folder,backend);
        var session=Guid.NewGuid();
        backend.Before=value=>{ if (phase=="intent"&&value=="paused") Environment.Exit(83); };
        backend.After=value=>{ if ((phase is "mutated" or "external")&&value=="paused" || phase=="restored"&&value=="normal") Environment.Exit(83); };
        if (engine.Begin(session,[new("fixture","paused")]).Outcome!=GameRecoveryOutcome.Applied) return 3;
        engine.End(session);
        return 3;
    }

    private static string DirectoryFor(Guid id)=>Path.Combine(Path.GetTempPath(),"nexora-foundation-recovery-v16-"+id.ToString("N"));
    private sealed class NoBackend:IGameSettingBackend
    {
        public int Calls;
        public bool Supports(string c,string v){ Calls++; return false; }
        public GameSettingValue Read(string c)=>throw new InvalidOperationException();
        public bool CompareExchange(string c,GameSettingValue e,GameSettingValue v)=>throw new InvalidOperationException();
    }
    private sealed class DiskSetting(string directory):IGameSettingBackend
    {
        internal string PathName=>Path.Combine(directory,"fixture.json");
        internal Action<string>? Before,After;
        public bool Supports(string c,string v)=>c=="fixture" && v is "normal" or "paused";
        public GameSettingValue Read(string c)=>c=="fixture"?JsonSerializer.Deserialize<GameSettingValue>(File.ReadAllText(PathName))!:
            throw new InvalidOperationException();
        internal void Initialize(GameSettingValue v)
        {
            using var f=new FileStream(PathName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(f,v); f.Flush(true);
        }
        internal void Write(GameSettingValue v)
        {
            var temp=PathName+".new";
            using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { JsonSerializer.Serialize(f,v); f.Flush(true); }
            File.Move(temp,PathName,true);
        }
        public bool CompareExchange(string c,GameSettingValue expected,GameSettingValue next)
        {
            if (!Supports(c,next.Value)||Read(c)!=expected) return false;
            Before?.Invoke(next.Value); Write(next); After?.Invoke(next.Value); return true;
        }
    }
    private static void Check(bool success,string detail){ if (!success) throw new InvalidOperationException(detail); }
}
