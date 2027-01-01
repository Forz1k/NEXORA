using Nexora.Core;
internal static class GamingCatalogV11Checks
{
    internal static void Run(string root)
    {
        static void Check(bool yes,string msg){if(!yes)throw new InvalidOperationException(msg);}
        string folder=Directory.CreateDirectory(Path.Combine(root,"library")).FullName;
        var cfg=Path.Combine(folder,"MicrosoftGame.config");
        File.WriteAllText(cfg,"""<Game><Identity Name="Fixture"/><ExecutableList><Executable Name="bin/game.exe"/></ExecutableList></Game>""");
        Check(LauncherGameHints.Scan(folder,GameLauncher.Xbox).Single()==new LauncherGameHint("Fixture",folder,Path.Combine(folder,"bin","game.exe")),"single GDK image");
        foreach(string value in new[]{"../bad.exe","launcher.exe","C:/external.exe","https://host/game.exe"}){
            File.WriteAllText(cfg,$"""<Game><Identity Name="Fixture"/><ExecutableList><Executable Name="{value}"/></ExecutableList></Game>""");
            Check(LauncherGameHints.Scan(folder,GameLauncher.Xbox).Single().Executable==null,"unsafe GDK hint");
        }
        File.WriteAllText(cfg,"""<Game><Identity Name="Fixture"/><ExecutableList><Executable Name="a.exe"/><Executable Name="b.exe"/></ExecutableList></Game>""");
        Check(LauncherGameHints.Scan(folder,GameLauncher.Xbox).Single().Executable==null,"ambiguous GDK image");
        File.WriteAllText(cfg,"""<!DOCTYPE Game [<!ENTITY x "no-data">]><Game><Identity Name="&x;"/></Game>""");
        Check(LauncherGameHints.Scan(folder,GameLauncher.Xbox).Length==0,"DTD accepted");
        File.WriteAllText(Path.Combine(folder,"VALORANT.exe"),"inert");
        Check(LauncherGameHints.Scan(folder,GameLauncher.Riot).Length==0,"bootstrap was called game");
        var shipping=Path.Combine(Directory.CreateDirectory(Path.Combine(folder,"ShooterGame","Binaries","Win64")).FullName,"VALORANT-Win64-Shipping.exe");File.WriteAllText(shipping,"inert");
        Check(LauncherGameHints.Scan(folder,GameLauncher.Riot).Single().Executable==shipping,"fixed Riot path not found");
        File.WriteAllText(Path.Combine(folder,"game.exe"),"inert");File.WriteAllText(Path.Combine(folder,"vgtray.exe"),"inert");
        foreach(var provider in new[]{GameLauncher.Ea,GameLauncher.Ubisoft,GameLauncher.Custom})Check(LauncherGameHints.Scan(folder,provider).Single().Executable==Path.Combine(folder,"game.exe"),"local advisory candidates");
        foreach(string name in new[]{"EaDesktop.exe","UpC.Exe","RiotClientCrashHandler.exe","EasyAntiCheat_EOS.exe","gameLaunchHelper.exe","vgm.exe","VALORANT.exe"})
            Check(!GamingHubSessions.IsSupported(new("game",Path.Combine(folder,name),true)),"eligible helper");
        var p=new GameProfile("Game",shipping){CompactPriority=GamingCompactProfile.Pack([1,4]),NetworkSlot=2,NetworkFallback=5};
        Check(!GamingHubSessions.IsSupported(p with{ExcludedFromDetection=true}),"excluded profile armed");
        Check(GamingNetworkFallback.Valid(p)&&GamingNetworkFallback.Requested(p)==GamingDeviceSlots.Pack([1,5,4]),"planning");
        Check(GamingNetworkFallback.Effective(p,null)==GamingCompactProfile.Pack([1,4]),"unavailable source substituted as number");
        Check(GamingNetworkFallback.Effective(p,new(123,0,null,null,null))==GamingDeviceSlots.Pack([1,5,4]),"zero read is present");
        Check(GamingNetworkFallback.Effective(p with{NetworkFallback=3},null)==GamingCompactProfile.Pack([1,3,4]),"duration fallback");
        Check(GamingNetworkFallback.Effective(p with{NetworkFallback=0},null)==p.CompactPriority,"hide");
        Check(!GamingNetworkFallback.Valid(p with{NetworkSlot=0})&&!GamingNetworkFallback.Valid(p with{CompactPriority=0,NetworkSlot=1}),"invalid state accepted");
        // Exercise the product state machine, including two confirmations, revoke between
        // samples and two missing probes. No arithmetic-only fixture can prove these bindings.
        var engine=new GamingHubSessions();var id=Guid.NewGuid();
        var profile=new GameProfile("Repeat",shipping){RecordSessions=true,ComparisonScope=id};
        var gen=new GameProcessGeneration(101,123);
        var epoch=new DateTimeOffset(2027,1,1,0,0,0,TimeSpan.Zero);
        void Step(int t,GameProfile g,bool live)=>engine.Advance([new(g,live?GamePresence.Running:GamePresence.NotRunning,
            live?gen:default,live?GameFocusState.Foreground:GameFocusState.Unknown,live?shipping:null)],true,
            epoch.AddSeconds(t),System.Diagnostics.Stopwatch.Frequency*t);
        Step(0,profile,true);Step(4,profile,true);Step(8,profile,false);Step(12,profile,false);
        Check(engine.TakeEndedScopes().Single().Scope==id&&engine.TakeEndedScopes().Length==0,"scope receipt not single-use");
        Step(16,profile,true);Step(20,profile,true);
        engine.Retain([profile with{ComparisonScope=Guid.Empty}]);
        Step(24,profile,false);Step(28,profile,false);Check(engine.TakeEndedScopes().Length==0,"revocation was ignored");
        var ts=new DateTimeOffset(2027,1,1,0,0,0,TimeSpan.Zero);var group=Guid.NewGuid();
        HubRecord Row(DateTimeOffset utc)=>new(Guid.NewGuid(),"Same",utc,30,27,HubEnd.NoLongerRunning);
        HubFrameReport Capture(HubRecord r,int frames)=>new(r.Id,[new(Guid.NewGuid(),r.StartUtc.AddSeconds(29),frames,25,100,null,185,0,[],0,0,0)]);
        var now=Row(ts.AddHours(1));var old=Row(ts);var a=Capture(now,3000);var b=Capture(old,2500);
        GameScopeReceipt[] tags=[new(now.Id,group),new(old.Id,group)];var store=new GameLibraryStore(root);
        Check(store.SyncComparisonScopes([old,now],tags).Length==2&&store.LoadComparisonScopes().SequenceEqual(tags),"scope persistence");
        var cmp=GamingSessionComparison.Compare(now,old,tags,a,b,true);
        Check(cmp!=null&&Math.Abs(cmp.DifferencePct-20)<.00001,"measured differences");
        Check(GamingSessionComparison.Compare(now,old,tags,a,b,false)==null&&GamingSessionComparison.Compare(now,old,[],a,b,true)==null,"no conditions or evidence");
        Check(GamingSessionComparison.Compare(now,old,[tags[0],new(old.Id,Guid.NewGuid())],a,b,true)==null,"name-only match");
        Check(GamingSessionComparison.Compare(now with{ElapsedSeconds=180},old,tags,a,b,true)==null&&
              GamingSessionComparison.Compare(now,old,tags,a,b with{Windows=[b.Windows[0] with{Excluded=500}]},true)==null,"poor coverage");
        Check(store.SyncComparisonScopes([now],[]).Single()==tags[0]&&store.SyncComparisonScopes([],[]).Length==0,"history removal");
    }
}
