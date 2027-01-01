using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly CheckBox recordMachine=new(){Content="Сохранять аппаратные сводки игр до закрытия Studio"};
    private readonly Dictionary<Guid,MachineCapture> hardwareActive=new();
    private MachineSummary[] hardwareSaved=[];
    private readonly Dictionary<Guid,MachineSummary> hardwarePending=[];
    private long machineRetryAt;
    private readonly TextBlock hardwareReceipt=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,5,0,4)};
    private bool hardwareStorageFailed;
    private void InstallMachineHistory(StackPanel host){
        recordMachine.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        recordMachine.ToolTip="Разрешение только до закрытия Studio. При следующем запуске разрешение сбрасывается. Запись только при одном подтверждённом игровом окне на переднем плане. Сохраняются сводки всей машины, не потребление отдельной игры.";
        host.Children.Add(recordMachine);recordMachine.Click+=(_,_)=>{
            if(recordMachine.IsChecked!=true){hardwareActive.Clear();hardwarePending.Clear();hubNotice.Text="Сбор для отчёта выключен. Несохранённые аппаратные записи текущих сессий удалены.";}
            RefreshHubHardware();
        };
        if(CanEditGames)try{hardwareSaved=GameLibrary.LoadMachineHistory();}
        catch(Exception e)when(HubError(e)){hardwareStorageFailed=true;}
        recordMachine.IsEnabled=CanEditGames&&!hardwareStorageFailed;
        InstallMemoryAlerts(host);
    }
    private HubLive? HardwareTarget()=>recordMachine.IsChecked==true&&!hardwareStorageFailed?VerifiedMachineForeground():null;
    private HubLive? VerifiedMachineForeground(){
        if(gameWindowClosed||!CanEditGames||hubHistoryDamaged||
            profileRestrictions.SamplerScope(gaming)==GameSamplerScope.Paused)return null;
        HubLive? one=null;
        foreach(var x in activeHub){
            if(x.Focus!=GameFocusState.Foreground||x.MatchedExecutable==null)continue;
            if(one!=null)return null;one=x;
        }
        long age=one==null?long.MaxValue:(long)Stopwatch.GetElapsedTime(one.LastConfirmedTick).TotalMilliseconds;
        return age is >=0 and <GamingIslandWire.MaxAgeMs&&one!=null&&GameProcessProbe.IsSameForegroundGeneration(one.Generation)?one:null;
    }
    private void ReconcileHardware(){
        Guid? target=HardwareTarget()?.Id;var keep=activeHub.Select(x=>x.Id).Concat(unsavedHub.Select(s=>s.Id)).ToHashSet();
        foreach(var pair in hardwareActive.ToArray()){
            if(!keep.Contains(pair.Key)){hardwareActive.Remove(pair.Key);continue;}
            if(pair.Key!=target)pair.Value.Suspend(Environment.TickCount64);
        }
    }
    private MachineCapture? MachineFor(HubLive? current){
        if(current==null)return null;
        if(HardwareTarget() is not {} actual||actual.Id!=current.Id||actual.Generation!=current.Generation){
            if(hardwareActive.TryGetValue(current.Id,out var prior))prior.Suspend(Environment.TickCount64);
            return null;
        }
        long now=Environment.TickCount64;
        if(!hardwareActive.TryGetValue(current.Id,out var cap))hardwareActive[current.Id]=cap=new(now);else cap.Resume(now);
        if(profileRestrictions.SamplerScope(gaming)==GameSamplerScope.Full)cap.ResumeGpu(now);else cap.SuspendGpu(now);
        return cap;
    }
    private static void AcceptMachineSystem(MachineCapture capture,WidgetResourceObservation<SystemCpuCounters?> cpu,
        WidgetResourceObservation<(ulong Total,ulong Available)?> ram,long now){
        capture.ObserveCpu(cpu,now);capture.Read(HubSensor.RamUsedMiB,
            ram.Value is {} m&&m.Total>0&&m.Available<=m.Total?(m.Total-m.Available)/1048576d:null,ram.Tick,now,(ram.FromNativeRuntime,ram.ProcessGeneration));
    }
    private static void AcceptMachineGpu(MachineCapture cap,WidgetResourceObservation<ProcessLoad.Graphics> sample,long now){
        var g=sample.Value;cap.Read(HubSensor.GpuBusyPercent,g.Usage,sample.Tick,now,0);cap.Read(HubSensor.GpuTemperatureC,g.TemperatureC,sample.Tick,now,0);
        cap.Read(HubSensor.GraphicsMHz,g.GraphicsMHz,sample.Tick,now,0);cap.Read(HubSensor.BoardWatts,g.BoardWatts,sample.Tick,now,0);cap.GpuMemory(g.UsedBytes,g.CapacityBytes,sample.Tick,now);
    }
    private void FlushHardware(HubRecord[] confirmed,bool prune){
        if(hardwareStorageFailed)return;
        var ids=confirmed.Select(x=>x.Id).ToHashSet();
        foreach(var entry in hardwareActive.Where(x=>ids.Contains(x.Key)).ToArray()){
            var summary=entry.Value.ToSummary(entry.Key);
            if(MachineCapture.Valid(summary))hardwarePending[entry.Key]=summary;
            hardwareActive.Remove(entry.Key);
        }
        foreach(var key in hardwarePending.Keys.Where(k=>!ids.Contains(k)).ToArray())hardwarePending.Remove(key);
        if(hardwarePending.Count==0&&(!prune||hardwareSaved.All(x=>ids.Contains(x.Session))))return;
        if(!prune&&Environment.TickCount64<machineRetryAt)return;
        machineRetryAt=Environment.TickCount64+25000;
        try{
            GameLibrary.SaveMachineHistory(hardwarePending.Values.ToArray(),confirmed);hardwareSaved=GameLibrary.LoadMachineHistory();
            hardwarePending.Clear();
        }catch(Exception e)when(HubError(e)){hubNotice.Text="Сессия учтена. Сохранение аппаратной сводки не подтверждено.";}
    }
    private void RemoveMachine(Guid? id,HubRecord[] next){
        if(hardwareStorageFailed)throw new System.IO.InvalidDataException("Аппаратная история недоступна");
        if(hardwareSaved.Length>0){GameLibrary.SaveMachineHistory([],next);hardwareSaved=GameLibrary.LoadMachineHistory();}
        if(id is {} i){hardwareActive.Remove(i);hardwarePending.Remove(i);}
        else{hardwarePending.Clear();var active=activeHub.Select(x=>x.Id).ToHashSet();foreach(var key in hardwareActive.Keys.Where(k=>!active.Contains(k)).ToArray())hardwareActive.Remove(key);}
    }
    private void ShowMachineReceipt(Guid? id){
        var m=hardwareSaved.FirstOrDefault(x=>x.Session==id);hardwareReceipt.Visibility=m==null?Visibility.Collapsed:Visibility.Visible;
        if(m==null){hardwareReceipt.Text="";return;}
        string Label(HubSensor s)=>s switch{HubSensor.CpuPercent=>"CPU всего ПК",HubSensor.RamUsedMiB=>"RAM всего ПК",HubSensor.GpuBusyPercent=>"Загрузка GPU #0",HubSensor.GpuTemperatureC=>"Температура GPU #0",HubSensor.GraphicsMHz=>"Частота GPU #0",HubSensor.BoardWatts=>"Мощность платы #0",_=>"Занято VRAM #0"};
        string Unit(HubSensor s)=>s switch{HubSensor.CpuPercent or HubSensor.GpuBusyPercent=>"%",HubSensor.RamUsedMiB or HubSensor.VramUsedMiB=>" МиБ",HubSensor.GpuTemperatureC=>" °C",HubSensor.GraphicsMHz=>" МГц",_=>" Вт"};
        var lines=m.Metrics.Select(x=>$"{Label(x.Sensor)}: пик {x.Maximum:0.#}{Unit(x.Sensor)} · {x.Samples} отсч. · {x.SampledSeconds:0.#} с между свежими отсчётами.");
        string advice=m.HighVramSampledSeconds>=12&&m.BoardCapacityMiB is {} cap?$"\nVRAM платы была занята ≥95% на соседних отсчётах суммарно {m.HighVramSampledSeconds:0.#} с (ёмкость {cap:0.#} МиБ). Это не расход игры и не доказательство причины просадок. Для проверки сравни тот же эпизод с более низким качеством текстур.":"";
        hardwareReceipt.Text="Аппаратная сводка · системные источники"+(m.Metrics.Any(v=>v.Sensor is not (HubSensor.CpuPercent or HubSensor.RamUsedMiB))?" и NVML #0":" · NVIDIA: недоступно")+"\n"+string.Join("\n",lines)+advice;
    }
}
