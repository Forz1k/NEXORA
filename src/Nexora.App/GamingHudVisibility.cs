using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow{
    private readonly ComboBox hudVisibility=new(){ItemsSource=new[]{"Адаптивный","Только по сочетанию","Скрыть собственный остров"},MinWidth=185};
    private readonly ComboBox hudShortcut=new(){ItemsSource=new[]{"Ctrl + Shift + F8","Ctrl + Shift + F9","Ctrl + Shift + F10"},MinWidth=150,SelectedIndex=0};
    private GamingHudHotkey? hudKeys;private Guid hudSession;private GameProcessGeneration hudGeneration;private byte hudChord;
    private long hudUntil;private bool hudPublishing;private string hudDecision="";
    private void InstallHudSettings(Panel panel){
        panel.Children.Add(ReportLabel("Во время игры",13,"Ink"));panel.Children.Add(hudVisibility);panel.Children.Add(hudShortcut);
        panel.Children.Add(ReportLabel("Сочетание временно резервируется Windows только для выбранной игры. Нажатие показывает контекст примерно на 6 секунд, повторное скрывает. Полный экран и занятая клавиша не обходятся. Сбор замеров независим.",12,"Muted"));
        hudVisibility.SelectionChanged+=(_,_)=>hudShortcut.IsEnabled=CanEditGames&&hudVisibility.IsEnabled&&hudVisibility.SelectedIndex==1;
        Closed+=(_,_)=>ResetHudKeys();
    }
    private void SyncHudSettings(GameProfile? profile,bool enabled){
        hudVisibility.IsEnabled=enabled;hudVisibility.SelectedIndex=profile?.HudVisibility??0;
        hudShortcut.SelectedIndex=profile?.HudShortcut is >=1 and <=3?profile.HudShortcut-1:0;hudShortcut.IsEnabled=enabled&&hudVisibility.SelectedIndex==1;
    }
    private void ResetHudKeys(){hudKeys?.Dispose();hudSession=default;hudGeneration=default;hudChord=0;hudUntil=0;}
    private GamingOverlayDecision DecideHud(GameProfile? p,HubLive? observed,bool granted){
        var mode=GamingHudPreference.Mode(p?.HudVisibility??0);bool confirmed=granted&&p!=null&&observed!=null;
        if(!confirmed||p==null||observed==null){ResetHudKeys();hudDecision="";return new(GamingOverlayAction.Ordinary,GamingOverlayReason.NoVerifiedForeground);}
        // Never duplicate/supersede existing full-screen/global hiding in the native host. Reader performs
        // no image/path enumeration, and neither hides nor repositions the foreground game.
        var scope=mode==GamingOverlayMode.Hidden?GamingScreenFootprint.Unknown:GamingHudWindows.Read(observed.Generation);
        if(mode==GamingOverlayMode.HotkeyOnly&&scope==GamingScreenFootprint.Windowed){
            if(hudSession!=observed.Id||hudGeneration!=observed.Generation||hudChord!=p.HudShortcut){ResetHudKeys();hudSession=observed.Id;hudGeneration=observed.Generation;hudChord=p.HudShortcut;}
            hudKeys??=new GamingHudHotkey(()=>{
                if(hudPublishing||!CanEditGames||gameWindowClosed||!GameProcessProbe.IsSameForegroundGeneration(hudGeneration))return;
                long now=Environment.TickCount64;hudUntil=hudUntil>now?0:now+6000;hudPublishing=true;try{PublishGamingIslandContext();}finally{hudPublishing=false;}
            });
            hudKeys.Update(PresentationSource.FromVisual(this) as HwndSource,observed.Id,observed.Generation,p.HudShortcut);
        }else ResetHudKeys();
        var result=GamingOverlayPolicy.Evaluate(new(mode,true,true,observed.Focus,scope,false,hudKeys?.Registered==true,hudUntil>Environment.TickCount64,false));
        hudDecision=result.Reason switch{
            GamingOverlayReason.ExplicitHidden=>"Собственный остров скрыт на время подтверждённого активного окна.",
            GamingOverlayReason.HotkeyNotQualified=>hudKeys?.Conflict==true?"Сочетание занято в Windows. Выбери другое в профиле.":"Сочетание недоступно для этого окна.",
            GamingOverlayReason.AwaitExplicitHotkey=>"Игровой контекст ожидает выбранного сочетания.",
            GamingOverlayReason.UnknownGeometry=>"Размер активного окна не подтверждён; игровой контекст скрыт.",
            GamingOverlayReason.ScreenCovered=>"Полноэкранное окно: остров не выводится принудительно; сбор не останавливается.",
            _=>""};return result;
    }
}
