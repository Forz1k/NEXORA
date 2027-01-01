using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow
{
    private readonly CheckBox nextGameFrameOpt=new(){Content="Измерить следующий запуск выбранной игры · до 10 минут",Margin=new(0,6,0,2)};
    private readonly TextBlock nextGameState=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,2,0,8)};
    private readonly NextFrameLeasePolicy frameArm=new();
    private NextFrameLeasePolicy.Grant? frameGrant;
    private ProfileLeaseAuthority? runningProfileLease;
    private bool profileControlsInstalled,settingGrant;
    partial void OnHubVerifiedLongWindow(Guid session,GameProcessGeneration generation,StreamFrameTotals totals,string endReason,Guid saveAtStart);
    private void InstallProfileLeaseSettings(StackPanel panel){
        profileControlsInstalled=true;
        nextGameFrameOpt.ToolTip="Одноразовое разрешение только для основного EXE выбранного профиля и одного будущего запуска. Требуется закрытая игра до старта. При потере фокуса сбор завершается, автоматически не возобновляется. После перезапуска NEXORA разрешение исчезает.";
        nextGameFrameOpt.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        panel.Children.Add(nextGameFrameOpt);InstallLongPreference(panel);panel.Children.Add(nextGameState);
        nextGameFrameOpt.Checked+=(_,_)=>{
            if(settingGrant)return;
            if(!CanArmProfile() || SelectedGame is not {} p){ClearNextGrant(true);return;}
            frameGrant=new(Guid.NewGuid(),p.Executable);frameArm.Observe(frameGrant,[],false,default,0,Environment.TickCount64,true,true);
            nextGameState.Text="Ждём следующий запуск: "+p.Name+" ("+Path.GetFileName(p.Executable)+"). Замер не начат.";
        };
        nextGameFrameOpt.Unchecked+=(_,_)=>{if(!settingGrant)ClearNextGrant(true);};
        Closed+=(_,_)=>ClearNextGrant(true);
        RefreshProfileLeaseControl();
    }
    private bool CanArmProfile()=>CanEditGames && !gameWindowClosed && !hubHistoryDamaged && !frameArm.Fault && !PresentMonGameCapture.ProfileSourceQuarantined &&
        NamedRuntimePilot.HasIslandPortableAnchor && SelectedGame is {RecordSessions:true,WorkerGrant:var worker} p && worker==Guid.Empty &&
        GamingHubSessions.IsSupported(p) && GameProcessProbe.IsLocalGamePath(p.Executable) && ArmedGames.Count(q=>q.Paths().Contains(p.Executable,StringComparer.OrdinalIgnoreCase))==1;
    private bool StillPermits(NextFrameLeasePolicy.Grant g)=>CanArmProfile() && frameGrant==g &&
        string.Equals(SelectedGame?.Executable,g.ExactImage,StringComparison.OrdinalIgnoreCase);
    private void ClearNextGrant(bool stop){
        var old=frameGrant;frameGrant=null;
        if(stop){_ = frameArm.EndByUser();if(runningProfileLease!=null){measureToken?.Cancel();visibleFrames=null;}}
        settingGrant=true;try{nextGameFrameOpt.IsChecked=false;}finally{settingGrant=false;}
        if(old!=null && stop)nextGameState.Text="Разрешение отозвано. Новый автоматический замер не начнётся.";
    }
    private void RefreshProfileLeaseControl(){
        if(!profileControlsInstalled)return;
        if(frameGrant is {} g && !StillPermits(g))ClearNextGrant(true);
        nextGameFrameOpt.IsEnabled=frameGrant!=null || (measureToken==null && CanArmProfile());
        if(frameArm.Fault || PresentMonGameCapture.ProfileSourceQuarantined){
            nextGameFrameOpt.IsEnabled=false;nextGameState.Text="Новый сбор заблокирован: завершение предыдущего источника не подтверждено.";
        }
    }
    private void ObserveNextProfileFrameLease(GameProfileObservation[] samples,bool consecutive,long started){
        if(!profileControlsInstalled || frameGrant is not {} grant)return;
        if(!StillPermits(grant)){ClearNextGrant(true);return;}
        var (decision,target,now)=ProfileLeaseScan(frameArm,grant,activeHub,samples,consecutive,started,measureToken==null);
        if(decision.Action==NextFrameLeasePolicy.Action.Stop){
            // The collector independently checks focus, held process, stale authority and its deadline.
            // Ambiguity/revocation cancels; no partial report is accepted from ambiguous history.
            if(runningProfileLease!=null){measureToken?.Cancel();visibleFrames=null;}return;
        }
        if(runningProfileLease is {} existing && target==existing.Ticket.Target)existing.Heartbeat(now);
        if(decision.Action!=NextFrameLeasePolicy.Action.Arm || decision.Ticket is not {} t)return;
        if(!GameProcessProbe.IsSameForegroundGeneration(t.Target)||!frameArm.TryTakeStart(t,Environment.TickCount64,target)){
            frameArm.Quiesced(t,true);ClearNextGrant(false);nextGameState.Text="Запуск не подтверждён в фокусе. Измерение не начато.";return;}
        _=RunNextProfileLease(grant,t);
    }
    private static (NextFrameLeasePolicy.Decision Decision,GameProcessGeneration Target,long Now) ProfileLeaseScan(
        NextFrameLeasePolicy frameArm,NextFrameLeasePolicy.Grant grant,HubLive[] activeHub,GameProfileObservation[] samples,bool consecutive,long started,bool slotFree){
        var p=samples.Where(s=>s.Profile.RecordSessions&&s.Profile.WorkerGrant==Guid.Empty&&GamingHubSessions.IsSupported(s.Profile)).ToArray();
        bool complete=p.Length>0 && p.Any(s=>s.Profile.Executable.Equals(grant.ExactImage,StringComparison.OrdinalIgnoreCase));
        bool prompt=Stopwatch.GetElapsedTime(started).TotalMilliseconds is >=0 and <4000;
        var active=p.Where(x=>x.Presence!=GamePresence.NotRunning).ToArray();
        var target=complete&&consecutive&&prompt&&active.Length==1&&active[0].Presence==GamePresence.Running&&!active[0].HubAmbiguous&&
            active[0].Focus==GameFocusState.Foreground && string.Equals(active[0].MatchedExecutable,grant.ExactImage,StringComparison.OrdinalIgnoreCase)&&
            GameProcessProbe.IsSameForegroundGeneration(active[0].Generation)?active[0].Generation:default;
        bool absent=complete&&consecutive&&prompt&&active.Length==0;
        long now=Environment.TickCount64;
        return (frameArm.Observe(grant,activeHub,absent,target,now,now,true,slotFree,target.IsVerified&&activeHub.Length==0),target,now);
    }
    private async Task RunNextProfileLease(NextFrameLeasePolicy.Grant grant,NextFrameLeasePolicy.Ticket t){
        if(measureToken!=null || !StillPermits(grant)){frameArm.Quiesced(t,true);ClearNextGrant(false);return;}
        using var cancel=new CancellationTokenSource();
        var pick=new FrameChoice(t.Session,SelectedGame!.Name,t.Target,grant.ExactImage);
        var authority=new ProfileLeaseAuthority(t);runningProfileLease=authority;measuring=pick;measureToken=cancel;long epoch=++frameEpoch;
        bool live=liveFrameOpt.IsChecked==true,alerts=live&&frameAdvisories.IsChecked==true,charts=live&&shareHubIsland.IsChecked==true&&shareFrameChart.IsChecked==true;
        using var events=alerts?CancellationTokenSource.CreateLinkedTokenSource(cancel.Token):null;
        using var chart=charts?CancellationTokenSource.CreateLinkedTokenSource(cancel.Token):null;
        advisoryLease=events;chartLease=chart;liveFrameOpt.IsEnabled=live;frameAdvisories.IsEnabled=alerts;shareFrameChart.IsEnabled=charts;
        frameMeasure.Content="Остановить измерение";frameMeasure.IsEnabled=true;frameTarget.IsEnabled=false;
        nextGameState.Text="Запрошен одноразовый замер · максимум 10 минут. Сворачивание игры завершит замер.";
        var saveAtStart=CaptureLongPreference();bool quiet=false;
        try{
            var result=await PresentMonGameCapture.CaptureProfileWindow(pick.Image,authority,v=>{if(live)DeliverFrameView(pick,epoch,v);},
                cancel.Token,alerts?new GamingEventScope(t.Session,t.Target):null,events?.Token??default,chart?.Token??default);
            quiet=result.Quiet;
            if(!quiet)nextGameState.Text="Завершение источника не подтверждено. Повторный запуск заблокирован.";
            else if(cancel.IsCancellationRequested || !StillPermits(grant))nextGameState.Text="Замер отозван или контекст изменился. Данные не сохранены.";
            else if(result.Totals is {Frames:>1,AveragePresentFps:{} avg} totals && totals.CoveredSeconds>=1){
                string Tail(double? f)=>f is {} v?$"{v:0.#} FPS":"недостаточно данных";
                string end=result.Status.StartsWith("foreground-ended",StringComparison.Ordinal)?"потерян фокус игры":
                    result.Status.StartsWith("target-exited",StringComparison.Ordinal)?"игра закрыта":"лимит замера";
                nextGameState.Text=$"Измеренный участок: {totals.CoveredSeconds:0.#} с, {totals.Frames} интервалов. Средний Present FPS {avg:0.#}; 1% Low: {Tail(totals.Low1PresentFps)}; 0,1% Low: {Tail(totals.Low01PresentFps)}. Остановка: {end}. Это не статистика всей игры.";
                OnHubVerifiedLongWindow(t.Session,t.Target,totals,result.Status,saveAtStart);
            }else nextGameState.Text="Достоверный кадровый замер недоступен ("+result.Status+"). Автоматического повтора не будет.";
        }finally{
            frameArm.Quiesced(t,quiet);runningProfileLease=null;measureToken=null;measuring=null;visibleFrames=null;chartLease=null;advisoryLease=null;
            ClearNextGrant(false);frameTarget.IsEnabled=true;liveFrameOpt.IsEnabled=true;frameAdvisories.IsEnabled=true;shareFrameChart.IsEnabled=true;
            frameMeasure.Content="Измерить FPS · 30 с";SyncFrameCaptureTargets();
        }
    }
}
