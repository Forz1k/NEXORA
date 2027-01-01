using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow
{
    private readonly CheckBox shareBoardReadings=new(){ Content="Показывать выбранные датчики видеоплаты в острове до закрытия Studio" };
    private sealed record BoardOwner(Guid Session,GameProcessGeneration Generation,ushort Order);
    private BoardOwner? boardScope;private long boardSince;private GameBoardSample? boardSample;
    private void InstallBoardGrant(Panel host){
        shareBoardReadings.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        shareBoardReadings.ToolTip="Только выбранные в игровом профиле показатели всей платы NVIDIA #0. При отсутствии поддержки останется прочерк. Это не включает FPS, запись истории или предупреждения.";
        shareBoardReadings.IsEnabled=CanEditGames&&shareHubIsland.IsEnabled;host.Children.Add(shareBoardReadings);
        shareBoardReadings.Click+=(_,_)=>{ResetBoardScope();RefreshHubHardware();PublishGamingIslandContext();};
        shareHubIsland.Unchecked+=(_,_)=>{shareBoardReadings.IsChecked=false;ResetBoardScope();};Closed+=(_,_)=>ResetBoardScope();
    }
    private void ResetBoardScope(){boardScope=null;boardSample=null;boardSince=Environment.TickCount64;}
    private BoardOwner? BoardTarget(){
        if(shareBoardReadings.IsChecked!=true||shareHubIsland.IsChecked!=true||hubLink is not {Closed:false}||
            profileRestrictions.SamplerScope(gaming)!=GameSamplerScope.Full||VerifiedMachineForeground() is not {} a)return null;
        var target=ArmedGames.Where(p=>p.RecordSessions&&!p.HideGamingContext&&p.HudVisibility!=2&&p.Paths().Contains(a.MatchedExecutable!,StringComparer.OrdinalIgnoreCase)).Take(2).ToArray();
        if(target.Length!=1||!GamingDeviceSlots.Valid(GamingNetworkFallback.Requested(target[0]))||GamingHudWindows.Read(a.Generation)!=GamingScreenFootprint.Windowed)return null;
        if(target[0].HudVisibility==1&&(hudSession!=a.Id||hudGeneration!=a.Generation||hudKeys?.Registered!=true||hudUntil<=Environment.TickCount64))return null;
        return new(a.Id,a.Generation,GamingNetworkFallback.Requested(target[0]));
    }
    private BoardOwner? ScopeBoardDashboard(){var next=BoardTarget();if(next!=boardScope){ResetBoardScope();boardScope=next;}return next;}
    private void AcceptBoardSample(BoardOwner target,WidgetResourceObservation<ProcessLoad.Graphics> gpu,long now){
        if(target!=boardScope||target!=BoardTarget())return;
        boardSample=GameBoardSample.Select(target.Order,boardSince,now,gpu.Tick,gpu.Value.TemperatureC,gpu.Value.Usage,gpu.Value.UsedBytes,gpu.Value.CapacityBytes);
    }
    private GameBoardSample? BoardForDisplay(HubLive a,ushort order,long now){
        if(boardScope!=new BoardOwner(a.Id,a.Generation,order)||shareBoardReadings.IsChecked!=true||
            profileRestrictions.SamplerScope(gaming)!=GameSamplerScope.Full||boardSample is not {} v || v.At<boardSince||now<v.At||now-v.At>=GamingDeviceSlots.Ttl)return null;
        return v;
    }
}
