using Nexora.Connect;

internal static class MonitorChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var clock=new Fake();var p=new Pairing(clock,monitorEnabled:true);
        object source=new();bool Current(object scope)=>ReferenceEquals(scope,source);
        (string Id,string Ticket,string Session) Pair(Pairing state,string label)
        {
            var pending=state.Begin(state.InviteCode()!,label)!.Value;
            if(!state.Approve(pending.Id))throw new Exception("Fixture approval");
            return(pending.Id,pending.Ticket,state.Claim(pending.Ticket).Session!);
        }
        var pending=p.Begin(p.InviteCode()!,"Pending")!.Value;
        check(p.MonitorCandidate(pending.Id)==null,"pending pairing cannot grant monitor");
        p.Cancel(pending.Ticket);
        var a=Pair(p,"A");var b=Pair(p,"B");
        check(p.CaptureMonitor(a.Session,Current)==null,"pairing alone never grants monitor");
        var off=new Pairing(clock);var unanchored=Pair(off,"U");
        check(off.MonitorCandidate(unanchored.Id)==null && !off.AllowMonitor(new object(),source,Current),"normal pairing cannot enable monitor");
        var exact=p.OwnerSnapshot().Rows.Single(row=>row.Id==a.Id);
        var other=p.OwnerSnapshot().Rows.Single(row=>row.Id==b.Id);
        var rowCandidate=p.MonitorCandidate(exact)??throw new InvalidOperationException("Missing exact row candidate.");
        check(p.MonitorCandidate(exact with{Identity=new object()})==null&&
            p.MonitorCandidate(exact with{Phase=Pairing.OwnerPhase.Request})==null,"exact local selected owner row only");
        check(!p.AllowMonitor(rowCandidate,source,Current,()=>false)&&!p.OwnerMonitorActive(exact,Current),"cancelled owner qualification cannot grant");
        check(p.AllowMonitor(rowCandidate,source,Current,()=>true)&&p.OwnerMonitorActive(exact,Current)&&!p.OwnerMonitorActive(other,Current),"local owner row grants only exact active device");
        var selectedPermit=p.CaptureMonitor(a.Session,Current)!;
        check(!p.OwnerRevokeMonitor(exact with{Identity=new object()})&&p.OwnerRevokeMonitor(exact)&&
            p.CompleteMonitor(a.Session,selectedPermit,Current,()=>"bad")==null&&p.Status(a.Session)=="A","exact owner monitor revoke does not disconnect and prevents delayed serialization");
        var candidate=p.MonitorCandidate(a.Id)!;
        check(p.AllowMonitor(candidate,source,Current),"owner grant bound to active device");
        var permit=p.CaptureMonitor(a.Session,Current)!;
        check(p.CaptureMonitor(b.Session,Current)==null && p.CaptureMonitor(a.Ticket,Current)==null,"monitor scope and proof phase separation");
        check(p.CompleteMonitor(a.Session,permit,Current,()=>"data")=="data" &&
            p.CompleteMonitor(b.Session,permit,Current,()=>"bad")==null,"monitor recheck foreign proof");
        var serialized=false;
        check(p.RevokeMonitor(a.Id) && p.Status(a.Session)=="A" &&
            p.CompleteMonitor(a.Session,permit,Current,()=>{serialized=true;return "bad";})==null && !serialized,"monitor-only revoke prevents in-flight serialization without disconnect");
        check(p.AllowMonitor(candidate,source,Current) && p.CompleteMonitor(a.Session,permit,Current,()=>"bad")==null,"reapproval fresh epoch");
        clock.Advance(119);check(p.MonitorActive(a.Session,Current),"monitor lease active at 119 seconds");
        var expiring=p.CaptureMonitor(a.Session,Current)!;
        clock.Advance(1);check(!p.MonitorActive(a.Session,Current) &&
            p.CompleteMonitor(a.Session,expiring,Current,()=>{serialized=true;return "bad";})==null && !serialized,"monitor lease expires and prevents serialization at 120 seconds");
        check(p.AllowMonitor(candidate,source,Current) && p.AllowMonitor(p.MonitorCandidate(b.Id)!,source,Current),"independent owner grants");
        var old=p.CaptureMonitor(b.Session,Current)!;source=new object();
        check(p.CompleteMonitor(b.Session,old,Current,()=>"bad")==null &&
            p.AllowMonitor(candidate,source,Current) && !p.MonitorActive(b.Session,Current),"generation replacement invalidates grants");
        var stale=p.MonitorCandidate(b.Id)!;
        check(p.Disconnect(b.Session)&&!p.AllowMonitor(stale,source,Current),"disconnected candidate never granted");
        var c=Pair(p,"C");p.AllowMonitor(p.MonitorCandidate(c.Id)!,source,Current);
        check(p.Cancel(c.Ticket)&&!p.MonitorActive(c.Session,Current),"claim cancellation invalidates monitor");
        check(p.Revoke(a.Id)&&!p.MonitorActive(a.Session,Current),"full revoke invalidates monitor");
        var d=Pair(p,"D");clock.Advance(890);p.AllowMonitor(p.MonitorCandidate(d.Id)!,source,Current);
        clock.Advance(10);check(!p.MonitorActive(d.Session,Current),"monitor bounded by session hard expiration");
    }
}
