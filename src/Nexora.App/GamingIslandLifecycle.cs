using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow
{
    private readonly GamingLifecycleCues hubLifecycle=new();
    private GamingWriteLink? lifecycleOwner;
    private void FenceLifecycleOwner(GamingWriteLink? link){
        if(!ReferenceEquals(lifecycleOwner,link)||link is not {Closed:false})hubLifecycle.Revoke();
        lifecycleOwner=link;
    }
    private readonly CheckBox shareLifecycle=new(){Content="Показывать обнаружение игры и итог в острове"};
    private readonly CheckBox shareCatalogue=new(){Content="Разрешить название VALORANT из встроенного каталога"};
    private readonly ComboBox summaryAutoHide=new(){ItemsSource=new[]{"Скрывать итог через 5 с","Скрывать итог через 10 с","Скрывать итог через 20 с"},SelectedIndex=1};
    private readonly HashSet<string> emptyIslandGamePaths=new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlySet<string> IslandGamePaths()=>shareLifecycle.IsChecked==true&&CanEditGames?
        ArmedGames.Where(p=>p.RecordSessions&&!p.HideGamingContext&&p.HudVisibility==0&&p.WorkerGrant==Guid.Empty).SelectMany(p=>p.Paths()).ToHashSet(StringComparer.OrdinalIgnoreCase):emptyIslandGamePaths;
    private bool LifecyclePermitted=>CanEditGames&&!gameWindowClosed&&!hubHistoryDamaged&&shareHubIsland.IsChecked==true&&
        shareLifecycle.IsChecked==true&&hubLink is {Closed:false};
    private void InstallLifecycleSettings(StackPanel panel){
        foreach(var c in new[]{shareLifecycle,shareCatalogue}){c.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");panel.Children.Add(c);}
        summaryAutoHide.MaxWidth=280;summaryAutoHide.HorizontalAlignment=HorizontalAlignment.Left;summaryAutoHide.Margin=new(0,2,0,6);panel.Children.Add(summaryAutoHide);
        shareLifecycle.ToolTip="Только будущие подтверждённые переходы. По умолчанию название игры скрыто. Активация Boost отмечается только если NEXORA действительно переключила свой режим.";
        shareCatalogue.ToolTip="Названия профилей, пути и оконные заголовки не передаются. Значки EXE требуют отдельного разрешения. Неизвестная игра подписывается «Игра».";
        summaryAutoHide.ToolTip="Наведение приостанавливает отсчёт. При отзыве, потере канала или истечении минуты карточка скрывается.";
        shareLifecycle.Click+=(_,_)=>{if(shareLifecycle.IsChecked!=true)shareCatalogue.IsChecked=false;RevokeIslandLifecycle();RefreshLifecycleControls();PublishGamingIslandContext();};
        shareCatalogue.Click+=(_,_)=>PublishGamingIslandContext();summaryAutoHide.SelectionChanged+=(_,_)=>{RevokeIslandLifecycle();};
    }
    private void RevokeIslandLifecycle(){hubLifecycle.Revoke();PublishGamingIslandContext();}
    private void RefreshLifecycleControls(){
        shareLifecycle.IsEnabled=CanEditGames&&shareHubIsland.IsEnabled&&shareHubIsland.IsChecked==true;
        shareCatalogue.IsEnabled=summaryAutoHide.IsEnabled=shareLifecycle.IsEnabled&&shareLifecycle.IsChecked==true;
    }
    private bool CardOwnsEndingCue(GameProfile p)=>hubLifecycle.OwnsEndingProfile(p);
    private void CompleteIslandLifecycle(HubLive[] earlier,HubRecord[] ended,GameBoostAction applied,bool before){
        if(!LifecyclePermitted){hubLifecycle.Revoke();return;}
        bool fg=activeHub.Length==1&&activeHub[0].Focus==GameFocusState.Foreground&&GameProcessProbe.IsSameForegroundGeneration(activeHub[0].Generation);
        int ms=summaryAutoHide.SelectedIndex switch{0=>5000,2=>20000,_=>10000};
        hubLifecycle.Observe(earlier,activeHub,ended,savedHub,storedWindows,Environment.TickCount64,LifecyclePermitted,
            fg,applied,before,gaming,ms,IslandGamePaths());PublishGamingIslandContext();
    }
}
