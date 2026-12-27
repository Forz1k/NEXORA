using Nexora.Connect;

internal static class PreviewChecks
{
    private sealed class Clock:TimeProvider
    {
        internal long Now;
        public override long TimestampFrequency=>1;
        public override long GetTimestamp()=>Now;
    }
    private static (string Id,string Token) Pair(Pairing p)
    {
        var request=p.Begin(p.InviteCode()!,"Synthetic preview peer")!.Value;
        if(!p.Approve(request.Id))throw new InvalidOperationException();
        return(request.Id,p.Claim(request.Ticket).Session!);
    }
    internal static void Run(Action<bool,string> check)
    {
        var clock=new Clock();
        using(var ordinary=new Pairing(clock))
        {
            var owner=Pair(ordinary);
            check(!ordinary.AllowPreview(owner.Id)&&!ordinary.PreviewGranted(owner.Token)&&ordinary.RequestPreview(owner.Token,"night")==null,
                "ordinary pairing cannot grant preview");
        }
        using var state=new Pairing(clock,previewEnabled:true);
        var pending=state.Begin(state.InviteCode()!,"Pending")!.Value;
        check(!state.AllowPreview(pending.Id),"preview pending pair cannot authorize");
        state.Cancel(pending.Ticket);
        var a=Pair(state);var b=Pair(state);
        check(!state.PreviewGranted(a.Token)&&state.RequestPreview(a.Token,"night")==null,"pairing alone never grants preview");
        check(state.AllowPreview(a.Id)&&!state.AllowPreview(a.Id)&&state.PreviewGranted(a.Token)&&!state.PreviewGranted(b.Token),
            "owner preview grant exact device one-shot not automatically renewed");
        check(state.RequestPreview(a.Token,"/path")==null&&state.RequestPreview(a.Token,"games")==null,
            "preview only fixed Night kind, no arbitrary action");
        var r=state.RequestPreview(a.Token,"night")!;
        check(r is {Phase:"pending",Kind:"night"}&&state.RequestPreview(a.Token,"night")==null&&state.ApprovePreview("wrong")==null,
            "one exact pending request; wrong owner approval denied");
        check(state.AllowPreview(b.Id)&&state.RequestPreview(b.Token,"night")==null&&state.PreviewStatus(b.Token,r.Id)==null&&!state.CancelPreview(b.Token,r.Id),
            "cross-device preview status/cancel denied and one active request global");
        var permit=state.ApprovePreview(r.Id)??throw new InvalidOperationException("Expected exact preview permit.");
        check(state.ApprovePreview(r.Id)==null&&state.PreviewStatus(a.Token,r.Id)?.Phase=="opening"&&
            !state.PreviewRendered(permit),"owner exact approval does not mean rendered");
        int show=0;
        check(state.OpenPreview(permit,()=>{show++;return true;})&&!state.OpenPreview(permit,()=>{show++;return true;})&&show==1&&
            state.PreviewStatus(a.Token,r.Id)?.Phase=="opening","only one exact local window open; no premature shown");
        check(state.PreviewRendered(permit)&&!state.PreviewRendered(permit)&&state.PreviewStatus(a.Token,r.Id)?.Phase=="shown"&&state.PreviewCurrent(permit),
            "actual rendered transition one-shot");
        state.ClosePreview(permit);
        check(state.PreviewStatus(a.Token,r.Id)?.Phase=="closed"&&!state.PreviewCurrent(permit)&&state.RequestPreview(a.Token,"night")==null,
            "closed preview cannot replay or authorize new request");
        var other=state.RequestPreview(b.Token,"night")!;
        var pb=state.ApprovePreview(other.Id)!;
        check(state.CancelPreview(b.Token,other.Id)&&!state.OpenPreview(pb,()=>{show++;return true;})&&show==1&&
            state.PreviewStatus(b.Token,other.Id)?.Phase=="cancelled","cancel before actual open invalidates exact permit");
        check(state.RevokePreview(b.Id)&&!state.PreviewGranted(b.Token)&&state.PreviewStatus(b.Token,other.Id)==null&&state.AllowPreview(b.Id),
            "revoke clears receipt and explicit regrant required");
        other=state.RequestPreview(b.Token,"night")!;pb=state.ApprovePreview(other.Id)!;
        check(state.OpenPreview(pb,()=>true)&&state.RevokePreview(b.Id)&&!state.PreviewRendered(pb)&&!state.PreviewCurrent(pb),
            "revoke during opening prevents shown receipt");
        check(state.AllowPreview(b.Id),"separate regrant after revoke");
        other=state.RequestPreview(b.Token,"night")!;pb=state.ApprovePreview(other.Id)!;
        check(!state.OpenPreview(pb,()=>false)&&state.PreviewStatus(b.Token,other.Id)?.Phase=="unavailable"&&
            !state.OpenPreview(pb,()=>true),"failed actual open consumes request without retry");
        check(state.RevokePreview(b.Id)&&state.AllowPreview(b.Id),"owner regains new preview capability");
        other=state.RequestPreview(b.Token,"night")!;
        clock.Now+=30;
        check(state.ApprovePreview(other.Id)==null&&state.PreviewStatus(b.Token,other.Id)?.Phase=="expired",
            "pending preview expires at exact thirty seconds");
        check(state.RevokePreview(b.Id)&&state.AllowPreview(b.Id),"new grant after expired request");
        other=state.RequestPreview(b.Token,"night")!;pb=state.ApprovePreview(other.Id)!;
        check(state.OpenPreview(pb,()=>true)&&state.PreviewRendered(pb),"fresh exact shown preview");
        clock.Now+=19;check(state.PreviewCurrent(pb),"visible window lease still active before twenty seconds");
        clock.Now++;check(!state.PreviewCurrent(pb)&&state.PreviewStatus(b.Token,other.Id)?.Phase=="expired",
            "visible window lease expires at exact twenty seconds");
        check(state.RevokePreview(b.Id)&&state.AllowPreview(b.Id),"fresh grant for lease expiry");
        clock.Now+=90;check(!state.PreviewGranted(b.Token)&&state.RequestPreview(b.Token,"night")==null,
            "owner preview grant expires after ninety seconds");
        check(state.AllowPreview(b.Id),"explicit grant before disconnect");
        other=state.RequestPreview(b.Token,"night")!;pb=state.ApprovePreview(other.Id)!;
        check(state.Disconnect(b.Token)&&!state.PreviewCurrent(pb)&&state.PreviewStatus(b.Token,other.Id)==null&&
            !state.OpenPreview(pb,()=>true),"disconnect invalidates exact opening preview");
        var fresh=Pair(state);
        check(!state.PreviewGranted(fresh.Token)&&state.AllowPreview(fresh.Id),"new device receives no inherited preview grant");
        other=state.RequestPreview(fresh.Token,"night")!;
        check(state.RejectPreview(other.Id)&&state.ApprovePreview(other.Id)==null&&state.PreviewStatus(fresh.Token,other.Id)?.Phase=="denied",
            "local owner rejection terminal, never opens");
        check(state.RevokePreview(fresh.Id)&&state.AllowPreview(fresh.Id),"fresh grant for regression");
        other=state.RequestPreview(fresh.Token,"night")!;
        clock.Now--;check(!state.PreviewGranted(fresh.Token)&&state.ApprovePreview(other.Id)==null,
            "monotonic preview clock regression fails closed");
        clock.Now+=5;check(state.AllowPreview(fresh.Id),"explicit fresh grant after regression");
        other=state.RequestPreview(fresh.Token,"night")!;pb=state.ApprovePreview(other.Id)!;
        state.OwnerRevokeAll();check(!state.PreviewCurrent(pb)&&!state.OpenPreview(pb,()=>true),"revoke all invalidates preview lifetime");
    }
}
