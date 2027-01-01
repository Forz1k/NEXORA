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
            Environment.GetEnvironmentVariable("GITHUB_REF") is not ("refs/heads/feature/gaming-hub-v7-frame-chart" or "refs/heads/feature/gaming-hub-v9-profile-insights"))throw new InvalidDataException("MACHINE_QA_SCOPE");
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
            var geometry=new List<object>();
            void Shot(string file,bool dark){
                if(dark)DarkTheme.IsChecked=true;else LightTheme.IsChecked=true;UpdateLayout();
                PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset+hardwareReceipt.TranslatePoint(new Point(),PageScroll).Y-84);UpdateLayout();
                var top=hardwareReceipt.TranslatePoint(new Point(),PageScroll).Y;var bottom=top+hardwareReceipt.ActualHeight;
                if(top<0||bottom>PageScroll.ActualHeight-1||hardwareReceipt.ActualWidth<180)throw new InvalidDataException("MACHINE_QA_VIEWPORT_CLIP");
                geometry.Add(new{file,top,bottom,viewport=PageScroll.ActualHeight,width=hardwareReceipt.ActualWidth,window_width=ActualWidth,window_height=ActualHeight});
                CaptureWindow(Path.Combine(output,file));
            }
            bool darkWas=DarkTheme.IsChecked==true;double wasW=Width,wasH=Height;
            try{
                DarkTheme.IsChecked=true;hubPast.ScrollIntoView(hubPast.Items[0]);UpdateLayout();
                if(ReferenceEquals(hubPast.ItemContainerStyle,FindResource("ReferenceListRow"))==false || hubPast.ItemContainerGenerator.ContainerFromIndex(0) is not System.Windows.Controls.ListBoxItem item||
                   !item.IsSelected||hubPast.SelectedItem==null)throw new InvalidDataException("MACHINE_QA_SELECTION_THEME");
                var current=item.Content?.ToString()??"";
                if(!current.Contains("Собственное окно")||item.Foreground is not System.Windows.Media.SolidColorBrush fg||
                    item.Background is not System.Windows.Media.SolidColorBrush bg)throw new InvalidDataException("MACHINE_QA_SELECTION_CONTENT");
                static double Luma(System.Windows.Media.Color c){static double Linear(byte b){double s=b/255d;return s<=0.04045?s/12.92:Math.Pow((s+.055)/1.055,2.4);}return .2126*Linear(c.R)+.7152*Linear(c.G)+.0722*Linear(c.B);}
                double hi=Luma(fg.Color),lo=Luma(bg.Color),contrast=(Math.Max(hi,lo)+.05)/(Math.Min(hi,lo)+.05);
                item.BringIntoView();UpdateLayout();double itemTop=item.TranslatePoint(new Point(),PageScroll).Y;
                if(contrast<4.5||itemTop<0||itemTop+item.ActualHeight>PageScroll.ActualHeight)throw new InvalidDataException("MACHINE_QA_SELECTION_CONTRAST");
                geometry.Add(new{file="gaming-machine-selected.png",contrast,itemTop,item.ActualHeight,viewport=PageScroll.ActualHeight});
                CaptureWindow(Path.Combine(output,"gaming-machine-selected.png"));
                Shot("gaming-machine-report.png",true);Shot("gaming-machine-light.png",false);Width=760;Height=620;Shot("gaming-machine-compact.png",true);
            }finally{Width=wasW;Height=wasH;if(darkWas)DarkTheme.IsChecked=true;else LightTheme.IsChecked=true;UpdateLayout();}
            var data=new{schema=1,scope="Synthetic own WPF HWND; real global GetSystemTimes/GlobalMemoryStatusEx; optional NVML ordinal 0, not game usage.",
                foreground_confirmed=true,wrong_generation_refused=true,ordinary_profile_gate_unchanged=true,physical=false,geometry,readings,
                metrics=summary.Metrics.Select(s=>new{metric=s.Sensor.ToString(),count=s.Samples,min=s.Minimum,max=s.Maximum,sampled_seconds=s.SampledSeconds})};
            File.WriteAllText(Path.Combine(output,"gaming-machine-receipt.json"),JsonSerializer.Serialize(data));
        }finally{savedHub=old;hardwareSaved=saved;reportDetails.IsExpanded=false;hubSection.IsExpanded=false;RenderHubHistory();RefreshSessionReport();}
    }
}
#endif
