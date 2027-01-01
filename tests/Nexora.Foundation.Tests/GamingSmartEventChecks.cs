using Nexora.Core;
internal static class GamingSmartEventChecks
{
    internal static void Run()
    {
        static void Check(bool ok,string name){if(!ok)throw new Exception("smart-frame: "+name);}
        var session=new GamingEventScope(Guid.NewGuid(),new GameProcessGeneration(501,700));
        GamingChartChecks.Run();StreamIntegration(session,Check);
        var f=new Fixture(session);
        f.Feed(800,10);f.Feed(150,30);f.Feed(500,10);
        Check(f.Events.Select(e=>e.Kind).SequenceEqual([GamingNoticeKind.SustainedPresentSlowdown,GamingNoticeKind.PresentCadenceRecovered]),
              "one sustained warning and one delayed recovery, not one per frame");
        var slow=f.Events[0];var back=f.Events[1];
        Check(slow.BaselineMs==10 && slow.ObservedMs==30 && slow.ObservedSeconds>=3 && back.BaselineMs==10 && back.ObservedMs<=12,
              "only measured input supported values retained");
        Check(f.Deliveries[1]-f.Deliveries[0]>=4000,"no flashing recovery");
        f=new(session);f.Feed(800,10);f.Feed(50,30);f.Feed(500,10);
        Check(f.Events.Count==0,"single transient not slow episode");
        f=new(session);f.Feed(800,10);f.Feed(1,3700);f.Feed(400,10);
        Check(f.Events.Count==0,"one long actual frame cannot claim three seconds of repeated slowdown");
        f=new(session);f.Feed(800,10);for(int i=0;i<8;i++){f.Feed(10,10);f.Feed(1,95);}f.Feed(200,10);
        Check(f.Events.Count(e=>e.Kind==GamingNoticeKind.RepeatedLongPresentIntervals)==1,"one group per cooldown with fixed three timestamps");
        f=new(session);f.Feed(800,10);f.Feed(80,30);f.Set(GameFocusState.Background);f.Feed(800,40);
        f.Set(GameFocusState.Foreground);f.Feed(500,40);
        Check(f.Events.Count==0,"background and temporary slow tail cannot become an incident");
        f.Set(GameFocusState.Unknown);f.Feed(200,250);Check(f.Events.Count==0,"unknown focus fails closed");
        f=new(session);f.Feed(800,10);f.Gate.SourceLost();f.Feed(800,50);
        Check(f.Events.Count==0 && f.Gate.Poll(session,f.Clock)==null,"source loss invalidates authority");
        f.Set(GameFocusState.Foreground);f.Feed(800,10);f.Set(GameFocusState.Foreground,false);f.Feed(800,40);
        Check(f.Events.Count==0,"opt-out clears state");
        f=new(session);f.Feed(800,10);f.Feed(80,30);f.Run++;f.Feed(500,30);
        Check(f.Events.Count==0,"no joining poor buckets across accepted source runs");
        f=new(session);f.Feed(800,10);
        var other=session with{Generation=new(session.Generation.Pid,session.Generation.CreationFileTime+1)};
        f.Gate.SetScope(other,true,GameFocusState.Foreground,f.Clock);
        f.Feed(200,50);Check(f.Events.Count==0,"old process cannot notify or rearm");
        f.Scope=other;f.Feed(500,50);Check(f.Events.Count==0,"new generation warms up again");
        f=new(session);f.Feed(800,10);f.Feed(105,30);
        Check(f.Events.Count==1,"drop observed before silence");
        f.Gate.Poll(session,f.Clock+2000);f.Feed(1000,10);
        Check(f.Events.Count==1,"silence cannot create a recovery, needs explicit rebind");
        f=new(session);f.Feed(800,10);f.Feed(110,30);f.Feed(1,2700);f.Feed(500,10);
        Check(f.Events.Count==1,"source delivery gap with no intervening Poll cannot replay the previous recovery");
        f=new(session);f.Feed(800,10);f.Feed(80,30);
        Check(f.Gate.Observe(session,new(f.Clock-10,30,0),f.Clock)==null,"out-of-order sample refused");
        f.Feed(400,50);Check(f.Events.Count==0,"bad clock revokes old baseline");
        f=new(session);f.Feed(800,10);f.Gate.Observe(session,new(f.Clock+30,double.NaN,0),f.Clock+30);
        f.Feed(200,50);Check(f.Events.Count==0,"invalid sample fails closed");
        f=new(session);f.Feed(800,10);f.Feed(150,30);f.Set(GameFocusState.Background);f.Set(GameFocusState.Foreground);f.Feed(500,10);
        Check(f.Events.Count==1,"focus loss does not invent a recovery message");
    }
    private static void StreamIntegration(GamingEventScope session,Action<bool,string> check){
        // The same C# packet is compared to the independently encoded Rust fixture.
        var b=GamingIslandWire.EncodeDetails(1,1000,12,new(new(1200,500,2000),new(1250,GamingNoticeKind.SustainedPresentSlowdown,100,200)));
        check(Convert.ToHexString(b)=="4E584731020101000100000000000000E8030000000000000C000000F4010000B004000000000000E2040000000000006400C800D0070000","exact v2 wire with independent source stamps");
        foreach(var bad in new GamingWireDetails[]{new(null,null),new(new(1200,500,4500),null),new(new(0,500,2000),null),new(new(50,0,2000),null),
            new(null,new(99,(GamingNoticeKind)4,100,200)),new(null,new(99,GamingNoticeKind.PresentCadenceRecovered,ushort.MaxValue,200))}){
            try{GamingIslandWire.EncodeDetails(1,1000,12,bad);throw new Exception("malformed encoded");}catch(ArgumentOutOfRangeException){}
        }
        foreach(var type in new[]{"normal","no-consent","revoke","background","lost"}){
            using var permission=new CancellationTokenSource();
            var stream=new PresentMonStreamWindow(1000,type=="no-consent"?null:session,permission.Token);
            long tick=100;stream.Observe(new(tick,42));stream.Frame(new(tick,0));
            var notices=new List<GamingFrameNotice>();
            void Feed(int count,int ms,long hwnd=42){
                for(int i=0;i<count;i++){
                    tick+=ms;stream.Frame(new(tick,ms));stream.Observe(new(tick,(nint)hwnd));
                    if(stream.View(tick).Alert is {} n && !notices.Contains(n))notices.Add(n);
                }
            }
            Feed(800,10);
            if(type=="revoke")permission.Cancel();
            Feed(110,30,type=="background"?0:42);
            if(type=="normal" || type=="lost"){
                check(notices.Count==1 && notices[0].Kind==GamingNoticeKind.SustainedPresentSlowdown &&
                    notices[0].BaselineMs==10 && notices[0].ObservedMs==30,type+" raw foreground-gated advisory");
                if(type=="normal"){
                    Feed(500,10);check(notices.Count==2 && notices[^1].Kind==GamingNoticeKind.PresentCadenceRecovered,"verified recovery");
                    permission.Cancel();check(stream.View(tick).Alert==null,"revocation clears last live notice immediately");
                }else{check(stream.View(tick+2000).Alert==null,"loss never retains private advisory");}
            }else check(notices.Count==0,type+" cannot create an advisory");
        }
    }
    private sealed class Fixture
    {
        internal readonly GamingFrameEvents Gate=new(1000);
        internal readonly List<GamingFrameNotice> Events=[];
        internal readonly List<long> Deliveries=[];
        internal GamingEventScope Scope;
        internal long Clock;
        internal int Run;
        internal Fixture(GamingEventScope s){Scope=s;Set(GameFocusState.Foreground);}
        internal void Set(GameFocusState focus,bool allowed=true)=>Gate.SetScope(Scope,allowed,focus,Clock);
        internal void Feed(int count,int ms){
            for(int i=0;i<count;i++){
                Clock+=ms;var n=Gate.Observe(Scope,new(Clock,ms,Run),Clock);
                if(n is {} value){Events.Add(value);Deliveries.Add(Clock);}
            }
        }
    }
}
