using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly GamingHubSessions hubSessions=new();
    private readonly CheckBox recordHub=new(){Content="Записывать игровые сессии этого профиля в Gaming Hub"};
    private readonly TextBlock hubLive=new(){TextWrapping=TextWrapping.Wrap},hubNotice=new(){TextWrapping=TextWrapping.Wrap};
    private readonly ListBox hubPast=new(){MaxHeight=180};
    private readonly List<HubRecord> unsavedHub=[];
    private readonly List<Button> hubActions=[];
    private static void BuildGamingHubHeading(StackPanel parent,string title){
        var t=new TextBlock{Text=title,Margin=new(0,12,0,4)};
        t.SetResourceReference(StyleProperty,"WorkspaceHeading");parent.Children.Add(t);
    }
    private readonly Expander hubSection=new(){Header="Gaming Hub · игровые сессии",Margin=new(0,8,0,8)};
    private readonly CheckBox hubSensors=new(){Content="Показывать показатели компьютера в этой панели"};
    private readonly TextBlock hubSystem=new(){TextWrapping=TextWrapping.Wrap},hubDevice=new(){TextWrapping=TextWrapping.Wrap};
    private readonly WidgetCpuObservation hubCpu=new();
    private const string Missing="Недоступно";
    private bool hubReadingGpu,hubPerCoreBusy;
    private ResourceMeter.CoresOnly? hubPerCore;
    private readonly TextBlock hubCoreText=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,4,0,4)};
    private async void ObserveLogicalCpu(bool demand)
    {
        if(!demand){
            hubCoreText.Text="";var drop=hubPerCore;hubPerCore=null;
            if(drop!=null)_=System.Threading.Tasks.Task.Run(drop.Dispose);return;
        }
        if(hubPerCoreBusy)return;
        var source=hubPerCore??=new();hubPerCoreBusy=true;long begin=Environment.TickCount64;
        try{
            var readings=await System.Threading.Tasks.Task.Run(source.ReadOnce);
            if(source!=hubPerCore||!HubSensorDemand||Environment.TickCount64-begin>3500)return;
            hubCoreText.Text=readings.Length==0||readings.All(x=>x==null)?"Логические процессоры · "+Missing:
                "Загрузка логических процессоров всего ПК · "+string.Join("  ",readings.Select((v,i)=>$"{i}: "+(v is {} n?$"{n:0}%":"—")));
        }catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or Win32Exception){
            if(source==hubPerCore)hubCoreText.Text="Логические процессоры · "+Missing;
        }finally{hubPerCoreBusy=false;}
    }
    private long hubHardwareRevision;
    private bool syncingHub,hubHistoryDamaged;
    private HubRecord[] savedHub=[];
    private HubLive[] activeHub=[];

    private void InitializeGamingHub()
    {
        recordHub.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        recordHub.Click+=(_,_)=>{
            if(syncingHub || !CanEditGames || SelectedGame is not {} p || !GamingHubSessions.IsSupported(p))return;
            ConfigureGameLibrary(gameLibrary.Put(p with {RecordSessions=recordHub.IsChecked==true, RecoveryGrant=recordHub.IsChecked==true?p.RecoveryGrant:Guid.Empty,WorkerGrant=recordHub.IsChecked==true?p.WorkerGrant:Guid.Empty}),p.Executable);
        };
        GameRuleContents.Children.Add(recordHub);InstallHubRecoveryControl();InstallWorkerControl();InstallCompactSettings();
        var panel=new StackPanel{Margin=new(12,2,12,12)};
        BuildGamingHubHeading(panel,"Сейчас");
        panel.Children.Add(new TextBlock{Text="Сессия сохраняется отдельно от интервалов Gaming Boost. Alt + Tab не завершает запись. По умолчанию запись работает только в Studio. Отдельно можно поручить историю уже включённому фоновому процессу.",TextWrapping=TextWrapping.Wrap});
        hubLive.Margin=new(0,6,0,5);hubLive.FontWeight=FontWeights.SemiBold;
        panel.Children.Add(hubLive);BuildGamingHubHeading(panel,"История на этом ПК");
        hubPast.SetResourceReference(Control.BackgroundProperty,"Ground");hubPast.SetResourceReference(Control.ForegroundProperty,"Ink");
        hubPast.SetResourceReference(Control.BorderBrushProperty,"Divider");hubPast.SetResourceReference(ItemsControl.ItemContainerStyleProperty,"ReferenceListRow");
        hubPast.SelectionChanged+=(_,_)=>UpdateHubActions();panel.Children.Add(hubPast);
        var actions=new WrapPanel();
        foreach(var (label,doIt) in new (string,Action)[]{
            ("CSV",()=>ExportHub(true)),("JSON",()=>ExportHub(false)),
            ("Удалить выбранную",()=>RemoveHub(false)),("Очистить историю",()=>RemoveHub(true))})
        {
            var b=new Button{Content=label,Margin=new(0,4,6,2)};b.Click+=(_,_)=>doIt();actions.Children.Add(b);hubActions.Add(b);
        }
        panel.Children.Add(actions);panel.Children.Add(workerImport);panel.Children.Add(hubNotice);InstallSessionReport(panel);
        BuildGamingHubHeading(panel,"Датчики и измерения");
        hubSensors.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        panel.Children.Add(hubSensors);InstallMachineHistory(panel);panel.Children.Add(hubSystem);panel.Children.Add(hubCoreText);panel.Children.Add(hubDevice);
        var card=new Border{Child=panel,Padding=new(4),Margin=new(0,6,0,4)};
        card.SetResourceReference(StyleProperty,"WorkspaceCard");hubSection.Content=card;
        hubSection.Expanded+=(_,_)=>RefreshHubHardware();hubSection.Collapsed+=(_,_)=>RefreshHubHardware();
        hubSection.IsVisibleChanged+=(_,_)=>RefreshHubHardware();hubSensors.Click+=(_,_)=>RefreshHubHardware();
        InstallFrameReportImport(panel);
        InstallGamingIslandPreview(panel);
        // Shared overview on the existing Gaming routes, not nested in legacy Boost parameters.
        GamingPage.Children.Insert(1,hubSection);
        if(CanEditGames) try { savedHub=GameLibrary.LoadHubHistory(); }
        catch(Exception ex) when(HubError(ex)){hubHistoryDamaged=true;hubNotice.Text="История недоступна. Исходный файл оставлен без изменений.";}
        InitializeHubCheckpoints();ImportWorkerHistory(false);RenderHubHistory();RenderHubLive();
    }

    // Actual isolated smoke window, not a rescaled preview. No desktop capture and no real game.
    private void VerifyCompactGamingProfileForSmoke(string directory)
    {
        double oldWidth=Width,oldHeight=Height;
        try
        {
            Width=760;Height=620;UpdateLayout();
            GameTab26.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();GameShowSettings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
            var grid=(Grid)GameLibraryCard.Parent;
            var top=GamingHeroCard.TranslatePoint(new Point(),grid);
            var bottom=GameLibraryCard.TranslatePoint(new Point(),grid);
            var data=new{windowWidth=ActualWidth,windowHeight=ActualHeight,clientWidth=StudioRoot.ActualWidth,
                viewportWidth=PageScroll.ViewportWidth,commonParentWidth=grid.ActualWidth,
                row=Grid.GetRow(GameLibraryCard),col=Grid.GetColumn(GameLibraryCard),
                heroTop=top.Y,heroHeight=GamingHeroCard.ActualHeight,heroWidth=GamingHeroCard.ActualWidth,
                libraryTop=bottom.Y,libraryHeight=GameLibraryCard.ActualHeight,libraryWidth=GameLibraryCard.ActualWidth,
                profileVisible=GameProfilePane.IsVisible,expanded=GameAdditionalOptions.IsExpanded,
                heroVisible=GamingHeroCard.IsVisible,libraryVisible=GameLibraryCard.IsVisible};
            File.WriteAllText(Path.Combine(directory,"smoke-gaming-compact.json"),JsonSerializer.Serialize(data));
            GamingHeroCard.BringIntoView(new Rect(0,0,1,1));UpdateLayout();CaptureWindow(Path.Combine(directory,"smoke-gaming-compact.png"));
            if(grid!=GamingHeroCard.Parent || !data.profileVisible || !data.expanded || !data.heroVisible || !data.libraryVisible ||
                data.row!=1 || data.col!=0 || data.heroHeight<=0 || data.libraryHeight<=0 || data.heroWidth<=0 || data.libraryWidth<=0 ||
                data.libraryTop<data.heroTop+data.heroHeight-0.01 || StudioClientWidth>=1190)
                throw new InvalidOperationException("GAMING_COMPACT_PROFILE_GEOMETRY");
        }
        finally{Width=oldWidth;Height=oldHeight;GameTab25.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();}
    }

    private static bool HubError(Exception e)=>IsWallpaperError(e) || e is JsonException or System.Security.SecurityException;
    private void RefreshGamingHubControls()
    {
        syncingHub=true;
        try {
            var p=SelectedGame;recordHub.IsEnabled=CanEditGames && !hubHistoryDamaged && p!=null && GamingHubSessions.IsSupported(p);
            recordHub.IsChecked=p?.RecordSessions==true;SyncHubRecoveryControl(p);SyncWorkerControl(p);SyncCompactSettings(p);RefreshProfileLeaseControl();hubSensors.IsEnabled=CanEditGames && !hubHistoryDamaged;UpdateHubActions();
        }finally{syncingHub=false;}
    }
    private HubRecord[] ObserveHub(GameProfileObservation[] samples,bool consecutive,long tick)
    {
        if(hubHistoryDamaged)return [];
        var update=hubSessions.Advance(samples.Where(s=>s.Profile.WorkerGrant==Guid.Empty).ToArray(),consecutive,DateTimeOffset.UtcNow,tick);
        activeHub=update.Live;ObserveNextProfileFrameLease(samples,consecutive,tick);SyncFrameCaptureTargets();RenderHubLive();AppendHubSessions(update.Ended);ReconcileHardware();RefreshHubHardware();SyncEndpointBatch();return update.Ended;
    }
    private bool HubSensorDemand=>!gameWindowClosed && CanEditGames && !hubHistoryDamaged && hubSection.IsVisible && hubSection.IsExpanded &&
        hubSensors.IsChecked==true && activeHub.Any(s=>s.MatchedExecutable!=null) && profileRestrictions.SamplerScope(gaming)!=GameSamplerScope.Paused;
    private async void RefreshHubHardware()
    {
        long revision=++hubHardwareRevision;var target=HardwareTarget();var advisory=ScopePressure();var board=ScopeBoardDashboard();
        bool detail=HubSensorDemand;
        ObserveLogicalCpu(HubSensorDemand && profileRestrictions.SamplerScope(gaming)==GameSamplerScope.Full);
        if(!detail&&target==null&&advisory==null&&board==null){hubCpu.Reset();hubSystem.Text="";hubDevice.Text="";return;}
        long sampleNow=Environment.TickCount64;
        if(detail||target!=null||advisory!=null){
        var recording=MachineFor(target);var shared=NamedRuntimePilot.ReadV14SystemOnDemand();
        var before=detail||recording!=null?ReadOnlySystemCounters.Cpu(shared):default;
        double? cpu=hubCpu.Observe(before);var observedRam=ReadOnlySystemCounters.MemoryObservation(shared);var ram=observedRam.Value;
        sampleNow=Environment.TickCount64;
        if(advisory!=null){ApplyRamPressure(advisory,observedRam,sampleNow);UpdatePressureLabel(advisory);}
        if(recording!=null&&MachineFor(target)==recording)AcceptMachineSystem(recording,before,observedRam,sampleNow);
        hubSystem.Text=!HubSensorDemand?"":"Весь компьютер · CPU "+(cpu is {} c?$"{c:0.#} %":Missing)+"  ·  RAM "+
            (ram is {} m?$"{(m.Total-m.Available)/1073741824d:0.0} / {m.Total/1073741824d:0.0} ГиБ":Missing);
        }else{hubCpu.Reset();hubSystem.Text="";}
        hubDevice.Text=HubSensorDemand?"GPU устройства · "+Missing:"";
        if(profileRestrictions.SamplerScope(gaming)!=GameSamplerScope.Full){
            if(advisory!=null)gamingMemoryPressure.Read(advisory.Id,advisory.Generation,GameMemoryPool.BoardVram,null,null,sampleNow,sampleNow);
            return;
        }
        if(hubReadingGpu)return;
        long started=Environment.TickCount64;hubReadingGpu=true;
        try{
            var sample=await ProcessLoad.SharedGpu.Read();
            long now=Environment.TickCount64;
            if(revision==hubHardwareRevision && board!=null && now-started is >=0 and <=4000){AcceptBoardSample(board,sample,now);PublishGamingIslandContext();}
            if(revision==hubHardwareRevision && advisory!=null && PressureTarget() is {} verified && verified.Id==advisory.Id && verified.Generation==advisory.Generation &&
                now-started is >=0 and <=4000 && profileRestrictions.SamplerScope(gaming)==GameSamplerScope.Full){
                ApplyGpuPressure(advisory,sample,now);UpdatePressureLabel(advisory);PublishGamingIslandContext();
            }
            if(revision==hubHardwareRevision && now-started is >=0 and <=4000 && profileRestrictions.SamplerScope(gaming)==GameSamplerScope.Full && MachineFor(target) is {} actual){
                AcceptMachineGpu(actual,sample,now);
            }
            if(revision==hubHardwareRevision && HubSensorDemand && profileRestrictions.SamplerScope(gaming)==GameSamplerScope.Full &&
                now-started is >=0 and <=4000 && now-sample.Tick is >=0 and <=6000)
                hubDevice.Text=sample.Value is {Usage:null,UsedBytes:null,GraphicsMHz:null,TemperatureC:null,MemoryMHz:null,BoardWatts:null}?"GPU: недоступно (нет показаний NVML).":"NVIDIA #0 · показатели всей видеокарты, не процесса игры\n"+sample.Value.Text+"\nМощность платы: "+(sample.Value.BoardWatts is {} watts?$"{watts:0.#} Вт":Missing);
        }catch(Exception e) when(e is Win32Exception or InvalidOperationException or NotSupportedException){
            if(revision==hubHardwareRevision&&board!=null){boardSample=null;PublishGamingIslandContext();}
            if(revision==hubHardwareRevision && advisory!=null){
                long n=Environment.TickCount64;gamingMemoryPressure.Read(advisory.Id,advisory.Generation,GameMemoryPool.BoardVram,null,null,n,n);
                UpdatePressureLabel(advisory);PublishGamingIslandContext();
            }
        }
        finally{hubReadingGpu=false;}
    }
    private void RenderHubLive()
    {
        hubLive.Text=activeHub.Length==0?"Нет подтверждённых игровых сессий.":
            string.Join("\n",activeHub.Select(s=>$"{s.Game} · {TimeSpan.FromSeconds(s.ElapsedSeconds):g} · "+
                (s.MatchedExecutable==null?$"последнее подтверждение в {s.LastConfirmedUtc.ToLocalTime():HH:mm:ss}":s.Focus switch {GameFocusState.Foreground=>"активное окно",GameFocusState.Background=>"в фоне",_=>"фокус не подтверждён"})));
    }
    private static string EndLabel(HubEnd why)=>why switch{
        HubEnd.NoLongerRunning=>"игра больше не обнаружена", HubEnd.GenerationChanged=>"сменился процесс",_=>"наблюдение остановлено"};
    private void UpdateHubActions()
    {
        if(hubActions.Count!=4)return;
        bool editable=CanEditGames && !hubHistoryDamaged,any=savedHub.Length>0;
        hubPast.Visibility=any?Visibility.Visible:Visibility.Collapsed;
        hubActions[0].IsEnabled=hubActions[1].IsEnabled=editable && any;
        hubActions[2].IsEnabled=editable && hubPast.SelectedIndex>=0 && hubPast.SelectedIndex<savedHub.Length;
        hubActions[3].IsEnabled=editable && (any || unsavedHub.Count>0);
    }
    private void RenderHubHistory(){
        hubPast.ItemsSource=savedHub.Select(s=>
        $"{s.StartUtc.ToLocalTime():dd.MM HH:mm} · {s.Game} · {TimeSpan.FromSeconds(s.ElapsedSeconds):g} · {EndLabel(s.End)}").ToArray();UpdateHubActions();
    }
    private void AppendHubSessions(HubRecord[] ended)
    {
        if(!CanEditGames || hubHistoryDamaged)return;
        pendingScopes.AddRange(hubSessions.TakeEndedScopes());
        if(pendingScopes.Count>GameLibraryData.HistoryLimit)pendingScopes.RemoveRange(0,pendingScopes.Count-GameLibraryData.HistoryLimit);
        unsavedHub.AddRange(ended);
        if(unsavedHub.Count>GameLibraryData.HistoryLimit)unsavedHub.RemoveRange(0,unsavedHub.Count-GameLibraryData.HistoryLimit);
        UpdateHubActions();if(unsavedHub.Count==0){TryFlushSavedWindows(false);FlushHardware(savedHub,false);FlushLong(savedHub,false);return;}
        try {
            var next=unsavedHub.AsEnumerable().Reverse().Concat(GameLibrary.LoadHubHistory()).DistinctBy(r=>r.Id)
                .Take(GameLibraryData.HistoryLimit).ToArray();
            GameLibrary.SaveHubHistory(next);savedHub=next;unsavedHub.Clear();RenderHubHistory();hubNotice.Text="";TryFlushSavedWindows(true);FlushHardware(next,true);FlushLong(next,true);SyncComparisonReceipts(next);
        }catch(Exception e) when(HubError(e)){hubNotice.Text="Запись не подтверждена. История не заменена.";log.Write("gaming_hub_history_write_failed");}
    }
    private void RemoveHub(bool all)
    {
        int i=hubPast.SelectedIndex;
        if(!CanEditGames || hubHistoryDamaged || (savedHub.Length==0 && (!all || unsavedHub.Count==0)) || (!all && (i<0 || i>=savedHub.Length)))return;
        if(MessageBox.Show(this,all?"Очистить завершённые и ожидающие сохранения записи Gaming Hub? Активная сессия продолжит записываться.":"Удалить выбранную сессию?","Gaming Hub",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try{
            var expected=savedHub;
            var current=GameLibrary.ImportWorker().Rows; // Include durable pending receipts before resolving the deletion.
            if(all)expected=current;
            if(!expected.SequenceEqual(current)){savedHub=current;RenderHubHistory();hubNotice.Text="История изменилась. Выбери запись ещё раз.";return;}
            var next=all?Array.Empty<HubRecord>():current.Where(r=>r.Id!=expected[i].Id).ToArray();
            RevokeIslandLifecycle();RetireBeforeDelete(all?null:expected[i].Id);RemoveFrameHistory(all?null:expected[i].Id);RemoveMachine(all?null:expected[i].Id,next);RemoveLong(all?null:expected[i].Id,next,current);GameLibrary.SaveHubHistory(next);if(all){unsavedHub.Clear();pendingScopes.Clear();}SyncComparisonReceipts(next);savedHub=next;RenderHubHistory();
        }catch(Exception e) when(HubError(e)){hubNotice.Text="Удаление не подтверждено.";}
    }
    private void ExportHub(bool csv)
    {
        if(!CanEditGames || hubHistoryDamaged || savedHub.Length==0)return;
        var dlg=new SaveFileDialog{FileName="NEXORA-Gaming-Hub",Filter=csv?"CSV (*.csv)|*.csv":"JSON (*.json)|*.json",OverwritePrompt=false};
        if(dlg.ShowDialog(this)!=true)return;
        try{
            if(!string.Equals(Path.GetExtension(dlg.FileName),csv?".csv":".json",StringComparison.OrdinalIgnoreCase))return;
            WallpaperLibrary.RequireLocal(dlg.FileName,false);
            var contents=FormatHubExport(csv);
            using var f=new FileStream(dlg.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            f.Write(Encoding.UTF8.GetBytes(contents));f.Flush(true);hubNotice.Text="История экспортирована.";
        }catch(Exception e) when(HubError(e)){hubNotice.Text="Экспорт не выполнен. Выбери новое имя на локальном диске.";}
    }
    private static string Quote(string s){
        var trimmed=s.TrimStart();
        if(trimmed.Length>0 && "=+-@".Contains(trimmed[0]))s="'"+s;
        return "\""+s.Replace("\"","\"\"")+"\"";
    }
    partial void SyncFrameCaptureTargets();
    partial void InstallFrameReportImport(StackPanel target);
}
