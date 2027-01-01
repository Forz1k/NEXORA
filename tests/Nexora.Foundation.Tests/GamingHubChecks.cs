using System.Diagnostics;
using Nexora.Core;

internal static class GamingHubChecks
{
    internal static void Run(string root)
    {
        static void Check(bool state,string why){if(!state)throw new InvalidOperationException(why);}
        byte[] wire=GamingIslandWire.Encode(1,10,2);
        Check(Convert.ToHexString(wire)=="4E5847310101000001000000000000000A0000000000000002000000FFFF0000","canonical no-FPS wire");
        Check(GamingIslandWire.Encode(2,20,null)[5]==0,"clear opcode");
        foreach(var bad in new Action[]{()=>GamingIslandWire.Encode(0,0,1),()=>GamingIslandWire.Encode(1,0,31_536_001),()=>GamingIslandWire.Encode(1,0,null,10)}){
            try{bad();throw new InvalidDataException("invalid gaming wire accepted");}catch(ArgumentOutOfRangeException){}
        }
        var hub=new GamingHubSessions();
        var game=new GameProfile("Игра",Path.Combine(root,"game.exe"),false){ForegroundOnly=true,RecordSessions=true};
        var other=new GameProfile("Игра",Path.Combine(root,"game2.exe")){RecordSessions=true};
        var A=new GameProcessGeneration(101,123);var B=new GameProcessGeneration(101,456);
        var now=DateTimeOffset.UtcNow;
        HubUpdate Step(int t,params GameProfileObservation[] obs)=>hub.Advance(obs,true,now.AddSeconds(t),t*Stopwatch.Frequency);
        GameProfileObservation Obs(GameProfile p,GameProcessGeneration gen,GameFocusState f=GameFocusState.Foreground)=>
            new(p,GamePresence.Running,gen,f,p.Executable);
        var a=Obs(game,A);var b=Obs(other,new(202,567));
        Check(Step(0,a,b).Live.Length==0,"unconfirmed first sample");
        var first=Step(4,a,b);
        Check(first.Live.Length==2 && first.Live[0].Id!=first.Live[1].Id && first.Live[0].MatchedExecutable==game.Executable,"identity or overlapping games");
        var id=first.Live[0].Id;
        Check(Step(8,a with {Focus=GameFocusState.Background},b).Live[0].Id==id,"Alt+Tab split observed session");
        Check(Step(12,a with {Focus=GameFocusState.Background},b).Ended.Length==0,"background exit");
        Check(Step(16,a,b).Live[0].ForegroundSeconds==0 && Step(20,a,b).Live[0].ForegroundSeconds==4,"mixed/background interval credited");
        Check(Step(21,a with{HubAmbiguous=true},b).Live[0] is {MatchedExecutable:null,Focus:GameFocusState.Unknown},"ambiguous alternate selected a game");
        var unknown=new GameProfileObservation(game,GamePresence.Unknown,default);
        for(int t=24;t<=40;t+=4)Check(Step(t,unknown,b).Live[0] is { Focus:GameFocusState.Unknown,MatchedExecutable:null },"unknown lost session or stale capture rights");
        Check(Step(44,a,b).Live[0].Id==id,"recovery split session");
        var reused=Obs(game,B);
        Check(Step(48,reused,b).Ended.Length==0,"unconfirmed replacement");
        var switched=Step(52,reused,b);
        Check(switched.Ended.Single() is {End:HubEnd.GenerationChanged,ForegroundSeconds:4,ElapsedSeconds:44} &&
            switched.Live[0].Generation==B && switched.Live[0].Id!=id,"PID reuse");
        var missing=new GameProfileObservation(game,GamePresence.NotRunning,default);
        Check(Step(56,missing,b).Ended.Length==0 && Step(60,reused,b).Live[0].Id==switched.Live[0].Id,"transient missing");
        Check(Step(64,missing,b).Ended.Length==0 && Step(68,missing,b).Ended.Single().End==HubEnd.NoLongerRunning,"verified exit");
        Check(hub.Stop().Single().End==HubEnd.ObservationStopped && hub.Stop().Length==0,"observer shutdown");
        foreach(var name in new[]{"steam.exe","RiotClientServices.exe","vgc.exe","EasyAntiCheat_EOS.exe","BEService.exe","setup.exe"})
            Check(!GamingHubSessions.IsSupported(game with{AlternateExecutable=Path.Combine(root,name)}),"helper "+name);
        Step(72,a);Step(76,a);
        Check(Step(80,a with {Profile=game with{RecordSessions=false}}) is {Live.Length:0,Ended.Length:0},"revocation persisted");
        Step(84,a,b);Step(88,a,b);
        Check(hub.Retain([other]).Count==1 && hub.Stop().Single().Game==other.Name,"revoked recorder retained rights");
        var store=new GameLibraryStore(Path.Combine(root,"gaming-hub-history-test"));
        store.Save(new([game],[]));Check(store.Load()!.Games.Single().RecordSessions,"missing consent");
        store.SaveHubHistory(switched.Ended);
        Check(store.LoadHubHistory().SequenceEqual(switched.Ended) && store.Load()!.History.Length==0,"history round-trip/legacy");
        try{store.SaveHubHistory([switched.Ended[0],switched.Ended[0]]);throw new Exception("duplicate history accepted");}catch(InvalidDataException){}
        Check(store.LoadHubHistory().SequenceEqual(switched.Ended),"failed save lost history");
        File.WriteAllText(Path.Combine(root,"gaming-hub-history-test","gaming-hub-history-v1.json"),"{\"Schema\":2,\"Entries\":[]}");
        try{store.LoadHubHistory();throw new Exception("future schema accepted");}catch(InvalidDataException){}
    }
}
