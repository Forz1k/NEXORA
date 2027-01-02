using Nexora.Core;

internal static class BenchmarkLabChecks
{
    private static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    private static (HubRecord A, HubRecord B, HubFrameWindow X, HubFrameWindow Y, Guid Scope) Fixture()
    {
        var start = new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        var a = new HubRecord(Guid.NewGuid(),"Game",start,600,550,HubEnd.NoLongerRunning);
        var b = new HubRecord(Guid.NewGuid(),"Game",start.AddMinutes(20),660,600,HubEnd.NoLongerRunning);
        var x = new HubFrameWindow(Guid.NewGuid(),start.AddSeconds(100),1800,30,45,null,70,2,[],1,2,2);
        var y = new HubFrameWindow(Guid.NewGuid(),b.StartUtc.AddSeconds(120),2160,30,54,null,85,3,[],0,0,0);
        return (a,b,x,y,Guid.NewGuid());
    }

    internal static void Run(string _)
    {
        var (a,b,x,y,scope) = Fixture();
        HubRecord[] history = [a,b];
        HubFrameReport[] reports = [new(a.Id,[x]),new(b.Id,[y])];
        GameScopeReceipt[] receipts = [new(a.Id,scope),new(b.Id,scope)];
        var ka = new BenchmarkWindowKey(a.Id,x.Key); var kb = new BenchmarkWindowKey(b.Id,y.Key);
        var left = BenchmarkLab.Resolve(ka,history,reports,receipts);
        var right = BenchmarkLab.Resolve(kb,history,reports,receipts);
        Require(left != null && right != null,"explicit windows in long sessions qualify");
        var l=left!; var r=right!;
        Require(BenchmarkLab.Compare(l,r,false).Block == BenchmarkBlock.Conditions,"consent gate");
        var cmp = BenchmarkLab.Compare(l,r,true);
        Require(cmp.Block == BenchmarkBlock.None && cmp.Pair != null,"valid A/B");
        var m = cmp.Pair!;
        Require(m.MeanFps == new BenchmarkMetric(60,72) && Math.Abs(m.MeanFps.Percent!.Value-20)<1e-9,"mean FPS by interval count and seconds");
        Require(Math.Abs(m.MeanMs.A-1000d/60)<1e-9 && Math.Abs(m.MeanMs.Percent!.Value+100d/6)<1e-9,"inverse frame time");
        Require(m.Low1 == new BenchmarkMetric(45,54) && m.Low01 == null,"preserve original tails, no aggregate substitution");
        Require(m.SlowSeconds == new BenchmarkMetric(2,0) && m.Hitches == new BenchmarkMetric(2,0),"descriptive events");
        Require(new BenchmarkMetric(0,10).Percent == null,"zero denominator");
        Require(BenchmarkLab.Compare(l,r with { Scope=Guid.NewGuid() },true).Block == BenchmarkBlock.Scope,"same name not scope");
        Require(BenchmarkLab.Compare(r,l,true).Block == BenchmarkBlock.Order && BenchmarkLab.Compare(l,l,true).Block == BenchmarkBlock.Order,"same/reversed session");
        Require(BenchmarkLab.Compare(l,r with { Record=b with { StartUtc=a.StartUtc.AddSeconds(100) }, Window=y with { EndUtc=a.StartUtc.AddSeconds(220) } },true).Block == BenchmarkBlock.Order,"overlapping sessions");
        Require(BenchmarkLab.Compare(l,r with { Window=y with { Seconds=26 } },true).Block == BenchmarkBlock.Duration,"duration tolerance");
        Require(BenchmarkLab.Compare(l,r with { Window=y with { Seconds=27 } },true).Block == BenchmarkBlock.None,"inclusive duration tolerance");
        Require(BenchmarkLab.Compare(l,r with { Window=y with { Low1=null } },true).Pair?.Low1 == null,"missing low stays missing");
        Require(BenchmarkLab.Resolve(ka,history,reports,[]) == null,"missing scope");
        Require(BenchmarkLab.Resolve(ka,history,reports,[..receipts,receipts[0]]) == null,"ambiguous scope");
        Require(BenchmarkLab.Resolve(ka,history,[reports[1]],receipts) == null,"pruned baseline");
        Require(BenchmarkLab.Resolve(ka,[a with { End=HubEnd.ObservationStopped },b],reports,receipts) == null,"unqualified end");
        Require(BenchmarkLab.Resolve(ka,[a with { ForegroundSeconds=5 },b],reports,receipts) == null,"foreground too short");
        Require(BenchmarkLab.Resolve(ka,history,[new(a.Id,[x with { Excluded=100 }]),reports[1]],receipts) == null,"excluded fraction");
        Require(BenchmarkLab.Resolve(ka,history,[new(a.Id,[x with { Frames=299,Low1=null }]),reports[1]],receipts) == null,"insufficient frames");
        Require(BenchmarkLab.Resolve(ka,history,[new(a.Id,[x with { EndUtc=a.StartUtc.AddSeconds(5) }]),reports[1]],receipts) == null,"outside session");
        Require(BenchmarkLab.Resolve(ka,history,[new(a.Id,[x,x]),reports[1]],receipts) == null,"duplicate window");
        Require(BenchmarkLab.Resolve(ka,history,[reports[0],new(b.Id,[y with { Key=x.Key }])],receipts) == null,"window identity shared across sessions");
    }

    internal static void RunMachine(string _)
    {
        var (a,b,x,y,scope) = Fixture();
        var l=new BenchmarkWindow(a,x,scope); var r=new BenchmarkWindow(b,y,scope);
        MachineSummary A = new(a.Id,0,0,null,[new(HubSensor.CpuPercent,20,10,80,60),new(HubSensor.GpuBusyPercent,20,20,90,60)]);
        MachineSummary B = new(b.Id,0,0,null,[new(HubSensor.CpuPercent,19,15,70,58)]);
        var p=BenchmarkLab.Machine(l,r,[A,B],HubSensor.CpuPercent);
        Require(p.ComparableCoverage && p.A?.Peak==80 && p.B?.Peak==70,"real peaks with close coverage");
        p=BenchmarkLab.Machine(l,r,[A,B],HubSensor.GpuBusyPercent);
        Require(p.A?.Peak==90 && p.B==null && !p.ComparableCoverage,"missing GPU is not zero");
        var sparse=B with { Metrics=[new(HubSensor.CpuPercent,2,0,0,1)] };
        p=BenchmarkLab.Machine(l,r,[A,sparse],HubSensor.CpuPercent);
        Require(p.B?.Peak==0 && !p.ComparableCoverage,"measured zero is distinct; sparse coverage");
        p=BenchmarkLab.Machine(l,r,[A,A,B],HubSensor.CpuPercent);
        Require(p.A==null && !p.ComparableCoverage,"ambiguous machine receipt");
        p=BenchmarkLab.Machine(l,r,[A,B with { Metrics=[new(HubSensor.CpuPercent,100,0,100,700)] }],HubSensor.CpuPercent);
        Require(p.B==null && !p.ComparableCoverage,"machine coverage exceeds session");
        p=BenchmarkLab.Machine(l,r,[A,B with { Metrics=[new(HubSensor.CpuPercent,19,0,double.NaN,58)] }],HubSensor.CpuPercent);
        Require(p.B==null && !p.ComparableCoverage,"invalid machine metric");
    }
}
