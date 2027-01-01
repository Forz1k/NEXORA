using System;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow
{
    private readonly GameMemoryPressure gamingMemoryPressure=new();
    private readonly CheckBox deviceAlertOpt=new(){Content="Предупреждать о нехватке памяти всего ПК"};
    private readonly TextBlock deviceAlertState=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,5)};
    private void InstallMemoryAlerts(StackPanel host){
        deviceAlertOpt.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        deviceAlertOpt.ToolTip="Только до закрытия Studio. Отслеживает заполнение RAM ПК и при наличии показаний VRAM всей платы NVIDIA #0. В острове только при отдельном разрешении. Сводки не записываются этой настройкой.";
        deviceAlertOpt.IsEnabled=CanEditGames&&!hubHistoryDamaged;host.Children.Add(deviceAlertOpt);host.Children.Add(deviceAlertState);
        deviceAlertOpt.Click+=(_,_)=>{RefreshHubHardware();PublishGamingIslandContext();};UpdatePressureLabel(null);
    }
    private HubLive? PressureTarget()=>deviceAlertOpt.IsChecked==true?VerifiedMachineForeground():null;
    private HubLive? ScopePressure(){var p=PressureTarget();gamingMemoryPressure.Scope(p?.Id??Guid.Empty,p?.Generation??default,Environment.TickCount64);
        UpdatePressureLabel(p);return p;}
    private void UpdatePressureLabel(HubLive? p){
        if(deviceAlertOpt.IsChecked!=true){deviceAlertState.Visibility=Visibility.Collapsed;deviceAlertState.Text="";return;}
        deviceAlertState.Visibility=Visibility.Visible;deviceAlertState.Text=p!=null?gamingMemoryPressure.Current(p.Id,p.Generation,Environment.TickCount64)?.Describe()??
            "Память ПК: ожидаем устойчивого изменения. Отсутствие показаний не считается восстановлением.":"Ожидание подтверждённого активного игрового окна.";
    }
    private void ApplyRamPressure(HubLive current,WidgetResourceObservation<(ulong Total,ulong Available)?> sample,long now){
        var m=sample.Value;ulong? used=m is {} v && v.Total>0 && v.Available<=v.Total?v.Total-v.Available:null;
        gamingMemoryPressure.Read(current.Id,current.Generation,GameMemoryPool.SystemRam,used,m?.Total,sample.Tick,now,(sample.FromNativeRuntime,sample.ProcessGeneration));
    }
    private void ApplyGpuPressure(HubLive current,WidgetResourceObservation<ProcessLoad.Graphics> sample,long now){
        var m=sample.Value;
        gamingMemoryPressure.Read(current.Id,current.Generation,GameMemoryPool.BoardVram,m.UsedBytes,m.CapacityBytes,sample.Tick,now,(sample.FromNativeRuntime,sample.ProcessGeneration));
    }
}
