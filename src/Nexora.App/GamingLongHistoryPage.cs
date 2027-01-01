using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow{
    private readonly CheckBox keepProfileFrames=new(){Content="Сохранять итоги длинных замеров до закрытия Studio",Margin=new(0,2,0,4)};
    private readonly TextBlock longDetails=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,5),Visibility=Visibility.Collapsed};
    private LongFrameReceipt[] savedLong=[];
    private readonly Dictionary<Guid,LongFrameReceipt> pendingLong=[];
    private Guid longConsent;
    private bool longDamaged;
    private long nextLongWrite;
    private void InstallLongPreference(StackPanel target){
        keepProfileFrames.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        keepProfileFrames.ToolTip="Учитывается только если включено до начала замера. Сохраняет сводку без отдельных кадров и пути к игре. При снятии флажка ещё не записанные сводки удаляются.";
        target.Children.Add(keepProfileFrames);
        if(CanEditGames)try{savedLong=GameLibrary.ReadLongFrames();}catch(Exception e)when(HubError(e)){longDamaged=true;}
        keepProfileFrames.IsEnabled=CanEditGames&&!hubHistoryDamaged&&!longDamaged;
        keepProfileFrames.Checked+=(_,_)=>{if(keepProfileFrames.IsEnabled&&CanEditGames)longConsent=Guid.NewGuid();};
        keepProfileFrames.Unchecked+=(_,_)=>{longConsent=Guid.Empty;pendingLong.Clear();};
    }
    private Guid CaptureLongPreference()=>CanEditGames&&!longDamaged&&keepProfileFrames.IsChecked==true?longConsent:Guid.Empty;
    partial void OnHubVerifiedLongWindow(Guid session,GameProcessGeneration generation,StreamFrameTotals totals,string endReason,Guid saveAtStart){
        if(saveAtStart==Guid.Empty||CaptureLongPreference()!=saveAtStart||gameWindowClosed||hubHistoryDamaged||
            measuring is not {} m||runningProfileLease?.Ticket.Session!=session||m.Session!=session||m.Generation!=generation||
            measureToken is not {IsCancellationRequested:false} || !FrameChoiceIsCurrent(m) || !activeHub.Any(s=>s.Id==session&&s.Generation==generation))return;
        if(LongFrameReceipt.From(session,totals,endReason) is not {} r||pendingLong.ContainsKey(session)||pendingLong.Count>=GameLibraryData.HistoryLimit)return;
        pendingLong.Add(session,r);
    }
    private void RetainLong(IEnumerable<Guid> live){
        var ids=live.Concat(unsavedHub.Select(x=>x.Id)).Concat(savedHub.Select(x=>x.Id)).ToHashSet();
        foreach(var id in pendingLong.Keys.Where(x=>!ids.Contains(x)).ToArray())pendingLong.Remove(id);
    }
    private void FlushLong(HubRecord[] confirmed,bool prune){
        if(longDamaged||(!prune&&(pendingLong.Count==0||Environment.TickCount64<nextLongWrite)))return;
        var ids=confirmed.Select(x=>x.Id).ToHashSet();var ready=pendingLong.Values.Where(w=>ids.Contains(w.Session)).ToArray();
        if(ready.Length==0&&(!prune||savedLong.All(r=>ids.Contains(r.Session))))return;
        nextLongWrite=Environment.TickCount64+25000;
        try{
            savedLong=GameLibrary.ReconcileLongFrames(ready,confirmed);foreach(var r in ready)pendingLong.Remove(r.Session);
            RefreshSessionReport(false);
        }catch(Exception e)when(HubError(e)){hubNotice.Text="Сессия учтена. Сохранение длинного замера не подтверждено.";}
    }
    private void RemoveLong(Guid? id,HubRecord[] next,HubRecord[] current){
        if(longDamaged)throw new InvalidDataException("Длинные измерения недоступны");
        savedLong=GameLibrary.ReconcileLongFrames([],next,current);
        if(id is {} target)pendingLong.Remove(target);else pendingLong.Clear();
    }
    private void UseLongMetricCards(LongFrameReceipt r){
        reportGrid.Visibility=Visibility.Visible;
        reportMetricValues[0].Text=r.Mean.ToString("0.#");reportMetricValues[1].Text=r.MaxWindow?.ToString("0.#")??"—";
        reportMetricValues[2].Text=r.Low1?.ToString("0.#")??"—";reportMetricValues[3].Text=$"{r.Seconds:0.#} с";
        reportMetricValues[1].ToolTip="Пик среди подтверждённых секундных окон этого длинного замера.";
        reportMetricValues[2].ToolTip=r.Low1.HasValue?"Основан на самых долгих 1% сырых интервалов.":"Нужно не менее 300 принятых интервалов.";
    }
    private void ShowLong(Guid? id){
        longDetails.Text="";longDetails.Visibility=Visibility.Collapsed;
        if(savedLong.FirstOrDefault(x=>x.Session==id) is not {} r)return;
        string Tail(double? f)=>f is {} v?$"{v:0.#} FPS":"недостаточно кадров";
        string why=r.End switch{LongEnd.ForegroundLost=>"игра потеряла фокус",LongEnd.TargetExited=>"игра закрылась",_=>"лимит замера"};
        longDetails.Text=$"Длинный замер · {r.Seconds:0.#} с измеренного участка\n"+
            $"Средний Present: {r.Mean:0.#} FPS · 1% Low: {Tail(r.Low1)} · 0,1% Low: {Tail(r.Low01)}\n"+
            $"Пик по секундным окнам: {(r.MaxWindow is {} peak?$"{peak:0.#} FPS":"недоступно")}. Принято {r.Frames}, исключено {r.Excluded} интервалов. Остановка: {why}. "+
            (r.ObservedPrefix?"Подтверждена только полученная часть перед остановкой. ":"")+"Не среднее за всю сессию.";
        longDetails.Visibility=Visibility.Visible;
    }
}
