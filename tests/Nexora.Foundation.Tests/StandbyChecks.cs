using System.Text;
using Nexora.Core;

internal static class StandbyChecks
{
    internal static void Layout(string root)
    {
        const string left=@"\\.\DISPLAY1",right=@"\\.\DISPLAY2";
        foreach(var preset in StandbyLayout.Presets)
        {
            var screen=StandbyLayout.Default(left,preset);
            Require(StandbyLayout.ValidScreen(screen),"preset valid: "+preset);
            Require(StandbyLayout.Kinds.All(k=>screen.Tiles.Count(x=>x.Kind==k)==1),"one tile per kind");
        }
        var a=StandbyLayout.Default(left);
        var b=StandbyLayout.Default(right,"Sakura");
        Require(StandbyLayout.Move(a,"clock",999,999) is null,"clock cannot displace reserved lower stack or card");
        Require(StandbyLayout.Move(a,"clock",0,250) is { } moved&&moved.Tiles.Single(t=>t.Kind=="clock").X==0,"coordinate clamp and actual move");
        Require(StandbyLayout.Move(a,"clock",700,280) is null,"overlap rejected");
        Require(StandbyLayout.Resize(a,"clock",480,230) is not null,"bounded resize accepted");
        Require(StandbyLayout.Resize(a,"clock",700,350) is null,"resize overlap rejected");
        Require(StandbyLayout.Resize(a,"weather",2000,102) is null,"resize out of bounds rejected");
        Require(StandbyLayout.Toggle(a,"cpu",true) is not null,"optional CPU tile has available slot");
        Require(StandbyLayout.Toggle(a,"music",true) is not null,"optional music tile has available slot");
        Require(!StandbyLayout.ValidScreen(a with{ClockColor="#QQQQQQ"}),"invalid color");
        Require(!StandbyLayout.ValidScreen(a with{ClockSize=10000}),"invalid font size");
        Require(!StandbyLayout.ValidScreen(a with{Display="remote arbitrary path"}),"invalid screen");
        var doc=StandbyLayout.SetScreen(StandbyLayout.Empty,a,5)!;
        doc=StandbyLayout.SetScreen(doc,b,10)!;
        Require(doc.Screens.Length==2&&doc.Screens[0]==a&&doc.Screens[1]==b,"independent monitor layouts");
        var bytes=StandbyLayout.Encode(doc);
        Require(StandbyLayout.Encode(StandbyLayout.Decode(bytes)).SequenceEqual(bytes),"layout round trip");
        foreach(var bad in new[]{
            "{\"schema\":2,\"idleMinutes\":5,\"screens\":[]}",
            "{\"schema\":1,\"idleMinutes\":0,\"screens\":[]}",
            "{\"schema\":1,\"schema\":1,\"idleMinutes\":5,\"screens\":[]}",
            "{\"schema\":1,\"idleMinutes\":5,\"screens\":[],\"autoRun\":true}",
            "{\"schema\":1,\"idleMinutes\":5,\"screens\":[],\"notifications\":[\"private\"]}"})
        {bool rejected=false;try{_=StandbyLayout.Decode(Encoding.UTF8.GetBytes(bad));}catch(Exception e)when(e is InvalidDataException or System.Text.Json.JsonException){rejected=true;}Require(rejected,"strict bounded field rejection");}
        Require(!StandbyLayout.Valid(doc with{Screens=[a,a]}),"duplicate monitors");
    }

    internal static void Persistence(string root)
    {
        string directory=Path.Combine(root,"standby-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        const string display=@"\\.\DISPLAY1";
        var profile=new SettingsStore(directory);
        profile.Save(new Preferences{Theme="Dark"});
        byte[] old=File.ReadAllBytes(profile.FilePath);
        var store=new StandbyStore(profile);
        var start=store.Inspect();
        Require(start.Outcome==CatalogOutcome.Opened&&start.Snapshot is not null&&start.Snapshot.Document.Screens.Length==0,"missing sidecar read");
        var original=StandbyLayout.SetScreen(StandbyLayout.Empty,StandbyLayout.Default(display),5)!;
        var save=store.Save(start.Snapshot!,original);
        Require(save.Outcome==CatalogOutcome.Saved&&save.Snapshot is not null,"create sidecar");
        Require(File.ReadAllBytes(profile.FilePath).SequenceEqual(old),"legacy profile unaffected");
        Require(store.Save(start.Snapshot!,original).Outcome==CatalogOutcome.Conflict,"stale draft rejected");
        var reloaded=store.Inspect();
        Require(reloaded.Snapshot is not null&&StandbyLayout.Encode(reloaded.Snapshot.Document).SequenceEqual(StandbyLayout.Encode(original)),"persist exact layout");
        var changed=StandbyLayout.SetScreen(original,StandbyLayout.Default(display,"Sakura"),10)!;
        Require(store.IsCurrent(reloaded.Snapshot!),"live admission confirms exact saved version");
        Require(store.Save(reloaded.Snapshot!,changed).Outcome==CatalogOutcome.Saved,"replace with recovery transaction");
        Require(!store.IsCurrent(reloaded.Snapshot!),"live admission denies changed sidecar revision");
        Require(File.ReadAllBytes(profile.FilePath).SequenceEqual(old),"legacy profile still unchanged");
        string path=Path.Combine(directory,StandbyStore.FileName);
        var bad=Encoding.UTF8.GetBytes("{\"schema\":42,\"idleMinutes\":5,\"screens\":[]}");
        File.WriteAllBytes(path,bad);
        Require(store.Inspect().Outcome==CatalogOutcome.Unavailable,"future schema unavailable");
        Require(store.Save(reloaded.Snapshot!,original).Outcome is not CatalogOutcome.Saved,"future schema no overwrite");
        Require(File.ReadAllBytes(path).SequenceEqual(bad),"unknown schema bytes preserved");
        string marker=Path.Combine(directory,StandbyStore.RecoveryName);
        File.WriteAllText(marker,"synthetic uncertain publication");
        Require(store.Inspect().Outcome==CatalogOutcome.RecoveryRequired,"recovery marker blocks");
        Require(File.ReadAllBytes(path).SequenceEqual(bad)&&File.Exists(marker),"uncertain files retained");
    }

    internal static void Admission(string root)
    {
        bool Gate(bool enabled=true,bool session=true,bool desktop=true,bool q=true,bool foreground=true,bool topology=true,bool game=false,bool idle=true,uint? last=100,uint now=60100,int minutes=1)
            =>StandbyAdmission.MayShow(enabled,session,desktop,q,foreground,topology,game,idle,last,now,minutes);
        Require(Gate(),"one minute eligible");
        Require(!Gate(now:60099),"early automatic show denied");
        Require(Gate(idle:false,now:101),"manual accepted only after mandatory gates");
        Require(!Gate(enabled:false)&&!Gate(session:false)&&!Gate(desktop:false)&&!Gate(q:false)&&!Gate(foreground:false)&&
            !Gate(topology:false)&&!Gate(game:true)&&!Gate(last:null),"unsafe or unknown gates deny");
        Require(!Gate(last:100,now:99),"future input tick fail closed");
        Require(Gate(last:uint.MaxValue-30000,now:30000),"tick wrap handled");
        Require(!Gate(now:90_000_000),"implausible stale input denied");
        Require(!StandbyAdmission.MustRetire(true,100,100),"same receipt stays");
        Require(StandbyAdmission.MustRetire(true,101,100)&&StandbyAdmission.MustRetire(true,null,100)&&
            StandbyAdmission.MustRetire(false,100,100),"any input or revocation retires");
    }
    private static void Require(bool good,string message){if(!good)throw new InvalidOperationException(message);}
}
