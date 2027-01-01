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
        if(!safeMode||CanEditGames||recordMachine.IsEnabled||deviceAlertOpt.IsEnabled||deviceAlertOpt.IsChecked==true||shareBoardReadings.IsEnabled||shareBoardReadings.IsChecked==true||!Path.IsPathFullyQualified(runner)||
            destination.Parent?.FullName.TrimEnd('\\')!=Path.GetFullPath(runner).TrimEnd('\\')||!destination.Name.StartsWith("gaming-machine-own-",StringComparison.Ordinal)||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA"||Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push"||
            Environment.GetEnvironmentVariable("GITHUB_REF") is not ("refs/heads/feature/gaming-hub-v7-frame-chart" or "refs/heads/feature/gaming-hub-v9-profile-insights" or "refs/heads/feature/gaming-hub-v11-hardware-and-reports" or "refs/heads/feature/gaming-hub-v13-device-slots"))throw new InvalidDataException("MACHINE_QA_SCOPE");
        var stages=new List<string>();var geometry=new List<object>();int countRead=0;string code="";
        void Stage(string allowed){stages.Add(allowed);File.WriteAllText(Path.Combine(output,"gaming-machine-stages.json"),JsonSerializer.Serialize(new{stages,countRead,code,geometry,viewport=PageScroll.ActualHeight,columns=reportGrid.Columns,width=ActualWidth,height=ActualHeight}));}
        try{
        Stage("scope-qualified");
        using var own=Process.GetCurrentProcess();var g=new GameProcessGeneration(own.Id,own.StartTime.ToUniversalTime().ToFileTimeUtc());
        Activate();await Task.Delay(250);
        if(!GameProcessProbe.IsSameForegroundGeneration(g)||GameProcessProbe.IsSameForegroundGeneration(new(g.Pid,g.CreationFileTime-1)))throw new InvalidDataException("MACHINE_QA_FOREGROUND");
        var start=DateTimeOffset.UtcNow;long origin=Environment.TickCount64;var cap=new MachineCapture(origin);var readings=new List<object>();
        var memoryTarget=new HubLive(Guid.NewGuid(),"Собственное окно",g,GameFocusState.Foreground,null,0,0,start,Stopwatch.GetTimestamp());
        gamingMemoryPressure.Scope(memoryTarget.Id,g,origin);
        for(int i=0;i<5;i++){
            if(!GameProcessProbe.IsSameForegroundGeneration(g))throw new InvalidDataException("MACHINE_QA_LEFT_FOREGROUND");
            var c=ReadOnlySystemCounters.Cpu(null);var m=ReadOnlySystemCounters.MemoryObservation(null);
            long now=Environment.TickCount64;AcceptMachineSystem(cap,c,m,now);
            var gpu=await ProcessLoad.SharedGpu.Read().WaitAsync(TimeSpan.FromSeconds(4));now=Environment.TickCount64;
            if(!GameProcessProbe.IsSameForegroundGeneration(g))throw new InvalidDataException("MACHINE_QA_LEFT_FOREGROUND");
            AcceptMachineGpu(cap,gpu,now);ApplyRamPressure(memoryTarget,m,now);ApplyGpuPressure(memoryTarget,gpu,now);
            var warning=gamingMemoryPressure.Current(memoryTarget.Id,g,now);
            // Real capability path, not production consent. Same measured sample, no second vendor read. Relative stamps only.
            ushort order=GamingDeviceSlots.Pack([5,6,7]);var board=GameBoardSample.Select(order,origin,now,gpu.Tick,gpu.Value.TemperatureC,gpu.Value.Usage,gpu.Value.UsedBytes,gpu.Value.CapacityBytes);
            var wire=GamingDeviceSlots.Wrap(GamingIslandWire.Encode((ulong)i+1,(ulong)now,0),order,board);
            bool boardMasked=wire[20]==(board?.TempC??byte.MaxValue)&&wire[21]==(board?.BusyPct??byte.MaxValue)&&wire.Length==72;
            if(!boardMasked)throw new InvalidDataException("MACHINE_QA_BOARD");

            readings.Add(new{now_ms=now-origin,board_tick=board?.At-origin,board_temperature=board?.TempC,board_busy=board?.BusyPct,board_used=board?.Used,board_capacity=board?.Capacity,
                board_wire_temp=wire[20],board_wire_busy=wire[21],board_wire_used=System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(wire.AsSpan(24)),board_wire_capacity=System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(wire.AsSpan(32)),
                pressure_kind=warning is {} n?(int)n.Pool*2-(n.Recovered?0:1):0,pressure_stamp=warning?.At-origin,
                cpu_tick=c.Tick-origin,cpu=c.Value,memory_tick=m.Tick-origin,ram_bytes=m.Value is {} rt&&rt.Available<=rt.Total?(ulong?)(rt.Total-rt.Available):null,ram_capacity=m.Value?.Total,used_mib=m.Value is {} mem?(double?)((mem.Total-mem.Available)/1048576d):null,gpu_tick=gpu.Tick-origin,
                gpu_usage=gpu.Value.Usage,gpu_temperature=gpu.Value.TemperatureC,gpu_watts=gpu.Value.BoardWatts,gpu_mhz=gpu.Value.GraphicsMHz,gpu_used_bytes=gpu.Value.UsedBytes,gpu_total_bytes=gpu.Value.CapacityBytes});
            countRead=readings.Count;Stage("read-counter-bracket");if(i<4)await Task.Delay(3200);
        }
        gamingMemoryPressure.Scope(Guid.Empty,default,Environment.TickCount64);
        if(gamingMemoryPressure.Current(memoryTarget.Id,g,Environment.TickCount64)!=null)throw new InvalidDataException("MACHINE_QA_SCOPE_REVOKE");
        Stage("aggregate");var id=Guid.NewGuid();var summary=cap.ToSummary(id);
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
            if(summary.Metrics.All(v=>v.Sensor is HubSensor.CpuPercent or HubSensor.RamUsedMiB)&&!hardwareReceipt.Text.Contains("NVIDIA: недоступно"))
                throw new InvalidDataException("MACHINE_QA_UNAVAILABLE_GPU");
            if(!FormatHubExport(true).Contains("nvml0_peak_board_watts")||!FormatHubExport(false).Contains("RamUsedMiB"))
                throw new InvalidDataException("MACHINE_QA_EXPORT");
            Stage("real-session-selected");
            void Shot(string file,bool dark){
                if(dark)DarkTheme.IsChecked=true;else LightTheme.IsChecked=true;UpdateLayout();
                PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset+hardwareReceipt.TranslatePoint(new Point(),PageScroll).Y-84);UpdateLayout();
                var top=hardwareReceipt.TranslatePoint(new Point(),PageScroll).Y;var bottom=top+hardwareReceipt.ActualHeight;
                geometry.Add(new{file,top,bottom,viewport=PageScroll.ActualHeight,width=hardwareReceipt.ActualWidth,window_width=ActualWidth,window_height=ActualHeight});Stage("confirm-viewport");
                if(top<0||bottom>PageScroll.ActualHeight-1||hardwareReceipt.ActualWidth<180)throw new InvalidDataException("MACHINE_QA_VIEWPORT_CLIP");

                CaptureWindow(Path.Combine(output,file));
            }
            bool darkWas=DarkTheme.IsChecked==true;double wasW=Width,wasH=Height;
            try{
                Stage("select-dark-row");DarkTheme.IsChecked=true;hubPast.ScrollIntoView(hubPast.Items[0]);UpdateLayout();
                if(ReferenceEquals(hubPast.ItemContainerStyle,FindResource("ReferenceListRow"))==false || hubPast.ItemContainerGenerator.ContainerFromIndex(0) is not System.Windows.Controls.ListBoxItem item||
                   !item.IsSelected||hubPast.SelectedItem==null)throw new InvalidDataException("MACHINE_QA_SELECTION_THEME");
                var current=item.Content?.ToString()??"";
                if(!current.Contains("Собственное окно")||item.Foreground is not System.Windows.Media.SolidColorBrush fg||
                    fg.Opacity!=1||fg.Color.A!=255||item.Background==null||item.Background.Opacity!=1)throw new InvalidDataException("MACHINE_QA_SELECTION_CONTENT");
                // Liquid Aurora uses a real two-stop opaque gradient rather than a solid selected brush.
                // Bound every interpolated colour component, not only the first stop. Unknown/transparent brushes fail.
                System.Windows.Media.Color[] colors=item.Background switch{
                    System.Windows.Media.SolidColorBrush bg=>[bg.Color],
                    System.Windows.Media.LinearGradientBrush g0 when g0.GradientStops.Count is >=2 and <=16=>g0.GradientStops.Select(x=>x.Color).ToArray(),
                    _=>[]};
                if(colors.Length==0||colors.Any(x=>x.A!=255))throw new InvalidDataException("MACHINE_QA_SELECTION_BRUSH");
                static double Luma(byte r,byte g,byte b){static double Linear(byte v){double s=v/255d;return s<=0.04045?s/12.92:Math.Pow((s+.055)/1.055,2.4);}return .2126*Linear(r)+.7152*Linear(g)+.0722*Linear(b);}
                double ink=Luma(fg.Color.R,fg.Color.G,fg.Color.B),min=Luma(colors.Min(c=>c.R),colors.Min(c=>c.G),colors.Min(c=>c.B)),max=Luma(colors.Max(c=>c.R),colors.Max(c=>c.G),colors.Max(c=>c.B));
                double contrast=ink>=max?(ink+.05)/(max+.05):ink<=min?(min+.05)/(ink+.05):1;
                geometry.Add(new{kind="selection-brush",stops=colors.Length,ink,min,max,contrast});Stage("confirm-selection-contrast");
                item.BringIntoView();UpdateLayout();double itemTop=item.TranslatePoint(new Point(),PageScroll).Y;
                if(contrast<4.5||itemTop<0||itemTop+item.ActualHeight>PageScroll.ActualHeight)throw new InvalidDataException("MACHINE_QA_SELECTION_CONTRAST");
                geometry.Add(new{file="gaming-machine-selected.png",contrast,itemTop,item.ActualHeight,viewport=PageScroll.ActualHeight});
                CaptureWindow(Path.Combine(output,"gaming-machine-selected.png"));
                Shot("gaming-machine-report.png",true);Shot("gaming-machine-light.png",false);Width=760;Height=620;Shot("gaming-machine-compact.png",true);
            }finally{Width=wasW;Height=wasH;if(darkWas)DarkTheme.IsChecked=true;else LightTheme.IsChecked=true;UpdateLayout();}
            var data=new{schema=1,scope="Synthetic own WPF HWND; real global GetSystemTimes/GlobalMemoryStatusEx; optional NVML ordinal 0, not game usage.",
                foreground_confirmed=true,wrong_generation_refused=true,ordinary_profile_gate_unchanged=true,pressure_scope_withdrawn=true,physical=false,geometry,readings,
                metrics=summary.Metrics.Select(s=>new{metric=s.Sensor.ToString(),count=s.Samples,min=s.Minimum,max=s.Maximum,sampled_seconds=s.SampledSeconds})};
            File.WriteAllText(Path.Combine(output,"gaming-machine-receipt.json"),JsonSerializer.Serialize(data));
        }finally{savedHub=old;hardwareSaved=saved;reportDetails.IsExpanded=false;hubSection.IsExpanded=false;RenderHubHistory();RefreshSessionReport();}
        Stage("complete");
        }catch(Exception e){
            code=e is InvalidDataException && e.Message.StartsWith("MACHINE_QA_",StringComparison.Ordinal) && e.Message.Length<=56 &&
                e.Message.All(c=>c=='_'||c is >= 'A' and <= 'Z')?e.Message:e.GetType().Name;Stage("failed");throw;
        }
    }
}
#endif
