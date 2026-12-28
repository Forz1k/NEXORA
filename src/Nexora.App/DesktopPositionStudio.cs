using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private DesktopWidgetPositionSupport positionSupport = DesktopWidgetPositionSupport.Unavailable;
    private DesktopWidgetPositionInspection? positionLoaded;
    private DesktopWidgetPlacement[] positionLoadedRows = [];
    private bool positionLoadedWorker, positionUiSync, positionHostedQa, positionLoadedTargetsCurrent;
    private Func<bool>? positionHostedReloadConsent;
    private DesktopWidgetPositionStore PositionStore => new(store.DirectoryPath);

    private static bool SamePositionRows(IEnumerable<DesktopWidgetPlacement> a, IEnumerable<DesktopWidgetPlacement> b) =>
        a.OrderBy(p=>p.Kind,StringComparer.Ordinal).ThenBy(p=>p.Slot).SequenceEqual(b.OrderBy(p=>p.Kind,StringComparer.Ordinal).ThenBy(p=>p.Slot));
    private static bool SamePositionInspection(DesktopWidgetPositionInspection? a, DesktopWidgetPositionInspection b) =>
        a is not null && a.Status != DesktopWidgetPositionStatus.Unavailable && b.Status != DesktopWidgetPositionStatus.Unavailable &&
        a.Status == b.Status && a.Base?.Stamp == b.Base?.Stamp && a.MarkerFile == b.MarkerFile &&
        a.SidecarFile == b.SidecarFile && a.Snapshot?.Stamp == b.Snapshot?.Stamp;
    private static bool MatchesPositionBase(DesktopWidgetPositionInspection view, byte[]? bytes, DesktopWidgetPlacement[] rows) =>
        view.Status != DesktopWidgetPositionStatus.Unavailable && (bytes is null ? view.Base is null :
            view.Base is { } basis && basis.Stamp.Layout.Sha256 == Convert.ToHexString(SHA256.HashData(bytes)) &&
            basis.Rows.SequenceEqual(rows));
    private static string? LivePositionTarget(string display)
    {
        try { return DesktopWorkerWallpaper.DisplayToken(display); }
        catch(Exception ex) when(DesktopWorkerWallpaper.Expected(ex)){ return null; }
    }
    private static bool PositionTargetsCurrent(DesktopWidgetPositionInspection view) =>
        view.Snapshot is not { } overlay || overlay.Entries.All(p=>LivePositionTarget(p.Display)==p.TargetToken);

    // Opening/reloading is read-only. A failed receipt or monitor mismatch never
    // authorizes replacement of either the sidecar or the existing layout.
    private DesktopWidgetPlacement[] LoadPositionBasis(byte[]? raw, DesktopWidgetPlacement[] basis)
    {
        var ps=PositionStore;
        positionSupport=ps.ProbeSupport();positionLoaded=null;
        positionLoadedRows=basis;positionLoadedWorker=false;positionLoadedTargetsCurrent=false;
        if(positionSupport==DesktopWidgetPositionSupport.NotSupportedAbsent)
            positionLoadedWorker=DesktopWorkerWidgetSettings.Enabled(store.DirectoryPath);
        else if(positionSupport==DesktopWidgetPositionSupport.Supported)
        {
            var view=ps.Inspect();
            if(MatchesPositionBase(view,raw,basis))
            {
                positionLoaded=view;positionLoadedWorker=view.Base?.Stamp.WorkerEnabled==true;
                positionLoadedTargetsCurrent=PositionTargetsCurrent(view);
                if(positionLoadedTargetsCurrent&&view.Snapshot is { } snapshot)positionLoadedRows=snapshot.EffectiveLayout.ToArray();
            }
        }
        return positionLoadedRows;
    }

    private bool CurrentDesktopPositionDraft()
    {
        var ps=PositionStore;var support=ps.ProbeSupport();
        if(support!=positionSupport)return false;
        if(support==DesktopWidgetPositionSupport.NotSupportedAbsent)return true;
        if(support!=DesktopWidgetPositionSupport.Supported)return false;
        var now=ps.Inspect();return SamePositionInspection(positionLoaded,now)&&PositionTargetsCurrent(now);
    }

    private sealed class PositionWriteException(string message):IOException(message);
    private static PositionWriteException PositionConflict()=>new("Раскладка, экран или позиция изменились. Обнови позиции и проверь черновик.");
    private DesktopWidgetPositionStore.WriterLease? AcquirePositionWriter(DesktopWidgetPositionStore ps)
    {
        var support=ps.ProbeSupport();
        if(support==DesktopWidgetPositionSupport.NotSupportedAbsent)return null; // only verified unsupported + absent
        if(support==DesktopWidgetPositionSupport.Supported&&ps.TryAcquireWriter() is { } writer)return writer;
        throw new PositionWriteException("Позиции недоступны или заняты. Повтори обновление; исходные файлы не перезаписываются.");
    }
    private static void FencePosition(DesktopWidgetPositionStore ps,DesktopWidgetPositionStore.WriterLease lease,DesktopWidgetPositionInspection expected)
    {
        var now=ps.Inspect(lease);if(!SamePositionInspection(expected,now)||!PositionTargetsCurrent(now))throw PositionConflict();
    }
    private DesktopWidgetPositionInspection CurrentPositionWrite(DesktopWidgetPositionStore ps,DesktopWidgetPositionStore.WriterLease lease)
    {
        var now=ps.Inspect(lease);
        if(positionSupport!=DesktopWidgetPositionSupport.Supported||!SamePositionInspection(positionLoaded,now)||!PositionTargetsCurrent(now))throw PositionConflict();
        return now;
    }
    private static DesktopWidgetPositionInspection FreezePosition(DesktopWidgetPositionStore ps,DesktopWidgetPositionStore.WriterLease lease,DesktopWidgetPositionInspection expected)
    {
        FencePosition(ps,lease,expected);
        if(expected.Snapshot is not { Interactive:true } before)return expected;
        var disabled=ps.TryDisable(lease,before.Stamp)??throw PositionConflict();
        var next=ps.Inspect(lease);
        if(next.Snapshot?.Stamp!=disabled.Stamp||next.Base?.Stamp!=expected.Base?.Stamp||next.MarkerFile!=expected.MarkerFile||
            disabled.Interactive||!disabled.EffectiveLayout.SequenceEqual(before.EffectiveLayout)||!PositionTargetsCurrent(next))throw PositionConflict();
        return next;
    }
    private void AcceptPositionBasis(DesktopWidgetPositionInspection view,DesktopWidgetPlacement[] rows,bool worker)
    {
        positionLoaded=view;positionSupport=DesktopWidgetPositionSupport.Supported;positionLoadedRows=rows;positionLoadedWorker=worker;positionLoadedTargetsCurrent=true;
    }
    private DesktopWidgetPositionInspection WritePositionBase(DesktopWidgetPositionStore ps,DesktopWidgetPositionStore.WriterLease lease,
        DesktopWidgetPositionInspection prior,DesktopWidgetPlacement[] next)
    {
        var stage=SaveDesktopWidgetLayoutCore(next,()=>FencePosition(ps,lease,prior))??throw PositionConflict();
        var after=ps.Inspect(lease);
        // A base write may invalidate the enabling marker and make the old
        // sidecar stale. Neither can be silently replaced between our steps.
        if(!MatchesPositionBase(after,desktopWidgetSnapshot,next)||after.Base?.Stamp.Layout.Identity!=stage||after.MarkerFile!=prior.MarkerFile||
            after.SidecarFile!=prior.SidecarFile||after.Snapshot is { Interactive:true })throw PositionConflict();
        return after;
    }
    private DesktopWidgetPositionInspection WritePositionMarker(DesktopWidgetPositionStore ps,DesktopWidgetPositionStore.WriterLease lease,
        DesktopWidgetPositionInspection prior,bool enabled)
    {
        FencePosition(ps,lease,prior);
        var stage=DesktopWorkerWidgetSettings.Save(store.DirectoryPath,enabled?desktopWidgetSnapshot:null,()=>FencePosition(ps,lease,prior));
        var after=ps.Inspect(lease);
        if(after.Status==DesktopWidgetPositionStatus.Unavailable||after.Base?.Stamp.Layout!=prior.Base?.Stamp.Layout||
            after.SidecarFile!=prior.SidecarFile||(stage is { } id?after.MarkerFile?.Identity!=id:after.MarkerFile!=prior.MarkerFile)||
            (after.Base?.Stamp.WorkerEnabled==true)!=enabled||
            (!enabled&&after.MarkerFile is { } disabled&&disabled.Sha256!=Convert.ToHexString(SHA256.HashData("disabled"u8))))throw PositionConflict();
        return after;
    }

    // Ordinary settings apply preserves accepted effective coordinates, but
    // ends the previous interactive epoch. No new grip without explicit opt-in.
    private void SavePositionLayout(DesktopWidgetPlacement[] next,bool? worker)
    {
        var ps=PositionStore;using var lease=AcquirePositionWriter(ps);
        if(lease is null)
        {
            if(positionSupport!=DesktopWidgetPositionSupport.NotSupportedAbsent)throw PositionConflict();
            SaveDesktopWidgetLayoutCore(next);
            if(worker.HasValue)DesktopWorkerWidgetSettings.Save(store.DirectoryPath,worker.Value&&next.Length>0?desktopWidgetSnapshot:null);
            positionLoadedRows=next;positionLoadedWorker=worker==true&&next.Length>0;
            return;
        }
        var prior=CurrentPositionWrite(ps,lease);
        // On any partial write, require actual explicit reload before further
        // edits; do not keep displaying an unverified success or old grant.
        try
        {
            prior=FreezePosition(ps,lease,prior);positionLoaded=prior;
            var after=WritePositionBase(ps,lease,prior,next);
            if(worker.HasValue)after=WritePositionMarker(ps,lease,after,worker.Value&&next.Length>0);
            AcceptPositionBasis(after,next,after.Base?.Stamp.WorkerEnabled==true);
        }
        catch { positionLoaded=null;positionLoadedTargetsCurrent=false;throw; }
    }

    // Hide is a safety-reducing request, independent of a stale editable
    // draft. It never writes the base nor loses the last committed geometry.
    private bool DisablePositionWorker(bool requireCurrentDraft)
    {
        var ps=PositionStore;using var lease=AcquirePositionWriter(ps);
        if(lease is null)
        {
            if(requireCurrentDraft&&positionSupport!=DesktopWidgetPositionSupport.NotSupportedAbsent)throw PositionConflict();
            bool had=DesktopWorkerWidgetSettings.HasMarker(store.DirectoryPath);
            if(had)DesktopWorkerWidgetSettings.Save(store.DirectoryPath,null);
            positionLoadedWorker=false;return had;
        }
        var prior=requireCurrentDraft?CurrentPositionWrite(ps,lease):ps.Inspect(lease);
        if(prior.Status==DesktopWidgetPositionStatus.Unavailable)throw PositionConflict();
        // Disabling permission remains safe even when its monitor has gone
        // away. Do not merge coordinates or rebind the now unknown screen.
        var wasLoaded=SamePositionInspection(positionLoaded,prior);
        if(prior.Snapshot is { Interactive:true } active)
        {
            var frozen=ps.TryDisable(lease,active.Stamp)??throw PositionConflict();
            var fresh=ps.Inspect(lease);
            if(fresh.Snapshot?.Stamp!=frozen.Stamp||fresh.Base?.Stamp!=prior.Base?.Stamp||fresh.MarkerFile!=prior.MarkerFile)throw PositionConflict();
            prior=fresh;
        }
        var expected=prior;
        void SafeFence(){if(!SamePositionInspection(expected,ps.Inspect(lease)))throw PositionConflict();}
        SafeFence();var stage=DesktopWorkerWidgetSettings.Save(store.DirectoryPath,null,SafeFence);
        var after=ps.Inspect(lease);
        if(after.Status==DesktopWidgetPositionStatus.Unavailable||after.Base?.Stamp.Layout!=prior.Base?.Stamp.Layout||
            after.SidecarFile!=prior.SidecarFile||(stage is { } id?after.MarkerFile?.Identity!=id:after.MarkerFile!=prior.MarkerFile)||after.Base?.Stamp.WorkerEnabled==true||
            (after.MarkerFile is { } disabled&&disabled.Sha256!=Convert.ToHexString(SHA256.HashData("disabled"u8))))throw PositionConflict();
        if(wasLoaded){positionLoaded=after;positionLoadedWorker=false;}
        return prior.MarkerFile is not null;
    }

    internal static void CleanupPositionStage(string path,WindowsCatalogFile.Identity? identity)
    {
        if(identity is null)return; // uncertain origin: never delete by path
        try
        {
            using var stage=WindowsCatalogFile.OpenForDelete(path);
            if(WindowsCatalogFile.ReadIdentity(stage,path,true)==identity)WindowsCatalogFile.MarkDelete(stage);
        }
        catch(Exception ex) when(DesktopWorkerWallpaper.Expected(ex)){}
    }

    private bool PositionDraftControls=>ready&&!mapClosed&&!safeMode&&!readOnly&&!preferencesLocked&&!gaming&&desktopNotificationsActive&&
        !desktopSessionLocked&&IsVisible&&WindowState!=WindowState.Minimized&&WidgetsPage.IsVisible&&DesktopPositionPage.IsVisible&&DesktopWidgetControls.IsEnabled;
    private bool PositionCanPublish=>PositionDraftControls&&(desktopWidgetsReady||positionHostedQa);
    private bool PositionCanUseWorker=>DesktopWidgetIndependent.IsEnabled||positionHostedQa;
    private bool PositionWantsWorker=>PositionCanUseWorker&&DesktopWidgetIndependent.IsChecked==true;
    private bool PositionDirty=>!SamePositionRows(positionLoadedRows,DesktopWidgetDraft())||(DesktopWidgetIndependent.IsChecked==true)!=positionLoadedWorker;
    private bool PositionBoardPublic=>!DesktopWidgetDraft().Any(p=>p.Kind is "photo" or "note" or "tasks");

    private void RefreshDesktopPositionStudio()
    {
        if(positionUiSync||DesktopPositionPage is null||DesktopPositionClockTarget is null||mapRows.Length==0)return;
        positionUiSync=true;
        try
        {
            var clocks=mapRows.Where(r=>r.Kind=="clock").ToArray();
            if(DesktopPositionClockTarget.ItemsSource is not MapRow[] shown||!shown.SequenceEqual(clocks))
            {
                var previous=(DesktopPositionClockTarget.SelectedItem as MapRow)?.Key;
                DesktopPositionClockTarget.ItemsSource=clocks;
                DesktopPositionClockTarget.SelectedItem=clocks.FirstOrDefault(r=>r.Key==previous)??clocks.FirstOrDefault();
            }
            var row=DesktopPositionClockTarget.SelectedItem as MapRow;
            var controls=PositionDraftControls&&row is not null;
            var locked=row is not null&&IsWidgetPositionLocked(row.Key);
            var selected=row is null?null:positionLoadedRows.SingleOrDefault(p=>p.Kind==row.Kind&&p.Slot==row.Slot);
            var receiptUsable=positionLoaded is { Status:not DesktopWidgetPositionStatus.Unavailable }&&positionLoadedTargetsCurrent;
            DesktopPositionClockTarget.IsEnabled=controls;
            DesktopQuickClockEnabled.IsEnabled=controls&&row!.Enabled.IsEnabled;
            DesktopQuickClockEnabled.IsChecked=row?.Enabled.IsChecked;
            DesktopQuickClockMonitor.IsEnabled=DesktopQuickClockScale.IsEnabled=controls&&!locked;
            DesktopQuickClockPanel.IsEnabled=DesktopQuickClockFont.IsEnabled=controls;
            DesktopQuickClockMonitor.ItemsSource=row?.Monitor.ItemsSource;DesktopQuickClockMonitor.SelectedItem=row?.Monitor.SelectedItem;
            DesktopQuickClockScale.SelectedIndex=row is null?-1:WidgetScale(row.Key) switch {80=>0,125=>2,_=>1};
            DesktopQuickClockPanel.SelectedIndex=row is null?-1:WidgetPanelStyle(row.Key);
            DesktopQuickClockFont.SelectedIndex=row is null?-1:WidgetFontStyle(row.Key);
            DesktopQuickIndependent.IsEnabled=controls&&PositionCanUseWorker;DesktopQuickIndependent.IsChecked=DesktopWidgetIndependent.IsChecked;
            DesktopPositionApply.IsEnabled=PositionCanPublish&&(receiptUsable||positionSupport==DesktopWidgetPositionSupport.NotSupportedAbsent);
            DesktopPositionHide.IsEnabled=PositionCanPublish;
            DesktopPositionReload.IsEnabled=PositionDraftControls;
            bool dirty=PositionDirty;
            bool active=selected is not null&&positionLoaded?.Snapshot is {Interactive:true,AuthorityCurrent:true} snap&&snap.Entries.Any(e=>e.Kind==selected.Kind&&e.Slot==selected.Slot&&e.Display==selected.Display);
            bool capable=PositionCanPublish&&PositionCanUseWorker&&receiptUsable&&!dirty&&selected is not null&&PositionBoardPublic;
            DesktopPositionUnlock.IsEnabled=capable&&positionLoadedWorker&&!active;
            DesktopPositionLock.IsEnabled=capable&&!selected!.Locked;
            var text=positionSupport switch
            {
                DesktopWidgetPositionSupport.NotSupportedAbsent=>"Перемещение недоступно в этой файловой системе. Обычный редактор сохранён.",
                DesktopWidgetPositionSupport.Unavailable=>"Позиции недоступны. Обнови позиции; исходные файлы сохранены.",
                _ when positionLoaded is not null&&!positionLoadedTargetsCurrent=>"Монитор сохранённой позиции изменился или недоступен. Подключи исходный монитор и обнови позиции; координаты не перезаписываются.",
                _ when !receiptUsable=>"Не удалось проверить сохранённые позиции. Обнови позиции; исходные файлы сохранены.",
                _ when positionLoaded?.Status==DesktopWidgetPositionStatus.Stale&&!dirty&&selected is null=>"Старая позиция не соответствует текущей раскладке. Проверь сохранённые настройки.",
                _ when dirty=>"Сначала примени или обнови черновик; сохранённое расположение не перезаписывается автоматически.",
                _ when !PositionBoardPublic=>"Перемещение отключено для раскладки с личными виджетами.",
                _ when selected is null=>"Сначала включи и примени выбранные часы.",
                _=> TranslateStudio("Последняя прочитанная позиция")+$": {selected.X}% / {selected.Y}% · "+TranslateStudio(selected.Locked?"Закреплено в настройках":active?"Перемещение разрешено в настройках":"Перемещение не разрешено")
            };
            DesktopPositionCurrent.Text=TranslateStudio(text);
        }
        finally { positionUiSync=false; }
    }
    private void DesktopPositionClockChanged(object sender,SelectionChangedEventArgs e)=>RefreshDesktopPositionStudio();
    private void DesktopQuickClockChanged(object sender,RoutedEventArgs e)
    {
        if(positionUiSync||mapSync||!PositionDraftControls||DesktopPositionClockTarget.SelectedItem is not MapRow row||!mapRows.Contains(row))return;
        mapSync=true;
        try
        {
            if(sender==DesktopQuickClockEnabled)
            {
                bool enabled=DesktopQuickClockEnabled.IsChecked==true;
                if(!enabled||(row.Monitor.SelectedItem is string&&mapRows.Count(r=>r!=row&&r.Enabled.IsChecked==true)<DesktopWidgetLayout.MaxCards))row.Enabled.IsChecked=enabled;
                else DesktopWidgetStatus.Text=TranslateStudio("Проверь монитор и лимит виджетов.");
            }
            else if(sender==DesktopQuickClockMonitor&&!IsWidgetPositionLocked(row.Key)&&DesktopQuickClockMonitor.SelectedItem is string display&&row.Monitor.Items.Contains(display))row.Monitor.SelectedItem=display;
            else if(sender==DesktopQuickClockScale&&!IsWidgetPositionLocked(row.Key)&&DesktopQuickClockScale.SelectedIndex>=0)widgetScales[row.Key]=DesktopQuickClockScale.SelectedIndex switch{0=>80,2=>125,_=>100};
            else if(sender==DesktopQuickClockPanel&&DesktopQuickClockPanel.SelectedIndex is >=0 and <=2)widgetPanels[row.Key]=DesktopQuickClockPanel.SelectedIndex;
            else if(sender==DesktopQuickClockFont&&DesktopQuickClockFont.SelectedIndex is >=0 and <=2)widgetFonts[row.Key]=DesktopQuickClockFont.SelectedIndex;
        }
        finally{mapSync=false;}
        RenderWidgetMap();RefreshDesktopPositionStudio();
    }
    private void DesktopQuickWorkerChanged(object sender,RoutedEventArgs e)
    {
        if(positionUiSync||!PositionDraftControls||!PositionCanUseWorker)return;
        DesktopWidgetIndependent.IsChecked=DesktopQuickIndependent.IsChecked;RefreshDesktopPositionStudio();
    }
    private void OpenOptionalWidgetCanvas(object sender,RoutedEventArgs e)=>SelectWidgetPane(EditorTab,e);
    private void ReloadDesktopPositions(object sender,RoutedEventArgs e)
    {
        if(!PositionDraftControls)return;
        if(PositionDirty&&!(positionHostedQa&&positionHostedReloadConsent is { } consent?consent():
            MessageBox.Show(this,TranslateStudio("Есть несохранённые изменения раскладки. Заменить их сохранёнными позициями?"),
            "NEXORA",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes))return;
        try
        {
            var rows=LoadDesktopWidgetLayout();DesktopWidgetIndependent.IsChecked=positionLoadedWorker;LoadMapDraft(rows);
            DesktopWidgetStatus.Text=TranslateStudio("Сохранённые позиции прочитаны. Проверь их перед применением.");
        }
        catch(Exception ex) when(DesktopWorkerWallpaper.Expected(ex)){DesktopWidgetStatus.Text=TranslateStudio("Позиции недоступны. Исходные файлы сохранены.");}
        RefreshDesktopPositionStudio();
    }
    private void UnlockDesktopPosition(object sender,RoutedEventArgs e)=>SetDesktopPositionLocked(false);
    private void LockDesktopPosition(object sender,RoutedEventArgs e)=>SetDesktopPositionLocked(true);
    private void SetDesktopPositionLocked(bool locked)
    {
        if(!PositionCanPublish||!PositionCanUseWorker||!positionLoadedTargetsCurrent||PositionDirty||!PositionBoardPublic||
            DesktopPositionClockTarget.SelectedItem is not MapRow row||!mapRows.Contains(row))return;
        bool mutationStarted=false;
        try
        {
            var ps=PositionStore;using var lease=AcquirePositionWriter(ps);
            if(lease is null||positionSupport!=DesktopWidgetPositionSupport.Supported||positionLoaded is null)throw PositionConflict();
            var prior=ps.Inspect(lease);
            // A clean draft may explicitly lock the latest mouse-up of the
            // SAME epoch; no unrelated layout, marker or authorization change.
            bool movedOnly=positionLoaded.Snapshot is { } old&&prior.Snapshot is { } latest&&
                positionLoaded.Base?.Stamp==prior.Base?.Stamp&&positionLoaded.MarkerFile==prior.MarkerFile&&old.Interactive&&latest.Interactive&&
                old.AuthorityCurrent&&latest.AuthorityCurrent&&old.Stamp.Generation==latest.Stamp.Generation&&
                old.Stamp.Base==latest.Stamp.Base&&old.Stamp.ExpectedMarker==latest.Stamp.ExpectedMarker&&latest.Stamp.Revision>old.Stamp.Revision&&
                old.Entries.Select(e=>(e.Kind,e.Slot,e.Display,e.TargetToken)).SequenceEqual(latest.Entries.Select(e=>(e.Kind,e.Slot,e.Display,e.TargetToken)));
            if((!SamePositionInspection(positionLoaded,prior)&&!movedOnly)||!PositionTargetsCurrent(prior)||prior.Base is not { } basis||
                !DesktopWidgetPositionPolicy.PublicBoard(basis.Rows)||(!locked&&!basis.Stamp.WorkerEnabled))throw PositionConflict();
            var effective=prior.Snapshot?.EffectiveLayout??basis.Rows;
            var selected=effective.SingleOrDefault(p=>p.Kind=="clock"&&p.Slot==row.Slot)??throw PositionConflict();
            var token=LivePositionTarget(selected.Display);if(!DesktopWidgetPositionPolicy.Hash(token))throw PositionConflict();
            var targets=new List<DesktopWidgetEditTarget>();
            if(prior.Snapshot is {Interactive:true,AuthorityCurrent:true} authorized)
                targets.AddRange(authorized.Entries.Where(t=>t.Slot!=selected.Slot).Select(t=>new DesktopWidgetEditTarget(t.Kind,t.Slot,t.Display,t.TargetToken)));
            if(!locked)targets.Add(new(selected.Kind,selected.Slot,selected.Display,token!));
            if(locked&&selected.Locked)return;
            var next=effective.Select(p=>p.Kind==selected.Kind&&p.Slot==selected.Slot?p with{Locked=locked}:p).ToArray();
            mutationStarted=true;prior=FreezePosition(ps,lease,prior);positionLoaded=prior;
            var after=WritePositionBase(ps,lease,prior,next);
            after=WritePositionMarker(ps,lease,after,basis.Stamp.WorkerEnabled);
            if(targets.Count>0)
            {
                if(targets.Any(t=>LivePositionTarget(t.Display)!=t.TargetToken)||after.Base is null)throw PositionConflict();
                var enabled=ps.TryConfigure(lease,after.Base.Stamp,after.SidecarFile,targets)??throw PositionConflict();
                after=ps.Inspect(lease);
                if(after.Snapshot?.Stamp!=enabled.Stamp||!enabled.Interactive||!enabled.AuthorityCurrent||!PositionTargetsCurrent(after))throw PositionConflict();
            }
            AcceptPositionBasis(after,next,basis.Stamp.WorkerEnabled);LoadMapDraft(next);
            DesktopWidgetStatus.Text=TranslateStudio(locked?"Часы закреплены в настройках. Последние координаты сохранены. Работающий Runtime с той же раскладкой перечитает фиксацию при очередной проверке.":"Перемещение выбранных часов разрешено в настройках. Работающий Runtime с той же раскладкой перечитает разрешение при очередной проверке.");
        }
        catch(Exception ex) when(DesktopWorkerWallpaper.Expected(ex))
        {
            if(mutationStarted){positionLoaded=null;positionLoadedTargetsCurrent=false;}
            DesktopWidgetStatus.Text=TranslateStudio(ex is PositionWriteException?ex.Message:"Не удалось полностью сохранить фиксацию или разрешение. Обнови позиции; проверь Runtime.");
        }
        RefreshDesktopPositionStudio();
    }
}
