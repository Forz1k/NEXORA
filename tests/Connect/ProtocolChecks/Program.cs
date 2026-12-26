using Nexora.Connect;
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
MonitorChecks.Run(Check);
TransferChecks.Run(Check);
LanChecks.Run(Check);
QrChecks.Run(Check);
Console.WriteLine($"TOTAL {count}");
class Fake:TimeProvider{long time;public override long TimestampFrequency=>1;public override long GetTimestamp()=>time;public void Advance(int secs)=>time+=secs;}
