using Nexora.Core;
internal static class MachineHistoryChecks
{
    internal static void Run(string root)
    {
        void Check(bool ok,string context){if(!ok)throw new InvalidOperationException(context);}
        var id=Guid.NewGuid();var cap=new MachineCapture(1000);
        cap.Read(HubSensor.RamUsedMiB,1,999,1000,1);cap.Read(HubSensor.GpuBusyPercent,null,1000,1000,0);
        Check(cap.ToSummary(id).Metrics.Length==0,"cached before scope and no substitute zero");
        cap.Read(HubSensor.RamUsedMiB,0,1000,1000,1);cap.Read(HubSensor.RamUsedMiB,50,1000,1000,1);
        cap.Read(HubSensor.RamUsedMiB,2,5000,5000,1);cap.Read(HubSensor.RamUsedMiB,999,5400,11000,1);
        cap.Read(HubSensor.RamUsedMiB,5,12000,12000,1);cap.Read(HubSensor.RamUsedMiB,4,12500,12500,2);
        cap.Suspend(13000);cap.Resume(14000);cap.ResumeGpu(14000);cap.Read(HubSensor.RamUsedMiB,90,13700,14100,2);
        cap.Read(HubSensor.RamUsedMiB,10,16000,16000,2);cap.Read(HubSensor.RamUsedMiB,20,11000,17000,2);
        var ram=cap.ToSummary(id).Metrics.Single();
        Check(ram is{Minimum:0,Maximum:10,Samples:5,SampledSeconds:4},"fresh unique sampled brackets");
        var cpu=new MachineCapture(1000);
        void C(long stamp,ulong k,ulong idle){cpu.ObserveCpu(new(stamp,new SystemCpuCounters(idle,k,0)),stamp+20);}
        C(900,1,1);C(1100,10,5);C(2100,20,10);cpu.Suspend(2500);cpu.Resume(3300);C(3200,30,10);C(3500,40,15);C(4500,50,20);
        Check(cpu.ToSummary(id).Metrics.Single() is{Samples:2,Minimum:50,Maximum:50,SampledSeconds:0},"CPU requires both endpoints in eligible scope");
        const ulong mib=1048576;var device=new MachineCapture(0);
        foreach(long t in new[]{0,4000,8000,12000})device.GpuMemory(98*mib,100*mib,t,t);
        device.GpuMemory(99*mib,100*mib,12000,12000);device.SuspendGpu(13000);device.ResumeGpu(18000);
        device.GpuMemory(100*mib,100*mib,16000,18000);device.GpuMemory(94*mib,100*mib,18000,18000);
        var high=device.ToSummary(id);Check(MachineCapture.Valid(high)&&high is{HighVramSamples:4,HighVramSampledSeconds:12,BoardCapacityMiB:100}&&high.Metrics.Single().Samples==5,"real 95% adjacent device-local samples; no coverage over suspension");
        Check(!MachineCapture.Valid(high with{HighVramSamples=20})&&!MachineCapture.Valid(high with{BoardCapacityMiB=1})&&!MachineCapture.Valid(high with{Metrics=[high.Metrics[0] with{SampledSeconds=99_000}]}),"impossible summary rejected");
        device.GpuMemory(60*mib,200*mib,20000,20000);Check(device.ToSummary(id) is{BoardCapacityMiB:null,HighVramSampledSeconds:0,HighVramSamples:0},"changing device capacity invalidates attribution");
        var dir=Directory.CreateDirectory(Path.Combine(root,"measured-hardware")).FullName;var store=new GameLibraryStore(dir);
        var record=new HubRecord(id,"Own synthetic fixture",DateTimeOffset.UtcNow,25,15,HubEnd.NoLongerRunning);
        store.SaveMachineHistory([],[]);Check(!Directory.EnumerateFiles(dir).Any(),"default has no side effects");
        store.SaveMachineHistory([high],[]);Check(!Directory.EnumerateFiles(dir).Any(),"not joined to nonexistent session");
        store.SaveMachineHistory([high],[record]);store.SaveMachineHistory([high],[record]);
        Check(store.LoadMachineHistory().Single().Metrics.Single()==high.Metrics.Single(),"idempotent roundtrip");
        store.SaveMachineHistory([],[]);Check(store.LoadMachineHistory().Length==0,"deletion leaves no summary");
        var file=Path.Combine(dir,"gaming-hub-machine-v1.json");File.WriteAllText(file,"future-unsupported");
        bool refused=false;try{store.SaveMachineHistory([high],[record]);}catch(System.Text.Json.JsonException){refused=true;}
        Check(refused&&File.ReadAllText(file)=="future-unsupported","damaged/future store preserved");
    }
}
