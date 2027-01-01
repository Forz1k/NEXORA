using Nexora.Core;
using System.Text.Json;
internal static class LongFrameHistoryChecks{
    internal static int Replay(string source){
        var info=new FileInfo(source);if(!info.Exists||info.Length!=107254||(info.Attributes&FileAttributes.ReparsePoint)!=0)return 2;
        byte[] bytes=File.ReadAllBytes(info.FullName);
        if(!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).Equals("60EA4B71B1CFBC216FBEFE40028F464CA7079C322697020CD5D30ADB9145C67F",StringComparison.Ordinal))return 2;
        using var d=JsonDocument.Parse(bytes);var v=d.RootElement.GetProperty("totals").Deserialize<StreamFrameTotals>();
        if(!d.RootElement.GetProperty("passed").GetBoolean()||!d.RootElement.GetProperty("full").GetBoolean()||v==null)return 2;
        // Diagnostic 600s natural end. This is a known source for storage replay, not an ordinary capture or actual game.
        var id=Guid.NewGuid();var r=LongFrameReceipt.From(id,v,"lease-limit");
        if(r==null||r.Frames!=26097||r.Excluded!=737||r.MeterWindows!=573)return 2;
        var p=Path.Combine(Path.GetTempPath(),"nx-gh-long-replay-"+id.ToString("N"));
        try{
            var s=new GameLibraryStore(p);var row=new HubRecord(id,"Diagnostic own WARP replay only",DateTimeOffset.UtcNow,600,583,HubEnd.ObservationStopped);
            s.SaveHubHistory([row]);s.ReconcileLongFrames([r],[row]);
            var saved=new GameLibraryStore(p).ReadLongFrames().Single();
            if(saved!=r||!LongFrameReceipt.Csv(saved).StartsWith("26097,583.766479,44.70452,23.364788,7.394113,",StringComparison.Ordinal))return 2;
            s.ReconcileLongFrames([],[],[row]);s.SaveHubHistory([]);if(new GameLibraryStore(p).ReadLongFrames().Length!=0)return 2;
            Console.WriteLine(JsonSerializer.Serialize(new{scope="REPLAY of authentic 600s diagnostic own-WARP aggregate, not a physical game or E10 ordinary proof",
                source_bytes=bytes.Length,record_written=true,fresh_store_equal=true,cleared=true,frames=r.Frames,coverage=r.Seconds,mean=r.Mean,low1=r.Low1,low01=r.Low01,peak=r.MaxWindow}));
            return 0;
        }finally{if(Directory.Exists(p))Directory.Delete(p,true);}
    }
    internal static void Run(){
        static void Need(bool b,string e){if(!b)throw new Exception("long-window: "+e);}
        static void Rejected(Action f){try{f();}catch(Exception e)when(e is InvalidDataException or IOException or JsonException){return;}throw new Exception("invalid source accepted");}
        var guid=Guid.NewGuid();
        var session=new HubRecord(guid,"D3D11 test",DateTimeOffset.UtcNow,803,780,HubEnd.NoLongerRunning);
        // Live report validation is re-used by the local store. A missing value is not a zero.
        var raw=new StreamFrameTotals(18000,11,360,50,45,28,58,345);
        var r=LongFrameReceipt.From(guid,raw,"lease-limit-observed-prefix")!;
        Need(r!=null&&r.Frames==18000&&r.End==LongEnd.LeaseCeiling&&r.ObservedPrefix&&r.Mean==50,"raw ratios and end cause");
        Need(LongFrameReceipt.From(guid,raw,"cancelled")==null&&LongFrameReceipt.From(guid,raw with{AveragePresentFps=120},"lease-limit")==null,"unauthorised/inconsistent source");
        Need(!LongFrameReceipt.Valid(r! with{Seconds=602})&&!LongFrameReceipt.Valid(r! with{Excluded=999000})&&
            !LongFrameReceipt.Valid(r! with{Low1=70})&&!LongFrameReceipt.Valid(r! with{Low01=49})&&
            !LongFrameReceipt.Valid(r! with{Low01=double.NaN})&&!LongFrameReceipt.Valid(r! with{MaxWindow=null}),"boundary/low hierarchy");
        var minimal=LongFrameReceipt.From(guid,new(200,0,4,50,null,null,51,3),"foreground-ended");
        Need(!LongFrameReceipt.Valid(r! with{Frames=299,Low01=null})&&!LongFrameReceipt.Valid(r! with{Frames=4999}),"minimum raw sample counts");
        Need(minimal is{Low1:null,Low01:null,End:LongEnd.ForegroundLost}&&LongFrameReceipt.Csv(minimal).Split(',').Length==9&&
            !LongFrameReceipt.Csv(minimal).Contains(",,0,"),"underlying short valid prefix");
        var p=Path.Combine(Path.GetTempPath(),"nx-gh-long-"+Guid.NewGuid().ToString("N"));
        try{
            var store=new GameLibraryStore(p);Need(store.ReadLongFrames().Length==0&&!Directory.Exists(p),"absent optional historical format read-only");
            store.SaveHubHistory([session]);
            store.ReconcileLongFrames([r!],[session]);var store2=new GameLibraryStore(p);
            Need(store2.ReadLongFrames().Single()==r,"fresh store sees durable record");var file=Path.Combine(p,"gaming-hub-profile-frames-v1.json");
            var bytes=File.ReadAllBytes(file);var json=File.ReadAllText(file);using var doc=JsonDocument.Parse(json);
            Need(doc.RootElement.GetProperty("Schema").GetInt32()==1&&!json.Contains("D3D11")&&!json.Contains("PID",StringComparison.OrdinalIgnoreCase)&&
                !json.Contains("path",StringComparison.OrdinalIgnoreCase)&&!json.Contains("Tick")&&!json.Contains("Start"),"allowlisted numeric record");
            Rejected(()=>store2.ReconcileLongFrames(Enumerable.Repeat(r!,41).ToArray(),[session]));
            store2.ReconcileLongFrames([r!],[session]);Need(bytes.SequenceEqual(File.ReadAllBytes(file)),"idempotence no rewrite");
            Rejected(()=>store2.ReconcileLongFrames([r! with {End=LongEnd.TargetExited}],[session]));
            using(var hold=new FileStream(Path.Combine(p,"gaming-hub-profile-frames-v1.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                Rejected(()=>store2.ReconcileLongFrames([],[session]));
            Need(bytes.SequenceEqual(File.ReadAllBytes(file)),"conflict/lock preserve");
            var next=session with{Id=Guid.NewGuid()};store.SaveHubHistory([next,session]);
            Rejected(()=>store2.ReconcileLongFrames([],[session]));
            store2.ReconcileLongFrames([r! with{Session=next.Id}],[next,session]);
            store2.ReconcileLongFrames([],[next],[next,session]);store2.SaveHubHistory([next]);Need(store.ReadLongFrames().Single().Session==next.Id,"delete only chosen receipt");
            Rejected(()=>store2.ReconcileLongFrames([r!],[next]));Need(store.ReadLongFrames().Length==1,"cannot resurrect deleted receipt");
            foreach(string corrupt in new[]{json.Replace("\"Schema\":1","\"Schema\":8"),json.Replace("\"Schema\":1","\"Schema\":1,\"Schema\":1"),json.Replace("\"Schema\":1","\"Schema\":1,\"Path\":\"blocked\""),"{",new string('x',65537)}){
                File.WriteAllText(file,corrupt);Rejected(()=>store2.ReconcileLongFrames([],[],[next]));
                Need(File.ReadAllText(file)==corrupt,"future/invalid document unchanged");
            }
            File.WriteAllBytes(file,bytes);store2.ReconcileLongFrames([],[],[next]);store2.SaveHubHistory([]);
            Need(new GameLibraryStore(p).ReadLongFrames().Length==0,"clear persisted");
            Need(!Directory.EnumerateFiles(p,"*.tmp").Any(),"atomic temp cleanup");
        }finally{if(Directory.Exists(p))Directory.Delete(p,true);}
    }
}
