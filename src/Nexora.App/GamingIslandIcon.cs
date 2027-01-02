using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Nexora.Core;
namespace Nexora.App;

public partial class MainWindow
{
    private readonly CheckBox shareGameExeIcon=new(){Content="Разрешить текущему острову значок EXE игры (до отзыва или закрытия Studio)"};
    private readonly TextBlock islandIconStatus=new(){TextWrapping=TextWrapping.Wrap};
    private readonly GamingIconCache islandIconCache=new();
    private readonly DispatcherTimer iconRefresh=new(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(1)};
    private GamingWriteLink? iconOwner;
    private int iconRevoked=1;
    private bool iconSessionWatch;
    private bool iconReadBusy,hadIconTarget;
    private GamingIconCache.Ticket? iconReadPending;

    private void InstallGameIconGrant(Panel host){
        shareGameExeIcon.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        shareGameExeIcon.ToolTip="Только маленький значок из ресурса подтверждённого EXE игры, на отдельном закрытом игровом канале. Свои PNG, имена и пути не отправляются. Снимки экрана средствами ОС или других приложений могут содержать видимый значок.";
        host.Children.Add(shareGameExeIcon);host.Children.Add(islandIconStatus);
        shareGameExeIcon.Click+=(_,_)=>{
            if(shareGameExeIcon.IsChecked==true&&CanArmGameIcon){
                if(!iconSessionWatch){
                    try{SystemEvents.SessionSwitch+=IconSessionChanged;iconSessionWatch=true;}
                    catch(InvalidOperationException){shareGameExeIcon.IsChecked=false;islandIconStatus.Text="Не удалось удостоверить события сеанса. Значок остаётся недоступным.";return;}
                }
                Volatile.Write(ref iconRevoked,0);iconRefresh.Start();
            }else RevokeGameIconConsent();
            PublishGamingIslandContext();
        };
        shareHubIsland.Checked+=(_,_)=>RefreshIconGrantUI();
        shareHubIsland.Unchecked+=(_,_)=>{RevokeGameIconConsent();RefreshIconGrantUI();};
        iconRefresh.Tick+=(_,_)=>{
            if(!CanArmGameIcon){RevokeGameIconConsent();PublishGamingIslandContext();return;}
            // Only pulse when a live private image source may be present; no polling process or
            // keeping an idle child's ordinary telemetry alive merely because this grant is checked.
            if(hubLink is {Closed:false,IconCapable:true} && (hadIconTarget||activeHub.Length==1&&activeHub[0].Focus==GameFocusState.Foreground))PublishGamingIslandContext();
            else {islandIconCache.Revoke();iconReadPending=null;UpdateIconOwner();}
        };
        Closed+=(_,_)=>RevokeGameIconConsent();RefreshIconGrantUI();
    }
    private bool CanArmGameIcon=>CanEditGames&&shareHubIsland.IsEnabled&&shareHubIsland.IsChecked==true&&
        NamedRuntimePilot.HasIslandPortableAnchor&&!desktopSessionLocked&&!gameWindowClosed;
    private bool IconLaunchRequested=>CanArmGameIcon&&shareGameExeIcon.IsChecked==true&&Volatile.Read(ref iconRevoked)==0;
    private void IconSessionChanged(object sender,SessionSwitchEventArgs e){
        if(e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.SessionLogoff))return;
        Volatile.Write(ref iconRevoked,1);
        if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke((Action)(()=>{RevokeGameIconConsent();PublishGamingIslandContext();}));
    }
    private void RevokeGameIconConsent(){
        Volatile.Write(ref iconRevoked,1);shareGameExeIcon.IsChecked=false;iconRefresh.Stop();
        islandIconCache.Revoke();iconReadPending=null;
        if(iconSessionWatch){SystemEvents.SessionSwitch-=IconSessionChanged;iconSessionWatch=false;}
        // Unchecking the grant always retires the already queued image. Caller republishes plain or
        // clears the stream. An in-flight frame keeps its original timestamp, never a new lease.
        hubLink?.RetirePendingIcon();
    }
    private void RefreshIconGrantUI()=>shareGameExeIcon.IsEnabled=CanArmGameIcon;
    private void UpdateIconOwner(){
        var link=hubLink;
        if(!ReferenceEquals(iconOwner,link)||link is not {Closed:false,IconCapable:true}){
            islandIconCache.Revoke();iconReadPending=null;iconOwner=link;
        }
    }
    private GamingIconAttachment? ProjectIcon(GamingWriteLink? owner,HubLive? live,GameProfile? profile,bool visible){
        UpdateIconOwner();RefreshIconGrantUI();
        bool permitted=IconLaunchRequested&&owner is {Closed:false,IconCapable:true}&&ReferenceEquals(owner,iconOwner);
        islandIconStatus.Text=!IconLaunchRequested?"Передача значка выключена.":!permitted?
            "Для значков открой остров заново.":"Значок только подтверждённой игры на закрытом канале.";
        var target=GamingIconTarget.From(live,profile,permitted&&visible);
        hadIconTarget=target!=null;
        var ticket=islandIconCache.SetTarget(target);
        if(target==null){iconReadPending=null;return null;}
        if(ticket!=null){iconReadPending=ticket;BeginIconRead();}
        if(!GameProcessProbe.IsSameForegroundGeneration(target.Generation)||Volatile.Read(ref iconRevoked)!=0){
            islandIconCache.Revoke();iconReadPending=null;return null;}
        var value=islandIconCache.Project(target,Environment.TickCount64);
        if(value==null)islandIconStatus.Text="Значок недоступен или ещё извлекается. Данные не подменяются.";
        return value;
    }
    private void BeginIconRead(){
        if(iconReadBusy||iconReadPending is not {} ticket)return;
        iconReadPending=null;iconReadBusy=true;
        _=ReadAsync();
        async Task ReadAsync(){
            try{
                var candidate=await Task.Run(()=>LocalGameIcon.ReadIslandTile(ticket.Target.Image));
                if(IconLaunchRequested&&hubLink is {Closed:false,IconCapable:true}&&islandIconCache.Accept(ticket,candidate))
                    PublishGamingIslandContext();
            }finally{iconReadBusy=false;BeginIconRead();}
        }
    }
}
