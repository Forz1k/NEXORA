using Nexora.Core;
internal static class GamingReportChecks
{
    internal static void Run(string root)
    {
        GamingSmartEventChecks.Run();
        static void Check(bool success,string label){if(!success)throw new Exception(label);}
        var ms=new List<PresentMonAcceptedInterval>();long at=0;
        void Add(int frames,int dt,int run=0){for(int i=0;i<frames;i++){at+=dt;ms.Add(new(at,dt,run));}}
        Add(800,10);Add(150,30);Add(400,10); // 8s baseline -> ~4.5s slow -> recovery
        Add(99,10,1);Add(1,100,1); // new focus region cannot inherit a baseline
        var f=new PresentMonFrameSummary(1000d*ms.Count/at,33.3,null,100,ms.Count,at/1000d,4,[],[]){Accepted=ms,QpcFrequency=1000};
        var a=HubFrameAnalysis.From(f,DateTimeOffset.UtcNow);
        Check(a.Marks is {Length:2} marks && marks[0].Kind==FrameIncident.SlowBegan && marks[1].Kind==FrameIncident.SlowEnded && marks[1].AtMs>marks[0].AtMs,"raw change points");
        Check(a.SlowRuns==1&&a.SlowSeconds is >=3 and <=6&&a.RepeatedHitches==0,"sustained and recovered episode");
        var b=a with{Key=Guid.NewGuid(),Frames=a.Frames/2,Seconds=a.Seconds/3};
        var(mean,sec)=HubFrameAnalysis.Weighted([a,b]);
        Check(Math.Abs(mean-(a.Frames+b.Frames)/(a.Seconds+b.Seconds))<1e-8&&sec==a.Seconds+b.Seconds,"weighted measured FPS, not arithmetic means");
        a=a with{Trend=[new(1150,18.75),new(2878,20.1)]};
        Check(!HubFrameAnalysis.Valid(a with{Trend=[new(900,10),new(899,20)]})&&!HubFrameAnalysis.Valid(a with{Low1=double.NaN}),"bad trend or metric passed");
        var store=new GameLibraryStore(root);var id=Guid.NewGuid();var rr=new HubFrameReport(id,[a]);
        Check(store.LoadFrameReports().Length==0,"unexpected report");store.SaveFrameReports([rr]);
        var read=store.LoadFrameReports();Check(read.Single().Session==id&&read[0].Windows[0].Trend.SequenceEqual(a.Trend),"report roundtrip");
        Check(read[0].Windows[0].Marks!.SequenceEqual(a.Marks!),"numeric timeline persisted");
        string timeline=Path.Combine(root,"gaming-hub-frame-events-v1.json");string good=File.ReadAllText(timeline);
        var edit=System.Text.Json.Nodes.JsonNode.Parse(good)!;var changed=edit["Windows"]![0]!["Events"]![0]!;
        changed["Kind"]=(int)FrameIncident.HitchCluster;File.WriteAllText(timeline,edit.ToJsonString());
        var unavailable=store.LoadFrameReports().Single().Windows.Single();Check(unavailable.Marks==null&&unavailable.SlowRuns==a.SlowRuns,"incoherent optional sidecar substituted a real event");
        File.WriteAllText(timeline,good);
        Check(!HubFrameAnalysis.CoherentMarks(a,a.Marks!,1000),"event forced beyond observed endpoint");
        var canonical=File.ReadAllText(Path.Combine(root,"gaming-hub-frame-windows-v1.json"));Check(!canonical.Contains("Marks")&&!canonical.Contains("AtMs"),"legacy v1 index accidentally expanded");
        Check(!HubFrameAnalysis.Valid(a with{Marks=[new(7,FrameIncident.SlowBegan),new(6,FrameIncident.SlowEnded)]}),"chronology");
        bool denied=false;try{store.SaveFrameReports([rr,rr]);}catch(InvalidDataException){denied=true;}
        Check(denied&&store.LoadFrameReports().Single().Session==id,"duplicate or damaged prior");
        store.SaveFrameReports([]);Check(store.LoadFrameReports().Length==0,"report clear");
        ms.Clear();at=0;Add(400,10);Add(268,15);Add(140,22);
        var evenBaseline=HubFrameAnalysis.From(f with{Frames=ms.Count,CoveredSeconds=at/1000d,Accepted=ms},DateTimeOffset.UtcNow);
        Check(evenBaseline.SlowRuns==1,"even baseline median must average 10 and 15 ms, not use upper 15 ms");
        var ms2=new List<PresentMonAcceptedInterval>();at=0;
        for(int i=0;i<1100;i++){int dt=i is 850 or 900 or 950?105:10;at+=dt;ms2.Add(new(at,dt,0));}
        var hitch=HubFrameAnalysis.From(f with{Frames=ms2.Count,CoveredSeconds=at/1000d,Accepted=ms2},DateTimeOffset.UtcNow);
        Check(hitch.RepeatedHitches==1&&hitch.SlowRuns==0,"repeated hitches/coalescing");
    }
}
