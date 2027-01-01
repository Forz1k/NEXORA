using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly CheckBox hubRecoveryChoice=new(){Content="Сохранять длительность до последнего замера при аварийном выходе"};
    private HubEndpointWorker? endpointWriter;
    private readonly Dictionary<Guid,HubEndpoint> recentEndpoints=new();
    private HubEndpoint[] lastRequested=[];
    private long nextEndpointTick;
    private bool recoveryUnavailable;
    private void InstallHubRecoveryControl()
    {
        hubRecoveryChoice.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        hubRecoveryChoice.ToolTip="Не чаще одного раза в минуту при обычной игре. При перезапуске простой не прибавляется. Кадры и датчики в контрольную точку не входят.";
        GameRuleContents.Children.Add(hubRecoveryChoice);
        hubRecoveryChoice.Click+=(_,_)=>{
            if(syncingHub||!CanEditGames||recoveryUnavailable||SelectedGame is not {RecordSessions:true} p||p.WorkerGrant!=Guid.Empty)return;
            Guid grant=hubRecoveryChoice.IsChecked==true?Guid.NewGuid():Guid.Empty;
            ConfigureGameLibrary(gameLibrary.Put(p with{RecoveryGrant=grant}),p.Executable);
        };
    }
    private void SyncHubRecoveryControl(GameProfile? p)
    {
        hubRecoveryChoice.IsEnabled=CanEditGames&&!hubHistoryDamaged&&!recoveryUnavailable&&p is {RecordSessions:true}&&p.WorkerGrant==Guid.Empty&&GamingHubSessions.IsSupported(p);
        hubRecoveryChoice.IsChecked=p is {RecordSessions:true}&&p.RecoveryGrant!=Guid.Empty;
    }
    private void InitializeHubCheckpoints()
    {
        if(!CanEditGames||hubHistoryDamaged)return;
        try{
            var restored=GameLibrary.RecoverEndpoints(gameLibrary.Games);savedHub=restored.History;
            endpointWriter=new(GameLibrary);
            if(restored.Added>0)hubNotice.Text=$"Прерванных записей восстановлено: {restored.Added}. Учтено время только до последней сохранённой точки.";
        }catch(Exception e) when(HubError(e)){recoveryUnavailable=true;hubNotice.Text="Восстановление прерванной записи недоступно. Файлы не заменены.";}
    }
    private void SyncEndpointBatch(bool checkGrant=false,bool force=false)
    {
        if(endpointWriter==null || !CanEditGames||hubHistoryDamaged)return;
        var grants=gameLibrary.Games.Where(p=>p.RecordSessions&&p.RecoveryGrant!=Guid.Empty&&GamingHubSessions.IsSupported(p)).Select(p=>p.RecoveryGrant).ToHashSet();
        var live=activeHub.Where(s=>s.RecoveryGrant!=Guid.Empty&&grants.Contains(s.RecoveryGrant)).ToArray();
        // Retain a last confirmed endpoint on unknown/background observations or failed history commit.
        foreach(var s in live)if(s.StartUtc!=default)
            recentEndpoints[s.Id]=new(s.RecoveryGrant,new(s.Id,s.Game,s.StartUtc,s.ElapsedSeconds,s.ForegroundSeconds,HubEnd.ObservationStopped));
        var keep=live.Select(x=>x.Id).Concat(unsavedHub.Select(s=>s.Id)).ToHashSet();
        foreach(var p in recentEndpoints.ToArray())if(!keep.Contains(p.Key)||!grants.Contains(p.Value.Grant))recentEndpoints.Remove(p.Key);
        // Same profile can transition across generations before failed queued completion retries;
        // prefer its newest confirmed observation and do not resurrect an earlier grant.
        var next=recentEndpoints.Values.OrderByDescending(x=>x.Last.StartUtc).DistinctBy(x=>x.Grant)
            .Take(GameLibraryData.Limit).OrderBy(x=>x.Last.Id).ToArray();
        bool differentScope=!lastRequested.Select(x=>(x.Grant,x.Last.Id)).SequenceEqual(next.Select(x=>(x.Grant,x.Last.Id)));
        if(!differentScope && !force && (next.Length==0&&lastRequested.Length==0||Environment.TickCount64<nextEndpointTick))return;
        if(!differentScope&&!force&&next.SequenceEqual(lastRequested)&&!endpointWriter.Failed)return;
        bool revoke=checkGrant && lastRequested.Any(x=>!grants.Contains(x.Grant));
        nextEndpointTick=Environment.TickCount64+60_000;lastRequested=next;
        if(force||revoke){
            if(!endpointWriter.Flush(next))hubNotice.Text="Сохранение контрольных точек не подтверждено.";
        }else endpointWriter.Queue(next);
        if(endpointWriter.Failed)hubNotice.Text="Контрольная точка недоступна. Последние секунды могут не восстановиться.";
    }
    private void RetireBeforeDelete(Guid? target)
    {
        if(endpointWriter==null)return;
        var live=activeHub.Select(s=>s.Id).ToHashSet();
        var next=lastRequested.Where(x=>live.Contains(x.Last.Id) || target!=null&&x.Last.Id!=target.Value).ToArray();
        if(!endpointWriter.Flush(next))throw new IOException("checkpoint removal not confirmed");
        lastRequested=next;foreach(var id in recentEndpoints.Keys.Where(k=>!live.Contains(k)&&(target==null||k==target)).ToArray())recentEndpoints.Remove(id);
    }
}
