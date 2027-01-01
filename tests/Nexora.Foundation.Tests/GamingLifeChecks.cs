using Nexora.Core;
using System.Buffers.Binary;
internal static class GamingLifeChecks
{
    internal static void Run(string _){
        void Check(bool v,string reason){if(!v)throw new InvalidOperationException(reason);}
        var time=DateTimeOffset.UtcNow;var id=Guid.NewGuid();var gen=new GameProcessGeneration(101,123);
        const string image=@"C:\Games\VALORANT-Win64-Shipping.exe";var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){image};
        var a=new HubLive(id,"private custom name",gen,GameFocusState.Foreground,image,12,8,time,100);
        var b=a with{Focus=GameFocusState.Background};var exit=new HubRecord(id,a.Game,time,22,12,HubEnd.NoLongerRunning);
        HubFrameWindow W(int n,double t,double? low)=>new(Guid.NewGuid(),time,n,t,low,null,n/t,0,[],1,1,0);
        var window=W(600,12,22);var reads=new HubFrameReport(id,[window]);
        var cues=new GamingLifecycleCues();
        void Observed(HubLive[] prev,HubLive[] next,HubRecord[] ended,HubRecord[] stored,long now,GameBoostAction act=GameBoostAction.Nothing,bool mb=false,bool ma=false,bool fg=true,bool consent=true)
            =>cues.Observe(prev,next,ended,stored,[reads],now,consent,fg,act,mb,ma,10000,allowed);
        GamingCue? P(long now,bool name=false,bool fg=true)=>cues.Project(now,true,name,fg,allowed);
        Observed([],[a],[],[],1000,GameBoostAction.Enter,false,true);
        var cue=P(1010)!;Check(cue is{Phase:GamingCuePhase.Detected,Catalog:GamingCatalog.Generic,Receipt:GamingModeReceipt.Entered}&&
            P(1010,true)?.Catalog==GamingCatalog.Valorant&&cue.Measurements==GamingMeasuredSpan.Missing,"actual start without leaked custom name");
        var packet=GamingIslandWire.EncodeCue(1,1000,cue);Check(packet.Length==64&&packet[5]==2&&packet[6]==0&&packet[7]==1&&
            BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(52))==65535&&!System.Text.Encoding.UTF8.GetString(packet).Contains(a.Game),"typed private source");
        Check(P(4000)==null&&P(1100,false,false)==null,"initial display/foreground bounds");
        Observed([a],[b],[],[],4800,fg:false);Observed([b],[a],[],[],8500);
        Check(P(8510)==null,"Alt+Tab cannot replay launch");
        Observed([a],[],[exit],[exit],10000,GameBoostAction.Exit,true,false);
        var end=P(10001,true,false)!;Check(end is{Phase:GamingCuePhase.Finished,DisplayMs:10000,Receipt:GamingModeReceipt.Restored}&&
            end.Measurements is{Windows:1,Frames:600,CoveredMs:12000,Mean10:500,Low10:220,Tail10:null,Dips:1},"actual end, measured intervals only");
        Check(P(16000)==null,"heartbeat outage");Observed([],[],[],[exit],18000);
        Check(P(18001)?.EventUptime==10000&&P(70001)==null,"heartbeat cannot refresh original event id");
        var noSource=GamingMeasuredSpan.From(id,new(Guid.NewGuid(),[window]));Check(noSource==GamingMeasuredSpan.Missing,"unknown session");
        var more=GamingMeasuredSpan.From(id,new(id,[window,W(1600,20,20)]));
        Check(more is{Windows:2,Frames:2200,CoveredMs:32000,Mean10:688,Low10:null,Tail10:null}&&GamingIslandWire.EncodeCue(2,18000,end with{Measurements=more}).Length==64,"multiple tails cannot be pooled");
        cues.Revoke();Check(P(18010)==null,"revoke immediate");Observed([a],[a],[],[],20000);Check(P(20001)==null,"consent mid-session does not replay");
        Observed([a],[],[exit],[],24000);Check(P(24002)==null,"unsaved/failed persistence no final report");
        Observed([],[a],[],[],30000,GameBoostAction.Enter,true,true);Check(P(30001)!.Receipt==GamingModeReceipt.NotClaimed,"unchanged mode no invented optimization");
        Observed([a],[],[exit with{End=HubEnd.ObservationStopped}],[exit],34000);Check(P(34002)==null,"Studio shutdown is not game end");
        Observed([],[a],[],[],38000);Observed([a],[a with{Generation=new(101,555),Id=Guid.NewGuid()}],[exit with{End=HubEnd.GenerationChanged}],[],42000);
        Check(P(42002)==null,"PID reuse is no natural finish or replay");
        cues.Revoke();Observed([],[a],[],[],50000);Check(cues.Project(50100,true,true,true,new HashSet<string>())==null,"profile removed");
        bool bad=false;try{GamingIslandWire.EncodeCue(2,18000,end with{Measurements=more with{Low10=10}});}catch(ArgumentOutOfRangeException){bad=true;}
        Check(bad,"impossible derived pooled tail");
        bad=false;try{GamingIslandWire.EncodeCue(2,18000,end with{Measurements=end.Measurements with{Low10=900}});}catch(ArgumentOutOfRangeException){bad=true;}
        Check(bad,"1% tail cannot exceed its own mean beyond quantization");
    }
}
