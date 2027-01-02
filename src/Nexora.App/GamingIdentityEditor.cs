using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow
{
    private readonly CheckBox excludeGame=new(){Content="Исключить из автоматического обнаружения"};
    private readonly CheckBox compareIdentity=new(){Content="Разрешить сопоставление будущих сессий этого профиля"};
    private readonly Button chooseLocalIcon=new(){Content="Выбрать значок PNG",Margin=new(0,0,6,0)};
    private readonly Button resetLocalIcon=new(){Content="Использовать значок EXE"};
    private readonly TextBlock iconFeedback=new(){TextWrapping=TextWrapping.Wrap};
    private readonly Image profileGameIcon=new(){Width=32,Height=32,Margin=new(0,0,8,0)};
    private readonly Dictionary<(string,string?),Task<BitmapSource?>> iconTasks=new();
    private readonly SemaphoreSlim iconReaders=new(2);
    private void InitializeGameIdentityEditor(Panel host){
        var tools=new WrapPanel{Margin=new(0,7,0,7)};tools.Children.Add(profileGameIcon);tools.Children.Add(chooseLocalIcon);tools.Children.Add(resetLocalIcon);
        host.Children.Add(tools);host.Children.Add(iconFeedback);host.Children.Add(excludeGame);host.Children.Add(compareIdentity);
        compareIdentity.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        compareIdentity.ToolTip="Сохраняется только локальная случайная метка, без пути или имени процесса. Сессии до включения не сопоставляются.";
        compareIdentity.Click+=(_,_)=>{if(!gameControlsSyncing&&CanEditGames&&SelectedGame is {} p)
            ConfigureGameLibrary(gameLibrary.Put(p with{ComparisonScope=compareIdentity.IsChecked==true?Guid.NewGuid():Guid.Empty}),p.Executable);};
        excludeGame.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        excludeGame.ToolTip="Выключает авто-режим, запись сессий и выданные фоновые разрешения этой игры. Снятие исключения их не включает.";
        excludeGame.Click+=(_,_)=>{
            if(gameControlsSyncing||!CanEditGames||SelectedGame is not {} p)return;
            // Exclusion explicitly revokes automatic controls; removing it never restores an old grant.
            bool excluded=excludeGame.IsChecked==true;
            ConfigureGameLibrary(gameLibrary.Put(p with{ExcludedFromDetection=excluded, Auto=excluded?false:p.Auto,
                RecordSessions=excluded?false:p.RecordSessions, WorkerGrant=excluded?Guid.Empty:p.WorkerGrant, RecoveryGrant=excluded?Guid.Empty:p.RecoveryGrant}),p.Executable);
        };
        chooseLocalIcon.Click+=async(_,_)=>{
            if(!CanEditGames||SelectedGame is not {} p)return;
            var dlg=new OpenFileDialog{Title="Локальный значок для Studio",Filter="PNG (*.png)|*.png",CheckFileExists=true,DereferenceLinks=false};
            if(dlg.ShowDialog(this)!=true)return;
            var next=p with{LocalIconPng=dlg.FileName};
            var icon=await Task.Run(()=>LocalGameIcon.Read(next));if(gameWindowClosed||SelectedGame!=p||!CanEditGames)return;
            if(icon==null){iconFeedback.Text="Нужен локальный PNG до 1024 × 1024, не больше 2 МиБ.";return;}
            iconTasks.Remove((next.Executable,next.LocalIconPng));
            ConfigureGameLibrary(gameLibrary.Put(next),p.Executable);
        };
        resetLocalIcon.Click+=(_,_)=>{if(CanEditGames&&SelectedGame is {} p)ConfigureGameLibrary(gameLibrary.Put(p with{LocalIconPng=null}),p.Executable);};
        profileGameIcon.Loaded+=ShowLibraryIcon;
    }
    private void SyncGameIdentityEditor(GameProfile? p){
        compareIdentity.IsEnabled=CanEditGames&&p!=null&&GamingHubSessions.IsSupported(p);compareIdentity.IsChecked=p!=null&&p.ComparisonScope!=Guid.Empty;
        chooseLocalIcon.IsEnabled=CanEditGames&&p!=null;resetLocalIcon.IsEnabled=chooseLocalIcon.IsEnabled&&p?.LocalIconPng!=null;
        excludeGame.IsEnabled=CanEditGames&&p!=null;excludeGame.IsChecked=p?.ExcludedFromDetection==true;
        iconFeedback.Text=p==null?"":p.LocalIconPng!=null?"Локальный PNG · только Studio":"Ресурс EXE · только Studio. Если значка нет, он не подменяется.";
        if(!Equals(profileGameIcon.Tag,p)){profileGameIcon.Tag=p;profileGameIcon.Source=null;if(profileGameIcon.IsVisible)_=LoadLibraryIcon(profileGameIcon,p);}
        foreach(var k in iconTasks.Keys.Where(k=>!gameLibrary.Games.Any(g=>g.Executable==k.Item1&&g.LocalIconPng==k.Item2)).ToArray())iconTasks.Remove(k);
    }
    private void ShowLibraryIcon(object sender,RoutedEventArgs e){if(sender is Image image)_=LoadLibraryIcon(image,image.Tag as GameProfile);}
    private async Task LoadLibraryIcon(Image image,GameProfile? p){
        image.Source=null;if(p==null||gameWindowClosed||!gameLibrary.Games.Contains(p))return;
        var key=(p.Executable,p.LocalIconPng);
        if(!iconTasks.TryGetValue(key,out var task)){
            async Task<BitmapSource?> Get(){
                await iconReaders.WaitAsync();
                try {if(gameWindowClosed||!gameLibrary.Games.Any(g=>g.Executable==p.Executable&&g.LocalIconPng==p.LocalIconPng))return null;
                    return await Task.Run(()=>LocalGameIcon.Read(p));}finally{iconReaders.Release();}
            }
            iconTasks[key]=task=Get();
        }
        var result=await task;if(!gameWindowClosed&&image.Tag is GameProfile now&&now.Executable==key.Executable&&now.LocalIconPng==key.LocalIconPng)image.Source=result;
    }
}
