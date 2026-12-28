using Nexora.Connect;
// Test CLI emits only the locally rendered built-in page, no listener, certificates,
// profiles or credentials. Used by the isolated offline visual fixture.
if(args is ["--print-connect-local-html"])
{
    using var resource=typeof(Pairing).Assembly.GetManifestResourceStream("Nexora.Connect.Web.index.html")!;
    using var reader=new StreamReader(resource);
    Console.OutputEncoding=new System.Text.UTF8Encoding(false);
    Console.Write(ConnectPage.Render(reader.ReadToEnd(),false));return;
}
if(args is ["--owner-panel-ui-fixture"])
{
    if(!OperatingSystem.IsWindows())throw new InvalidOperationException("Windows fixture required.");
    await OwnerSetupChecks.PanelUi();return;
}
if(args is ["--owner-setup-ui-fixture",var expectedSetup])
{
    if(!OperatingSystem.IsWindows())throw new InvalidOperationException("Windows fixture required.");
    await OwnerSetupChecks.Ui(expectedSetup);return;
}
if(args is ["--owner-bind-ui-fixture",var expectedBind])
{
    if(!OperatingSystem.IsWindows())throw new InvalidOperationException("Windows fixture required.");
    await OwnerSetupChecks.BindUi(expectedBind);return;
}
if(args is ["--owner-setup-ca-fixture",var setupRoot,var setupCase])
{
    if(!OperatingSystem.IsWindows())throw new InvalidOperationException("Windows fixture required.");
    OwnerSetupChecks.Read(setupRoot,setupCase);return;
}
if(args is ["--owned-publication-fixture"])
{
    PublicationChecks.Run();return;
}
if(args is ["--owner-qr-fixture",var raw]&&int.TryParse(raw,out int port)&&port is >=1 and <=65535)
{
    var qr=PairingQr.Create(System.Net.IPAddress.Loopback,port)!;
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(qr));return;
}
var clock=new Fake();var p=new Pairing(clock);int count=0;
void Check(bool ok,string name){if(!ok)throw new Exception("FAIL "+name);Console.WriteLine("PASS "+name);count++;}
var c=p.InviteCode()!;var b=p.Begin(c,"Test")!.Value;
Check(p.Begin(c,"Another")==null,"one-use invitation");
Check(!p.Approve("unrelated") && p.Claim(b.Ticket).Status=="waiting","owner decision required");
Check(p.Claim(new string('F',64)).Status=="invalid","claim proof bound");
Check(p.Approve(b.Id) && !p.Approve(b.Id),"one approval");
var token=p.Claim(b.Ticket).Session!;
Check(p.Claim(b.Ticket).Status=="invalid" && p.Status(token)=="Test","one claim");
Check(p.Status(b.Ticket)==null && !p.Disconnect(b.Ticket),"phase separated credentials");
Check(p.Cancel(b.Ticket)&&p.Status(token)==null,"cancel after claim revokes lost response");
c=p.InviteCode()!;clock.Advance(90);Check(p.Begin(c,"Test")==null,"invitation expiration");
c=p.InviteCode()!;b=p.Begin(c,"Test")!.Value;clock.Advance(90);Check(!p.Approve(b.Id)&&p.Claim(b.Ticket).Status=="invalid","pending expiration");
c=p.InviteCode()!;b=p.Begin(c,"Test")!.Value;p.Approve(b.Id);token=p.Claim(b.Ticket).Session!;clock.Advance(900);Check(p.Status(token)==null,"session hard expiry");
c=p.InviteCode()!;var wrong=c=="00000000"?"00000001":"00000000";for(int i=0;i<5;i++)p.Begin(wrong,"Test");Check(p.Begin(c,"Test")==null,"5 wrong codes disable invite");
c=p.InviteCode()!;var c2=p.InviteCode()!;Check(c==c2||p.Begin(c,"Test")==null,"replace invite");
b=p.Begin(c2,"Test")!.Value;p.InviteCode();Check(!p.Approve(b.Id),"replace pending request");
for(int i=0;i<Pairing.Limit;i++){c=p.InviteCode()!;b=p.Begin(c,"Test")!.Value;p.Approve(b.Id);_ =p.Claim(b.Ticket);}
Check(p.List().Length==4&&p.InviteCode()==null,"device limit");
Check(p.Revoke(b.Id)&&p.List().Length==3&&p.InviteCode()!=null,"owner revoke restores capacity");
Check(!Pairing.ValidLabel("А\nB")&&!Pairing.ValidLabel("label<")&&Pairing.ValidLabel("Пульт-1"),"bounded display label");
var parallel=new Pairing(clock);var req=parallel.Begin(parallel.InviteCode()!,"Pair")!.Value;parallel.Approve(req.Id);
var winners=Enumerable.Range(0,8).AsParallel().Select(_=>parallel.Claim(req.Ticket)).Count(r=>r.Status=="connected");
Check(winners==1&&parallel.List().Length==1,"concurrent claim grants exactly one session");
var panelClock=new Fake();
var panelState=new Pairing(panelClock);
var panelCode=panelState.InviteCode()!;
Check(panelState.OwnerSnapshot() is {InviteSeconds:90,Rows.Length:0},"owner view invite no credentials");
var panelRequest=panelState.Begin(panelCode,"Synthetic device")!.Value;
var panelRow=panelState.OwnerSnapshot().Rows.Single();
Check(panelRow.Phase==Pairing.OwnerPhase.Request&&panelRow.Label=="Synthetic device"&&panelRow.Seconds==90,"owner row exact pending peer");
Check(panelState.OwnerApprove(panelRow)&&!panelState.OwnerApprove(panelRow),"owner approval single use");
var panelSession=panelState.Claim(panelRequest.Ticket).Session!;
var deviceRow=panelState.OwnerSnapshot().Rows.Single();
Check(deviceRow.Phase==Pairing.OwnerPhase.Connected&&!panelState.OwnerRevoke(panelRow),"stale pending selection cannot revoke newer live row");
panelState.InviteCode(); var pending2=panelState.Begin(panelState.InviteCode()!,"Another")!.Value;
var newer=panelState.OwnerSnapshot().Rows.First();
panelState.OwnerCancelUnclaimed();
Check(panelState.Claim(pending2.Ticket).Status=="invalid"&&panelState.Status(panelSession)=="Synthetic device","closing owner UI cancels pending only");
Check(!panelState.OwnerApprove(newer)&&!panelState.OwnerRevoke(newer),"stale cleared rows denied");
panelClock.Advance(899);
Check(panelState.OwnerSnapshot().Rows.Single().Seconds==1,"owner monotonic grant countdown");
panelClock.Advance(1);
Check(panelState.OwnerSnapshot().Rows.Length==0&&!panelState.OwnerRevoke(deviceRow),"owner grant expiry closed");
var another=panelState.Begin(panelState.InviteCode()!,"Fresh")!.Value;
Check(panelState.OwnerApprove(panelState.OwnerSnapshot().Rows.Single()),"new owner grant explicit");
string fresh=panelState.Claim(another.Ticket).Session!;
panelState.InviteCode();panelState.OwnerRevokeAll();
Check(panelState.Status(fresh)==null&&panelState.OwnerSnapshot() is {Rows.Length:0,InviteSeconds:0},"explicit revoke-all clears grants and invite");
MonitorChecks.Run(Check);
TransferChecks.Run(Check);
PublicationChecks.BoundaryFilters(Check);
OwnerSetupChecks.Run(Check);
PreviewChecks.Run(Check);
LanChecks.Run(Check);
QrChecks.Run(Check);
Console.WriteLine($"TOTAL {count}");
class Fake:TimeProvider{long time;public override long TimestampFrequency=>1;public override long GetTimestamp()=>time;public void Advance(int secs)=>time+=secs;}
