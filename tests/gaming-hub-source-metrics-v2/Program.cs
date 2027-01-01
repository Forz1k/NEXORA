using Nexora.App;
static void check(bool b){if(!b)throw new Exception("Reader invariant failed");}
static void rejects(Action f){try{f();}catch(InvalidDataException){return;}throw new Exception("Expected rejection");}
const string row="NexoraSyntheticPresent.exe,221,0xF00,DXGI,0,0,0,Composed: Flip,Application,888888,20.0000,19.0000,1.0000,0.0000,20.0000,NA,NA,NA";
PresentV2Fixture table(){var t=new PresentV2Fixture(221);t.Add(PresentV2Fixture.Header);return t;}
var p=table();p.Add(row);
check(p.Rows.Count==1 && p.Rows[0].DisplayedMs==20 && p.Rows[0].ToDisplayMs==0);
var q=table();q.Add(row.Replace("0.0000,20.0000,NA","NA,NA,NA"));check(q.Rows[0].DisplayedMs==null && q.Rows[0].ToDisplayMs==null);
rejects(()=>new PresentV2Fixture(221).Add(PresentV2Fixture.Header.Replace("CPUStartQPC","TimeInSeconds")));
foreach(string invalid in new[]{row.Replace("221,","222,"),row.Replace("NexoraSyntheticPresent","other"),row.Replace("0xF00","0x0"),row.Replace("Application,888","other,888"),
 row.Replace("888888","0"),row.Replace("20.0000,19.0000","8.0000,19.0000"),row.Replace("0.0000,20.0000,NA","NA,20.0000,NA"),
 row.Replace("0.0000,20.0000,NA","-1,20.0000,NA")})rejects(()=>table().Add(invalid));
rejects(()=>p.Add(row));rejects(()=>p.Add(row.Replace("0xF00","0xF01").Replace("888888","888889")));
rejects(()=>p.Complete([]));
try{new PresentV2Fixture(221).Complete([(1,true),(2,true)]);throw new Exception("No header should fail");}
catch(InvalidDataException e){check(e.Message=="v2-stdout-empty-at-clean-eof");}
check(p.SawHeader && p.CompleteLines==4 && p.Rows.Count==1);
Console.WriteLine("v2 fixture reader: positive zero, missing, source schema/resource/clock/identity and ambiguity rejection passed");
var d=new PresentV2Fixture(221,"v1-display");d.Add(PresentV2Fixture.V1DisplayHeader);
d.Add("NexoraSyntheticPresent.exe,221,0xF00,DXGI,0,0,0,1.234,0.1,21.0,0,Composed: Flip,0,0,0,0,888888");
check(d.ProbeRows.Count==1 && d.ProbeRows[0].PresentMs==21 && d.ProbeRows[0].CpuFrameMs==null && d.ProbeRows[0].DisplayIntervalMs==0);
var v=new PresentV2Fixture(221,"v2-no-frame-type");v.Add(PresentV2Fixture.V2NoFrameTypeHeader);
v.Add(row.Replace("Application,888","888"));
check(v.ProbeRows.Count==1 && v.ProbeRows[0].CpuFrameMs==20 && v.ProbeRows[0].PresentMs==null);
rejects(()=>v.Add(row.Replace("Application,888","888")));
rejects(()=>new PresentV2Fixture(221,"v1-display").Add(PresentV2Fixture.Header));
Console.WriteLine("Display differential reader checks passed");
