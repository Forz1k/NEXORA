#if NEXORA_GAMING_MACHINE_QA
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow
{
    // Test build only; no override of Win10, production opt-in or safe-mode gates. Read the
    // runner only while our own synthetic QA window is foreground; never inspect another window.
    internal async Task VerifyMachineSummaryForSmokeAsync(string output){
        var runner=Environment.GetEnvironmentVariable("RUNNER_TEMP")??"";
        var destination=new DirectoryInfo(output);
        if(!safeMode||CanEditGames||recordMachine.IsEnabled||!Path.IsPathFullyQualified(runner)||
            destination.Parent?.FullName.TrimEnd('\\')!=Path.GetFullPath(runner).TrimEnd('\\')||!destination.Name.StartsWith("gaming-machine-own-",StringComparison.Ordinal)||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA"||Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push"||
            Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/feature/gaming-hub-v7-frame-chart")throw new InvalidDataException("MACHINE_QA_SCOPE");
        using var own=Process.GetCurrentProcess();var g=new GameProcessGeneration(own.Id,own.StartTime.ToUniversalTime().ToFileTimeUtc());
        Activate();await Task.Delay(250);
        if(!GameProcessProbe.IsSameForegroundGeneration(g)||GameProcessProbe.IsSameForegroundGeneration(new(g.Pid,g.CreationFileTime-1)))throw new InvalidDataException("MACHINE_QA_FOREGROUND");
        var start=DateTimeOffset.UtcNow;long origin=Environment.TickCount64;var cap=new MachineCapture(origin);var readings=new List<object>();
        for(int i=0;i<5;i++){
            if(!GameProcessProbe.IsSameForegroundGeneration(g))throw new InvalidDataException("MACHINE_QA_LEFT_FOREGROUND");
            var c=ReadOnlySystemCounters.Cpu(null);var m=ReadOnlySystemCounters.MemoryObservation(null);
            long now=Environment.TickCount64;AcceptMachineSystem(cap,c,m,now);
            var gpu=await ProcessLoad.SharedGpu.Read().WaitAsync(TimeSpan.FromSeconds(4));now=Environment.TickCount64;
            if(!GameProcessProbe.IsSameForegroundGeneration(g))throw new InvalidDataException("MACHINE_QA_LEFT_FOREGROUND");
            AcceptMachineGpu(cap,gpu,now);
            readings.Add(new{cpu_tick=c.Tick-origin,cpu=c.Value,memory_tick=m.Tick-origin,used_mib=m.Value is {} mem?(double?)((mem.Total-mem.Available)/1048576d):null,gpu_tick=gpu.Tick-origin,
                gpu_usage=gpu.Value.Usage,gpu_temperature=gpu.Value.TemperatureC,gpu_watts=gpu.Value.BoardWatts,gpu_mhz=gpu.Value.GraphicsMHz,gpu_used_bytes=gpu.Value.UsedBytes,gpu_total_bytes=gpu.Value.CapacityBytes});
            if(i<4)await Task.Delay(3200);
        }
        var id=Guid.NewGuid();var summary=cap.ToSummary(id);
        if(!MachineCapture.Valid(summary)||!summary.Metrics.Any(v=>v.Sensor==HubSensor.CpuPercent&&v.Samples>=3)||
            !summary.Metrics.Any(v=>v.Sensor==HubSensor.RamUsedMiB&&v.Samples>=2&&v.Maximum>0))throw new InvalidDataException("MACHINE_QA_CPU_RAM_COVERAGE");
        var record=new HubRecord(id,"Собственное окно · стенд Windows",start,(int)((Environment.TickCount64-origin)/1000),0,HubEnd.ObservationStopped);
        var fixture=new GameLibraryStore(Path.Combine(output,"disposable-machine-report"));fixture.SaveHubHistory([record]);fixture.SaveMachineHistory([summary],[record]);
        var old=savedHub;var saved=hardwareSaved;try{
            savedHub=fixture.LoadHubHistory();hardwareSaved=fixture.LoadMachineHistory();
            GamingNav.IsChecked=true;hubSection.IsExpanded=true;RenderHubHistory();hubPast.SelectedIndex=0;
            reportDetails.IsExpanded=true;RefreshSessionReport();UpdateLayout();hardwareReceipt.BringIntoView();UpdateLayout();
            if(!hardwareReceipt.IsVisible||!hardwareReceipt.Text.Contains("CPU всего ПК")||!hardwareReceipt.Text.Contains("RAM всего ПК")||recordMachine.IsEnabled)
                throw new InvalidDataException("MACHINE_QA_REPORT_COMPONENT");
            if(!FormatHubExport(true).Contains("nvml0_peak_board_watts")||!FormatHubExport(false).Contains("RamUsedMiB"))
                throw new InvalidDataException("MACHINE_QA_EXPORT");
            CaptureWindow(Path.Combine(output,"gaming-machine-report.png"));
            var data=new{schema=1,scope="Synthetic own WPF HWND; real global GetSystemTimes/GlobalMemoryStatusEx; optional NVML ordinal 0, not game usage.",
                foreground_confirmed=true,wrong_generation_refused=true,ordinary_profile_gate_unchanged=true,physical=false,readings,
                metrics=summary.Metrics.Select(s=>new{metric=s.Sensor.ToString(),count=s.Samples,min=s.Minimum,max=s.Maximum,sampled_seconds=s.SampledSeconds})};
            File.WriteAllText(Path.Combine(output,"gaming-machine-receipt.json"),JsonSerializer.Serialize(data));
        }finally{savedHub=old;hardwareSaved=saved;reportDetails.IsExpanded=false;hubSection.IsExpanded=false;RenderHubHistory();RefreshSessionReport();}
    }
}
#endif
