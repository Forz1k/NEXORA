using System;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly ComboBox frameTarget=new(){ MinWidth=160,HorizontalAlignment=HorizontalAlignment.Left,DisplayMemberPath="Label" };
    private readonly Button frameMeasure=new(){ Content="Измерить FPS · 30 с",IsEnabled=false,Margin=new(0,4,0,4) };
    private readonly TextBlock frameReceipt=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,4,0,4)};
    private sealed record FrameChoice(Guid Session,string Label,GameProcessGeneration Generation,string Image);
    private FrameChoice? measuring;
    private CancellationTokenSource? measureToken;
    private bool frameControlsInstalled;
    private readonly CheckBox liveFrameOpt=new(){Content="Показывать Present FPS во время разрешённого замера",Margin=new(0,6,0,2)};
    private readonly CheckBox frameAdvisories=new(){Content="Сообщать о заметных изменениях ритма кадров",Margin=new(0,2,0,2)};
    private CancellationTokenSource? advisoryLease,chartLease;
    private readonly CheckBox shareFrameChart=new(){Content="Передавать график FPS и времени кадров в свой остров",Margin=new(0,2,0,2)};
    // One coalescing UI slot per measurement; stale callbacks cannot recreate a retired choice.
    private sealed record MeterDelivery(FrameChoice Choice,long Capture,StreamFrameView? View);
    private long frameEpoch;
    private MeterDelivery? pendingFrames,visibleFrames;
    private int frameDispatch;
    partial void OnHubMeasuredWindow(Guid session,GameProcessGeneration generation,PresentMonFrameSummary summary);
    private void DeliverFrameView(FrameChoice choice,long epoch,StreamFrameView? view)
    {
        if(Dispatcher.HasShutdownStarted)return;
        Interlocked.Exchange(ref pendingFrames,new(choice,epoch,view));
        if(Interlocked.Exchange(ref frameDispatch,1)!=0)return;
        Dispatcher.BeginInvoke(() => {
            Volatile.Write(ref frameDispatch,0);var v=Interlocked.Exchange(ref pendingFrames,null);
            if(v==null || v.Capture!=frameEpoch || v.Choice!=measuring)return;
            visibleFrames=liveFrameOpt.IsChecked==true && runningProfileLease?.End.Pending==null && measureToken is {IsCancellationRequested:false} && FrameChoiceIsCurrent(v.Choice)?v:null;
            if(visibleFrames?.View is {} snapshot){
                var last=snapshot.Current;
                frameReceipt.Text=last is {} p && Stopwatch.GetElapsedTime(p.EndQpc).TotalSeconds is >=0 and <2?
                    $"Present FPS: {p.PresentFps:0.#} · время кадра {p.MeanMs:0.0} мс · учтено {snapshot.CoveredSeconds:0.0} с." :
                    "Present FPS: недоступно · ждём свежего непрерывного окна в фокусе игры.";
            }else
                frameReceipt.Text="Текущее значение FPS скрыто. Итог относится только к завершённому окну.";
            PublishGamingIslandContext();
        });
    }

    partial void InstallFrameReportImport(StackPanel target)
    {
        if(frameControlsInstalled)return;frameControlsInstalled=true;InstallGamingIslandSource(target);InstallProfileLeaseSettings(target);
        target.Children.Add(new TextBlock{Text="Измерение PresentMon · только выбранная игра, без записи экрана. После запуска вернись в игру. Результат относится к этой выборке, а не ко всей сессии.",TextWrapping=TextWrapping.Wrap});
        liveFrameOpt.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        target.Children.Add(frameTarget);target.Children.Add(liveFrameOpt);frameAdvisories.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        shareFrameChart.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");target.Children.Add(shareFrameChart);target.Children.Add(frameAdvisories);target.Children.Add(frameMeasure);target.Children.Add(frameReceipt);
        frameTarget.SelectionChanged+=(_,_)=>frameMeasure.IsEnabled=measureToken!=null || frameTarget.SelectedItem is FrameChoice;
        shareFrameChart.Unchecked+=(_,_)=>{chartLease?.Cancel();if(measureToken!=null)shareFrameChart.IsEnabled=false;PublishGamingIslandContext();};
        shareHubIsland.Unchecked+=(_,_)=>{chartLease?.Cancel();if(measureToken!=null)shareFrameChart.IsEnabled=false;};
        frameAdvisories.Unchecked+=(_,_)=>{advisoryLease?.Cancel();if(measureToken!=null)frameAdvisories.IsEnabled=false;PublishGamingIslandContext();};
        liveFrameOpt.Unchecked+=(_,_)=>{
            advisoryLease?.Cancel();chartLease?.Cancel();visibleFrames=null;
            if(measureToken!=null){liveFrameOpt.IsEnabled=false;frameReceipt.Text="Текущее значение FPS скрыто. Замер продолжается.";}
            PublishGamingIslandContext();
        };
        Closed+=(_,_)=>measureToken?.Cancel();
        frameMeasure.Click+=async (_,_)=>{
            if(measureToken!=null){
                measureToken.Cancel();visibleFrames=null;frameReceipt.Text="Останавливаем измерение. Текущее значение FPS скрыто.";
                PublishGamingIslandContext();return;
            }
            if(frameTarget.SelectedItem is not FrameChoice pick || !FrameChoiceIsCurrent(pick))return;
            using var cancel=new CancellationTokenSource();measuring=pick;measureToken=cancel;long epoch=++frameEpoch;
            bool alerts=liveFrameOpt.IsChecked==true && frameAdvisories.IsChecked==true;
            using var events=alerts?CancellationTokenSource.CreateLinkedTokenSource(cancel.Token):null;
            bool charts=shareHubIsland.IsChecked==true && liveFrameOpt.IsChecked==true && shareFrameChart.IsChecked==true;
            using var chart=charts?CancellationTokenSource.CreateLinkedTokenSource(cancel.Token):null;
            chartLease=chart;shareFrameChart.IsEnabled=charts;
            advisoryLease=events;frameAdvisories.IsEnabled=alerts;
            frameMeasure.Content="Остановить измерение";frameTarget.IsEnabled=false;
            // A capture started without a live callback cannot acquire one halfway through.
            // A capture started with one can still be revoked immediately; next click is a new choice.
            liveFrameOpt.IsEnabled=liveFrameOpt.IsChecked==true;
            frameReceipt.Text="Измерение: "+pick.Label+". Переключись в окно игры.";
            try
            {
                var result=liveFrameOpt.IsChecked==true
                    ?await PresentMonGameCapture.RunLiveAdvisoryWindowAsync(pick.Image,pick.Generation,v=>DeliverFrameView(pick,epoch,v),cancel.Token,alerts?new GamingEventScope(pick.Session,pick.Generation):null,events?.Token??default,chart?.Token??default)
                    :await PresentMonGameCapture.RunAsync(pick.Image,pick.Generation,cancel.Token);
                if(cancel.IsCancellationRequested || !FrameChoiceIsCurrent(pick))frameReceipt.Text="Измерение отменено. Данные не сохранены.";
                else if(result.Summary is {} s)
                {
                    OnHubMeasuredWindow(pick.Session,pick.Generation,s);
                    static string Num(double? n)=>n is {} value?value.ToString("0.#"):"н/д";
                    string Tail(double? value,int n)=>value!=null?Num(value)+" FPS":s.Frames<n?$"недостаточно кадров ({s.Frames} из {n})":"не подтверждён источником";
                    frameReceipt.Text=$"{pick.Label} · вызовы Present (не показанные кадры)\n"+
                        $"Среднее {Num(s.AverageFps)} FPS · пик среди окон ≈1 с: {Num(s.PeakWindowFps)} FPS\n"+
                        $"1% Low: {Tail(s.Low1Fps,300)} · 0,1% Low: {Tail(s.Low01Fps,5000)}\n"+
                        $"Учтено {s.Frames} интервалов, {s.CoveredSeconds:0.0} с при наблюдаемом фокусе игры; исключено: {s.ExcludedIntervals}.";
                }
                else frameReceipt.Text=result.Status switch
                {
                    "install-location" or "provider-not-installed" or "provider-pin" =>
                        "FPS недоступен. Требуется оригинальный PresentMon 2.6.1 x64 в защищённом каталоге Program Files\\NEXORA-PresentMon. Приложение не устанавливает его самостоятельно.",
                    "ambiguous-swapchain"=>"FPS недоступен: несколько цепочек вывода. Они не объединены.",
                    "insufficient-foreground" or "focus-coverage"=>"FPS недоступен: недостаточно подтверждённых интервалов в окне игры.",
                    "verified-package-required" or "watchdog-pin" or "watchdog-origin"=>"FPS недоступен: нужен проверенный комплект Studio с модулем безопасной остановки. Замер без него не запускается.",
                    "watchdog-lost" or "trace-stop-unconfirmed" or "watchdog-cleanup-unverified"=>"Замер остановлен: работа защитного модуля или завершение сбора не подтверждены.",
                    "target-changed"=>"Игровой процесс завершён или изменился. Замер не сохранён.",
                    _=>"FPS недоступен: "+result.Status+". Права Windows и параметры античита не изменялись."
                };
            }
            finally
            {
                chartLease=null;shareFrameChart.IsEnabled=true;advisoryLease=null;frameAdvisories.IsEnabled=true;visibleFrames=null;measuring=null;measureToken=null;liveFrameOpt.IsEnabled=true;frameMeasure.Content="Измерить FPS · 30 с";frameTarget.IsEnabled=true;SyncFrameCaptureTargets();
            }
        };
        SyncFrameCaptureTargets();
    }

    // Existing safe-mode smoke only. Exercise the actual WPF Unchecked event against a numeric marker;
    // no selected executable, authenticated channel, collector or target process is created.
    private void VerifyFrameMeterRevocationSmoke()
    {
        if(!safeMode || CanEditGames || !frameControlsInstalled || hubLink!=null || shareHubIsland.IsChecked==true ||
            measureToken!=null || measuring!=null || frameMeasure.IsEnabled || frameTarget.Items.Count!=0)
            throw new InvalidOperationException("FRAME_REVOKE_SMOKE_SCOPE");
        string prior=frameReceipt.Text;bool enabled=liveFrameOpt.IsEnabled;bool? choice=liveFrameOpt.IsChecked;
        using var syntheticLease=new CancellationTokenSource();
        try{
            liveFrameOpt.IsEnabled=true;liveFrameOpt.IsChecked=true;measureToken=syntheticLease;
            frameReceipt.Text="SYNTHETIC_517_PRESENT_FPS";liveFrameOpt.IsChecked=false;
            if(liveFrameOpt.IsEnabled || visibleFrames!=null || frameReceipt.Text.Contains("517",StringComparison.Ordinal) ||
               !frameReceipt.Text.Contains("скрыто",StringComparison.Ordinal) || hubLink!=null)
                throw new InvalidOperationException("FRAME_REVOKE_DID_NOT_CLEAR");
        }finally{
            measureToken=null;liveFrameOpt.IsChecked=choice;liveFrameOpt.IsEnabled=enabled;frameReceipt.Text=prior;
        }
    }

    private bool FrameChoiceIsCurrent(FrameChoice choice)=>CanEditGames && ArmedGames.Any(p=>p.RecordSessions &&
        p.Paths().Contains(choice.Image,StringComparer.OrdinalIgnoreCase)) && activeHub.Any(p=>p.Id==choice.Session &&
        p.Generation==choice.Generation && string.Equals(p.MatchedExecutable,choice.Image,StringComparison.OrdinalIgnoreCase));

    partial void SyncFrameCaptureTargets()
    {
        if(!frameControlsInstalled)return;RefreshProfileLeaseControl();PublishGamingIslandContext();
        if(measuring!=null && !FrameChoiceIsCurrent(measuring) && !CleanProfileCompletion(measuring)){
            measureToken?.Cancel();visibleFrames=null;frameReceipt.Text="Целевой процесс изменился. Текущее значение FPS скрыто.";
        }
        var previous=frameTarget.SelectedItem as FrameChoice;
        var now=activeHub.Where(s=>s.MatchedExecutable!=null).Select(s=>new FrameChoice(s.Id,s.Game+" · PID "+s.Generation.Pid,
            s.Generation,s.MatchedExecutable!)).Where(FrameChoiceIsCurrent).ToArray();
        if(!(frameTarget.ItemsSource as FrameChoice[] ?? []).SequenceEqual(now))
        {
            frameTarget.ItemsSource=now;
            frameTarget.SelectedItem=now.FirstOrDefault(x=>x.Session==previous?.Session) ?? (now.Length==1?now[0]:null);
        }
        frameMeasure.IsEnabled=measureToken!=null || frameTarget.SelectedItem is FrameChoice;
    }
}
