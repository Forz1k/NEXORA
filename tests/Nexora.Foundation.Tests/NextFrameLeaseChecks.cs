using Nexora.Core;
internal static class NextFrameLeaseChecks
{
    internal static void Run()
    {
        static void N(bool x,string why){if(!x)throw new Exception("lease policy "+why);}
        var p=new NextFrameLeasePolicy();var g=new NextFrameLeasePolicy.Grant(Guid.NewGuid(),@"C:\Games\Example.exe");
        var a=new GameProcessGeneration(101,22345);var b=new GameProcessGeneration(101,22346);var x=Guid.NewGuid();var y=Guid.NewGuid();
        HubLive Row(Guid id,GameProcessGeneration gen,GameFocusState f=GameFocusState.Foreground)=>new(id,"Synthetic",gen,f,g.ExactImage,4,3,DateTimeOffset.UnixEpoch,0);
        NextFrameLeasePolicy.Decision At(long t,HubLive[] rows,bool absent=false,long? freshness=null,NextFrameLeasePolicy.Grant? other=null,bool held=false)=>
            p.Observe(other??g,rows,absent,rows.Length==1?rows[0].Generation:default,freshness??t,t,true,!held);
        bool H(NextFrameLeasePolicy.Decision d)=>d.Action==NextFrameLeasePolicy.Action.Hold;
        N(H(At(0,[Row(x,a)]))&&H(At(1000,[Row(x,a)]))&&H(At(2000,[Row(x,a)])),"no attach to existing process");
        N(H(At(2100,[],true))&&H(At(2400,[],true))&&H(At(2800,[Row(x,a)])),"empty baseline plus 2 independent foreground rechecks");
        var a1=At(3200,[Row(x,a)]);N(a1.Action==NextFrameLeasePolicy.Action.Arm&&a1.Ticket!=null,"next process arm");var t=a1.Ticket!;
        N(p.TryTakeStart(t,3200,a)&&!p.TryTakeStart(t,3200,a)&&!p.TryTakeStart(t,3451,a)&&!p.TryTakeStart(t,3200,b),"stale or recycled handle intent no launch");
        N(At(4500,[Row(x,a,GameFocusState.Background)]).Action==NextFrameLeasePolicy.Action.Stop,"background stops, never resumes automatic");
        N(H(At(4800,[Row(x,a)]))&&H(p.EndByUser()),"one stop");p.Quiesced(t,true);
        N(H(At(5000,[],true))&&H(At(5500,[],true))&&H(At(6000,[Row(y,a)]))&&H(At(6400,[Row(y,a)])),"same process generation does not rearm under new session GUID");
        N(H(At(6600,[],true))&&H(At(7000,[],true))&&H(At(7400,[Row(y,b)],freshness:7000))&&H(At(7800,[Row(y,b)])),"stale foreground proof spent opportunity");
        N(H(At(8000,[],true))&&H(At(8300,[],true))&&H(At(8700,[Row(x,a),Row(y,b)]))&&H(At(9000,[Row(y,b)])),"ambiguous/no racing second collector");
        N(H(At(9100,[],true))&&H(At(9400,[],true))&&H(At(9800,[Row(y,b)])),"new verified generation");
        var t2=At(10400,[Row(y,b)]).Ticket!;N(t2!=null&&t2!=t&&t2.Deadline==610400,"finite 600s, fixed epoch");p.Quiesced(t,true);
        for(long at=14400;at<610400;at+=4000)N(H(At(at,[Row(y,b)])),"no silent renew");
        N(At(610400,[Row(y,b)]).Action==NextFrameLeasePolicy.Action.Stop,"absolute end");p.Quiesced(t2!,false);
        N(p.Fault&&H(At(610401,[],true))&&H(At(610700,[Row(y,b)])),"unknown cleanup fail-closed");

        foreach(bool stale in new[]{false,true}){
            p=new();At(0,[],true);At(100,[],true);At(400,[],true);At(900,[Row(x,a)]);
            var offer=At(1200,[Row(x,a)]).Ticket!;
            N(!p.TryTakeStart(offer,stale?1451:1201,stale?a:b)&&!p.TryTakeStart(offer,1202,a),"stale/mismatched final handle check spends offer");
            N(At(8000,[Row(x,a)]).Action==NextFrameLeasePolicy.Action.Stop,"missed foreground/source heartbeat");
        }
        p=new();At(0,[],true);At(1000,[],true);At(5000,[],true);
        N(H(p.Observe(g,[],false,a,9000,9000,true,true,true)),"verified first pre-Hub foreground preserves baseline");
        N(H(At(13000,[Row(x,a)]))&&At(17000,[Row(x,a)]).Ticket!=null,"real 4s lifecycle can start after Hub debounce");
        // Explicit grant withdrawal is immediate, no retroactive result or acceptance of another ticket.
        p=new();N(H(At(0,[],true))&&H(At(100,[],true))&&H(At(400,[],true))&&H(At(900,[Row(x,a)])),"grant epoch");
        t=At(1300,[Row(x,a)]).Ticket!;N(t!=null,"fresh arm");
        N(p.Observe(null,[],false,default,0,1310,true,true).Action==NextFrameLeasePolicy.Action.Stop && !p.TryTakeStart(t!,1311,a),"explicit revoke");
        p.Quiesced(t!,true);
        N(H(At(2000,[],true))&&H(At(2300,[],true))&&H(At(2600,[],true))&&H(At(3000,[Row(y,b)],held:true))&&H(At(3500,[Row(y,b)])),"manual tool owns slot; do not start later by surprise");
    }
}
