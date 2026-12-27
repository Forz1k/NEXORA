using Nexora.Connect;
using System.Globalization;

internal static class TransferChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var clock=new Fake();var p=new Pairing(clock,true);
        (string id,string session) Pair(Pairing state,string label){
            var req=state.Begin(state.InviteCode()!,label)!.Value;state.Approve(req.Id);
            return (req.Id,state.Claim(req.Ticket).Session!);
        }
        var a=Pair(p,"Test A");var b=Pair(p,"Test B");
        var data=SyntheticTransferLab.ForTestOnly();
        string size=data.Length.ToString(CultureInfo.InvariantCulture), sha=SyntheticTransferLab.Sha256;
        SyntheticTransferLab.Receipt? Offer(string s,string name=SyntheticTransferLab.Name,string? bytes=null,string? hash=null,string media=SyntheticTransferLab.MediaType)
            =>p.RequestTransfer(s,name,bytes??size,hash??sha,media);
        var off=new Pairing(clock);var offGrant=Pair(off,"Off");
        check(off.RequestTransfer(offGrant.session,SyntheticTransferLab.Name,size,sha,SyntheticTransferLab.MediaType)==null,"transfer absent without explicit lab capability");
        check(p.PublishTransfer("unknown",()=>true)==OwnedPublication.Result.Denied&&
            off.PublishTransfer("unknown",()=>true)==OwnedPublication.Result.Denied,
            "normal and memory-only lab cannot publish");
        foreach(var bad in new[]{"../"+SyntheticTransferLab.Name, "..\\"+SyntheticTransferLab.Name, "C:\\"+SyntheticTransferLab.Name, "\\\\server\\share\\x.txt",
            SyntheticTransferLab.Name+":stream", "./"+SyntheticTransferLab.Name, SyntheticTransferLab.Name+" ",SyntheticTransferLab.Name+".",
            "CON.txt","nul.txt","link.txt","sub/"+SyntheticTransferLab.Name,"NEXORA-CONNECT-FIXTURE.txt","\0"+SyntheticTransferLab.Name})
            check(Offer(a.session,bad)==null,"exact fixed fixture name rejects path/alias");
        check(Offer(a.session,bytes:"9999999999")==null && Offer(a.session,bytes:"01")==null && Offer(a.session,hash:new string('A',64))==null &&
              Offer(a.session,media:"application/octet-stream")==null,"size, hash and content type are exact");
        var req=Offer(a.session)!;check(req.Phase=="pending"&&req.Received==0&&!req.Published&&req.Storage=="memory-only","request contains no storage/publication capability");
        check(Offer(a.session)==null,"one transfer per grant");
        check(p.TransferChunk(a.session,req.Id,0,data.AsSpan(0,512))==null&&p.TransferStatus(a.session,req.Id)?.Phase=="pending","bytes denied before owner approval");
        check(p.TransferStatus(b.session,req.Id)==null&&!p.CancelTransfer(b.session,req.Id),"cross-session status/cancel denied");
        check(p.ApproveTransfer(req.Id)&&!p.ApproveTransfer(req.Id),"explicit single owner approval");
        check(p.TransferChunk(b.session,req.Id,0,data.AsSpan(0,512))==null&&p.TransferStatus(a.session,req.Id)?.Received==0,"cross-session chunk denied with no mutation");
        SyntheticTransferLab.Receipt? rec=null;
        for(int i=0;i<data.Length;i+=512)rec=p.TransferChunk(a.session,req.Id,i,data.AsSpan(i,Math.Min(512,data.Length-i)));
        check(rec is not null&&rec.Phase=="verified"&&rec.Received==data.Length&&rec.VerifiedSha256==sha&&!rec.Published,"incremental hash complete memory-only receipt");
        check(p.TransferChunk(a.session,req.Id,0,data.AsSpan(0,512))==null,"verified job cannot replay");
        check(p.CancelTransfer(a.session,req.Id)&&p.TransferStatus(a.session,req.Id)==null,"cancel removes verified receipt");
        req=Offer(a.session)!;p.ApproveTransfer(req.Id);p.TransferChunk(a.session,req.Id,0,data.AsSpan(0,512));
        check(p.TransferChunk(a.session,req.Id,0,data.AsSpan(0,512))==null&&p.TransferStatus(a.session,req.Id)==null,"duplicate/out-of-order offset invalidates job");
        req=Offer(a.session)!;p.ApproveTransfer(req.Id);var changed=data[..512];changed[0]^=1;
        check(p.TransferChunk(a.session,req.Id,0,changed)==null&&p.TransferStatus(a.session,req.Id)==null,"byte mismatch invalidates job");
        req=Offer(a.session)!;p.ApproveTransfer(req.Id);
        check(p.TransferChunk(a.session,req.Id,0,data.AsSpan(0,511))==null&&p.TransferStatus(a.session,req.Id)==null,"short chunk invalidates job");
        req=Offer(a.session)!;p.ApproveTransfer(req.Id);
        check(p.TransferChunk(a.session,req.Id,0,new byte[513])==null&&p.TransferStatus(a.session,req.Id)==null,"oversize chunk invalidates job");
        req=Offer(a.session)!;p.ApproveTransfer(req.Id);p.TransferChunk(a.session,req.Id,0,data.AsSpan(0,512));
        check(p.CancelTransfer(a.session,req.Id)&&p.TransferChunk(a.session,req.Id,512,data.AsSpan(512,512))==null,"cancel prevents remaining chunks");
        req=Offer(a.session)!;check(p.RejectTransfer(req.Id)&&!p.ApproveTransfer(req.Id),"owner reject terminal");
        req=Offer(a.session)!;clock.Advance(90);check(!p.ApproveTransfer(req.Id)&&p.TransferStatus(a.session,req.Id)==null,"pending absolute expiry");
        req=Offer(a.session)!;p.ApproveTransfer(req.Id);p.TransferChunk(a.session,req.Id,0,data.AsSpan(0,512));clock.Advance(90);
        check(p.TransferChunk(a.session,req.Id,512,data.AsSpan(512,512))==null,"partial job expiry");
        req=Offer(a.session)!;p.ApproveTransfer(req.Id);p.TransferChunk(a.session,req.Id,0,data.AsSpan(0,512));
        check(p.Revoke(a.id)&&p.TransferStatus(a.session,req.Id)==null&&p.TransferList().Length==0,"owner grant revoke clears job atomically");
        req=Offer(b.session)!;p.ApproveTransfer(req.Id);
        check(p.Disconnect(b.session)&&p.TransferChunk(b.session,req.Id,0,data.AsSpan(0,512))==null&&p.TransferList().Length==0,"session disconnect clears job");
        a=Pair(p,"Test A");clock.Advance(880);req=Offer(a.session)!;p.ApproveTransfer(req.Id);clock.Advance(20);
        check(p.TransferChunk(a.session,req.Id,0,data.AsSpan(0,512))==null&&p.TransferList().Length==0,"session expiry clears active job");
        a=Pair(p,"Test A");req=Offer(a.session)!;p.ApproveTransfer(req.Id);
        var race=Enumerable.Range(0,8).AsParallel().Select(_=>p.TransferChunk(a.session,req.Id,0,data.AsSpan(0,512))).Count(x=>x!=null);
        check(race==1&&p.TransferStatus(a.session,req.Id)==null,"concurrent replay: at most one append then fail closed");
        req=Offer(a.session)!;p.ApproveTransfer(req.Id);
        Parallel.Invoke(()=>p.TransferChunk(a.session,req.Id,0,data.AsSpan(0,512)),()=>p.Revoke(a.id));
        check(p.TransferStatus(a.session,req.Id)==null&&p.TransferList().Length==0,"revoke/upload race always ends without job");
        var full=new Pairing(clock,true);var grants=Enumerable.Range(0,Pairing.Limit).Select(i=>Pair(full,"Lab "+i)).ToArray();
        foreach(var g in grants)check(full.RequestTransfer(g.session,SyntheticTransferLab.Name,size,sha,SyntheticTransferLab.MediaType)!=null,"one bounded job in grant");
        check(full.TransferList().Length==Pairing.Limit && full.InviteCode()==null,"global job/grant bound");

    }
}
