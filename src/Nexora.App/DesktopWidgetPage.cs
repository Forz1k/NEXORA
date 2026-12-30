using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    private IDisposable? desktopWidgets;
    private DesktopWidgetPlacement[] activeLayout = [];
    private readonly System.Windows.Threading.DispatcherTimer recoveryTimer = new()
        { Interval = TimeSpan.FromSeconds(2) };
    private int attempts;
    private bool gaming;
    private readonly System.Diagnostics.Stopwatch gameTime = new();
    private readonly System.Windows.Threading.DispatcherTimer gameMeter = new()
        { Interval = TimeSpan.FromSeconds(2) };

    private void ReportGaming()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        GamingStatus.Text = $"{TranslateStudio("Игровой режим")}   ·   {gameTime.Elapsed:hh\\:mm\\:ss}   ·   Studio {process.WorkingSet64 / 1048576d:0} MiB";
    }

    private void UpdateVisibleGameMeter()
    {
        if (gaming && GamingPage.IsVisible && IsVisible && WindowState != WindowState.Minimized)
        {
            if (!gameMeter.IsEnabled) { ReportGaming(); gameMeter.Start(); }
        }
        else gameMeter.Stop();
    }

    private DesktopWidgetHost CreateDesktopHost(DesktopWidgetPlacement[] layout)
    {
        DesktopWidgetHost? candidate = null;
        candidate = new(layout, () => DesktopHostRetired(candidate), profileRoot:store.DirectoryPath);
        return candidate;
    }

    private void DesktopHostRetired(IDisposable? retired)
    {
        if (retired is null || !ReferenceEquals(desktopWidgets, retired)) return;
        desktopWidgets = null;
        DesktopWidgetStatus.Text = "Ожидаем рабочий стол и выбранные экраны…";
        ScheduleRecovery();
    }

    private bool CanRecoverDesktop => DesktopWidgetRecovery.MayRetry(
        desktopWidgetsReady && !safeMode && !readOnly && !desktopSessionLocked, gaming, activeLayout.Length > 0, desktopWidgets != null);

    private bool RetryDesktop()
    {
        if (!CanRecoverDesktop || DesktopWidgetRecovery.NextDelay(attempts) is not { } delay) return false;
        attempts++;
        recoveryTimer.Interval = delay;
        recoveryTimer.Start();
        return true;
    }

    private void ScheduleRecovery()
    {
        if (recoveryTimer.IsEnabled || !CanRecoverDesktop) return;
        attempts = 0;
        RetryDesktop();
    }

    private void RecoverDesktop()
    {
        recoveryTimer.Stop();
        if (!CanRecoverDesktop) return;
        try
        {
            if (ReadDesktopWidgetFile() is not { } current || desktopWidgetSnapshot is null ||
                !current.SequenceEqual(desktopWidgetSnapshot))
            {
                activeLayout = [];
                DesktopWidgetStatus.Text = "Раскладка изменилась вне Studio. Автовосстановление отменено.";
                return;
            }
            desktopWidgets = CreateDesktopHost(activeLayout);
            DesktopWidgetStatus.Text = "Виджеты восстановлены на выбранных экранах.";
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.ComponentModel.Win32Exception)
        {
            if (!RetryDesktop())
                DesktopWidgetStatus.Text = "Экран или рабочий стол недоступен. Подключи монитор или примени раскладку заново.";
        }
    }

    private void ToggleGaming(object sender, RoutedEventArgs e)
    {
        if (!GamingButton.IsEnabled) return;
        InvalidateGameProbe();
        gameBoost.OnManualToggle(gaming);
        RefreshProfileRestrictions(syncConsumers:false);
        SetGamingMode(!gaming);
    }

    private void SetGamingMode(bool enable)
    {
        if (!GamingButton.IsEnabled || gaming == enable) return;
        gaming = enable;StandbyBoundary();GameGlobalRestore.Visibility=gaming?Visibility.Visible:Visibility.Collapsed;RefreshSystemReferenceAccess();RefreshReferenceHubPrivacy();
        if (gaming) { RevokeReferenceOperation(); RevokeStagedImport(); RevokeDesktopNoteForPrivacy(); }
        RefreshSequenceAvailability(); RefreshChecklistProtection(); RefreshMapGestureAvailability();
        InvalidateAuroraProposal();
        SyncDashboardSubscription();
        WallSceneChoices.IsEnabled=!safeMode && !readOnly && !gaming && !importInProgress;
        NamedRuntimePilot.SetGamingCadence(enable);
        ApplyGameOwnedPlaylistHold();
        if (!gaming) EndLease();
        SyncLease();
        if (monitor.IsChecked == true) SyncSampling();
        UpdatePerformanceSampling();
        UpdateNetworkControls();
        if (gaming)
        {
            importCancellation?.Cancel();
            DiscardCacheCarePlan();
            CancelDiskScan();
            StopStudioMotion();
            StopEffects();
        }
        RefreshEffects();
        SetCacheCareBusy(cacheCareBusy);
        foreach (var (display, session) in wallpaperSessions.Snapshot())
            SetBackgroundPause(display, session, DesktopWallpaperHold(display, session));
        ImportProjects.IsEnabled = !gaming && importCancellation == null;
        ProjectVideos.IsEnabled = !gaming && !videoOpening;
        GalleryAdd.IsEnabled = !gaming && importCancellation == null;
        UpdateMediaControls();
        if (WallpaperPage.IsVisible)
        {
            if (!gaming) ShowGallerySelection();
            UpdateWallpaperActionButtons();
        }
        VideoChoose.IsEnabled = !gaming && !videoOpening;
        GamingStatus.Text = gaming ? "Игровой режим включён" : "Обычный режим. Предпросмотр и импорт запускаются вручную.";
        GamingActionSub.Text=TranslateStudio(gaming ? "Игровой режим включён" : "Профили для игр");
        GamingButton.Content = gaming ? "Вернуть обычный режим" : "Включить игровой режим";
        if (gaming)
        {
            gameTime.Restart();
            UpdateVisibleGameMeter();
            log.Write("gaming_owned_pause");
            recoveryTimer.Stop();
            desktopWidgets?.Dispose();
            desktopWidgets = null;
            PauseGif();
            ClearVideo();
            DesktopWidgetStatus.Text = "Игровой режим. Виджеты, предпросмотр и автопереключение обоев приостановлены. Состояние приоритета смотри в Gaming Boost.";
        }
        else
        {
            DesktopWidgetStatus.Text = "Обычный режим. Предпросмотр запускается вручную.";
            gameMeter.Stop();
            gameTime.Stop();
            FinishGameHistory();
            GamingStatus.Text += $"   ·   {gameTime.Elapsed:hh\\:mm\\:ss}";
            log.Write("gaming_owned_resume_requested");
            attempts = 0;
            RecoverDesktop();
        }
    }
    private byte[]? desktopWidgetSnapshot;
    private bool desktopWidgetsReady;
    private string DesktopWidgetFile => Path.Combine(store.DirectoryPath, DesktopWidgetRollback.LayoutName);

    private void InitializeDesktopWidgetPage(bool isolatedQa)
    {
        gameMeter.Tick += (_, _) =>
        {
            if (gaming && GamingPage.IsVisible && IsVisible && WindowState != WindowState.Minimized) ReportGaming();
            else gameMeter.Stop();
        };
        GamingPage.IsVisibleChanged += (_, _) => UpdateVisibleGameMeter();
        StateChanged += (_, _) => UpdateVisibleGameMeter();
        Closed += (_, _) => gameMeter.Stop();
        GamingButton.IsEnabled = desktopAllowed;
        if (safeMode || readOnly)
        {
            DesktopWidgetControls.IsEnabled = false;
            DesktopWidgetStatus.Text = "Редактор недоступен в режиме без записи.";
            return;
        }

        try
        {
            var saved = LoadDesktopWidgetLayout();
            DesktopWidgetIndependent.IsEnabled = !isolatedQa && NamedRuntimePilot.HasV19WidgetPackage;
            DesktopWidgetIndependent.IsChecked = positionLoadedWorker;
            PopulateDesktopWidgetRow("clock", DesktopClockCheck, DesktopClockMonitor, DesktopClockX, DesktopClockY, saved);
            PopulateDesktopWidgetRow("calendar", DesktopCalendarCheck, DesktopCalendarMonitor, DesktopCalendarX, DesktopCalendarY, saved);
            PopulateDesktopWidgetRow("month", DesktopMonthCheck, DesktopMonthMonitor, DesktopMonthX, DesktopMonthY, saved);
            PopulateDesktopWidgetRow("disk", DesktopDiskCheck, DesktopDiskMonitor, DesktopDiskX, DesktopDiskY, saved);
            PopulateDesktopWidgetRow("cpu", DesktopCpuCheck, DesktopCpuMonitor, DesktopCpuX, DesktopCpuY, saved);
            PopulateDesktopWidgetRow("ram", DesktopRamCheck, DesktopRamMonitor, DesktopRamX, DesktopRamY, saved);
            PopulateDesktopWidgetRow("uptime", DesktopUptimeCheck, DesktopUptimeMonitor, DesktopUptimeX, DesktopUptimeY, saved);
            PopulateDesktopWidgetRow("summary", DesktopSummaryCheck, DesktopSummaryMonitor, DesktopSummaryX, DesktopSummaryY, saved);
            PopulateDesktopWidgetRow("gpu", DesktopGpuCheck, DesktopGpuMonitor, DesktopGpuX, DesktopGpuY, saved);
            PopulateDesktopWidgetRow("vram", DesktopVramCheck, DesktopVramMonitor, DesktopVramX, DesktopVramY, saved);
            PopulateDesktopWidgetRow("network", DesktopNetworkCheck, DesktopNetworkMonitor, DesktopNetworkX, DesktopNetworkY, saved);
            PopulateDesktopWidgetRow("power", DesktopPowerCheck, DesktopPowerMonitor, DesktopPowerX, DesktopPowerY, saved);
            PopulateDesktopWidgetRow("tasks", DesktopTaskProgressCheck, DesktopTaskProgressMonitor, DesktopTaskProgressX, DesktopTaskProgressY, saved);
            PopulateDesktopWidgetRow("photo", DesktopPhotoCheck, DesktopPhotoMonitor, DesktopPhotoX, DesktopPhotoY, saved);
            PopulateDesktopWidgetRow("note", DesktopNoteCheck, DesktopNoteMonitor, DesktopNoteX, DesktopNoteY, saved);
            InitializeWidgetMap(saved);
            desktopWidgetsReady = !isolatedQa && Environment.OSVersion.Version is { Major: 10, Build: 19045 };
            DesktopWidgetApply.IsEnabled = DesktopWidgetHide.IsEnabled = desktopWidgetsReady;
            if (desktopWidgetsReady) recoveryTimer.Tick += (_, _) => RecoverDesktop();
            else DesktopWidgetStatus.Text = "Доступен предпросмотр. Применение к рабочему столу требует обычного сеанса Windows 10 22H2.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            DesktopWidgetControls.IsEnabled = false;
            DesktopWidgetStatus.Text = "Раскладка недоступна или повреждена. Исходный файл не изменён.";
        }
    }

    private static void PopulateDesktopWidgetRow(string kind, CheckBox enabled, ComboBox monitor, Slider x, Slider y,
        DesktopWidgetPlacement[] saved)
    {
        var row = saved.SingleOrDefault(p => p.Kind == kind && p.Slot == 0);
        var all = Forms.Screen.AllScreens;
        monitor.Tag = row?.Display ?? all.FirstOrDefault(s => s.Primary)?.DeviceName;
        RefreshDesktopWidgetMonitor(monitor, all.Select(s => s.DeviceName).ToArray());
        enabled.IsChecked = row is not null;
        x.Value = row?.X ?? (kind is "cpu" or "ram" or "uptime" or "summary" or "network" ? 10 : 90);
        y.Value = row?.Y ?? (kind is "clock" or "cpu" ? 9 : kind is "disk" or "uptime" ? 55 : kind == "summary" ? 76 : kind == "network" ? 50 : kind == "month" ? 64 : 32);
    }

    private static void RefreshDesktopWidgetMonitor(ComboBox monitor, string[] displays)
    {
        if (monitor.ItemsSource is string[] current && current.SequenceEqual(displays)) return;
        // Remember the unsaved choice while its display is disconnected.
        string? preferred = monitor.SelectedItem as string ?? monitor.Tag as string;
        monitor.Tag = preferred;
        monitor.ItemsSource = displays;
        monitor.SelectedItem = preferred;
    }

    private DesktopWidgetPlacement[] LoadDesktopWidgetLayout()
    {
        var bytes = ReadDesktopWidgetFile();
        DesktopWidgetPlacement[] saved = bytes is null ? [] :
            JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(bytes, DesktopWidgetLayout.Json)
                ?? throw new InvalidDataException("Empty desktop layout.");
        if (!ValidDesktopWidgetLayout(saved)) throw new InvalidDataException("Invalid desktop layout.");
        desktopWidgetSnapshot = bytes;
        return LoadPositionBasis(bytes,saved);
    }

    private byte[]? ReadDesktopWidgetFile() => ReadWidgetLayoutBytes(DesktopWidgetFile);

    internal static byte[]? ReadWidgetLayoutBytes(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > DesktopWidgetLayout.MaxBytes) throw new InvalidDataException("Invalid layout length.");
            byte[] data = new byte[(int)stream.Length];
            stream.ReadExactly(data);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Layout changed during read.");
            return data;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static bool ValidDesktopWidgetLayout(DesktopWidgetPlacement[] items) => DesktopWidgetLayout.IsValid(items);

    private DesktopWidgetPlacement[] DesktopWidgetDraft() => mapRows
        .Where(r => r.Enabled.IsChecked == true)
        .Select(r => new DesktopWidgetPlacement(r.Kind, r.Monitor.SelectedItem as string ?? "",
            (int)r.X.Value, (int)r.Y.Value, WidgetScale(r.Key), IsWidgetPositionLocked(r.Key),
            r.Slot, WidgetPanelStyle(r.Key), WidgetFontStyle(r.Key))).ToArray();

    private void ApplyDesktopWidgetLayout(object sender, RoutedEventArgs e)
    {
        if(mapDrag is not null){InvalidateMapDrag();RenderWidgetMap();}
        if (!desktopWidgetsReady && !(positionHostedQa&&ReferenceEquals(sender,DesktopPositionApply)&&PositionDraftControls)) return;
        if(safeMode||readOnly||preferencesLocked||!ready||!desktopNotificationsActive||!IsVisible||WindowState==WindowState.Minimized||!WidgetsPage.IsVisible)return;
        var next = DesktopWidgetDraft();
        if (!ValidDesktopWidgetLayout(next))
        {
            DesktopWidgetStatus.Text = "Выбери подключённый монитор для каждого включённого виджета.";
            return;
        }

        try
        {
            if (gaming)
            {
                DesktopWidgetStatus.Text = "Перед применением верни обычный режим.";
                return;
            }
            if (desktopSessionLocked)
            {
                DesktopWidgetStatus.Text = "Раскладка не применена: сеанс приостановлен.";
                return;
            }
            bool independent = PositionWantsWorker;
            if (independent)
            {
                SavePositionLayout(next,true);
                if(next.Length==0)DesktopWidgetIndependent.IsChecked=false;
                // The worker is the sole owner in this mode. Studio cannot recreate a duplicate
                // renderer during subsequent lock/unlock, gaming or display changes.
                recoveryTimer.Stop();
                activeLayout = [];
                desktopWidgets?.Dispose();
                desktopWidgets = null;
                DesktopWidgetStatus.Text = "Раскладка сохранена для Runtime. В нативном трее выбери «Запустить рабочий стол» или «Перечитать настройки рабочего стола».";
                return;
            }
            if (DesktopWorkerWidgetSettings.HasMarker(store.DirectoryPath) &&
                DesktopWorkerWidgetSettings.Enabled(store.DirectoryPath))
            {
                DisablePositionWorker(requireCurrentDraft:true);
                DesktopWidgetStatus.Text = "Фоновый режим выключен в настройках. В трее перечитай настройки, затем примени виджеты в Studio.";
                return;
            }
            if(positionHostedQa)return; // owned data fixture never attaches a renderer
            if(!CurrentDesktopPositionDraft())throw PositionConflict();
            DesktopWidgetHost? candidate = next.Length == 0 ? null : CreateDesktopHost(next);
            CommitDesktopWidgetLayout(next, candidate);
            DesktopWidgetStatus.Text = next.Length == 0 ? "Виджеты убраны с рабочего стола."
                : $"На рабочем столе: {next.Length}. Раскладка сохранена.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or ArgumentException or InvalidDataException)
        {
            DesktopWidgetStatus.Text = ex is PositionWriteException ? TranslateStudio(ex.Message) : "Не удалось применить раскладку. Проверь подключение экранов и доступ к файлу настроек.";
        }
        finally { RefreshDesktopPositionStudio(); }
    }

    private void CommitDesktopWidgetLayout(DesktopWidgetPlacement[] next, IDisposable? candidate)
    {
        try
        {
            SaveDesktopWidgetLayout(next);
        }
        catch
        {
            candidate?.Dispose();
            throw;
        }

        var previous = desktopWidgets;
        recoveryTimer.Stop();
        activeLayout = next;
        desktopWidgets = candidate;
        previous?.Dispose();
    }

    private void SaveDesktopWidgetLayout(DesktopWidgetPlacement[] next)=>SavePositionLayout(next,null);

    private WindowsCatalogFile.Identity? SaveDesktopWidgetLayoutCore(DesktopWidgetPlacement[] next, Action? fence=null)
    {
        fence?.Invoke();
        Directory.CreateDirectory(store.DirectoryPath);
        var current = ReadDesktopWidgetFile();
        if ((current is null) != (desktopWidgetSnapshot is null) ||
            (current is not null && !current.SequenceEqual(desktopWidgetSnapshot!)))
            throw new IOException("Desktop layout changed externally.");
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(next);
        if (data.Length > DesktopWidgetLayout.MaxBytes) throw new InvalidDataException("Invalid layout length.");
        if(current is null||!current.SequenceEqual(data))
        {
            // A new task layout cannot reinstate an old matching hash. Revoke before any
            // different task-enabled publication; removing the kind remains possible even
            // if an obsolete snapshot file is inaccessible. Its old hash cannot match.
            var progress=new DesktopTaskProgressStore(store.DirectoryPath);
            if(next.Any(p=>p.Kind=="tasks"))progress.Revoke();
            else if(current is not null&&JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(current,DesktopWidgetLayout.Json)?.Any(p=>p.Kind=="tasks")==true)
                try{progress.Revoke();}catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException){}
            var photo=new DesktopPhotoStore(store.DirectoryPath);
            if(next.Any(p=>p.Kind=="photo"))photo.Revoke();
            else if(current is not null&&JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(current,DesktopWidgetLayout.Json)?.Any(p=>p.Kind=="photo")==true)
                try{photo.Revoke();}catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException){}
            // A new/changed note layout must never resurrect an old matching snapshot.
            DropDesktopNotePreview();
            var note = new DesktopNoteStore(store.DirectoryPath);
            if(next.Any(p=>p.Kind=="note"))note.Revoke();
            else if(current is not null&&JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(current,DesktopWidgetLayout.Json)?.Any(p=>p.Kind=="note")==true)
                try{note.Revoke();}catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException){}
        }
        DesktopWidgetRollback.PreserveBeforeWrite(store.DirectoryPath, current, data);
        // Keep the existing stale-draft fence across the additional disk IO.
        var afterSnapshot = ReadDesktopWidgetFile();
        if ((current is null) != (afterSnapshot is null) ||
            (current is not null && !current.SequenceEqual(afterSnapshot!)))
            throw new IOException("Desktop layout changed while preserving its prior version.");
        var temporary = DesktopWidgetFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        WindowsCatalogFile.Identity? stageIdentity=null;bool created=false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created=true;
                if(fence is not null)stageIdentity=WindowsCatalogFile.ReadIdentity(stream,temporary,true)??throw new InvalidDataException("Layout stage identity required.");
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            fence?.Invoke();
            File.Move(temporary, DesktopWidgetFile, overwrite: current is not null);
            desktopWidgetSnapshot = data;
            return stageIdentity;
        }
        finally
        {
            if(fence is not null)CleanupPositionStage(temporary,stageIdentity);
            else try { if(created)File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void HideDesktopWidgets(object sender, RoutedEventArgs e)
    {
        if(mapDrag is not null){InvalidateMapDrag();RenderWidgetMap();}
        activeLayout = [];
        recoveryTimer.Stop();
        desktopWidgets?.Dispose();
        desktopWidgets = null;
        try
        {
            bool revoked=true;
            if(desktopWidgetsReady&&!safeMode&&!readOnly)
            {
                DropPhotoDraft();
                DropDesktopNotePreview();
                try{new DesktopNoteStore(store.DirectoryPath).Revoke();}
                catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException){revoked=false;}
                try{new DesktopTaskProgressStore(store.DirectoryPath).Revoke();}
                catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException){revoked=false;}
                try{new DesktopPhotoStore(store.DirectoryPath).Revoke();}
                catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException){revoked=false;}
            }
            if ((desktopWidgetsReady&&!safeMode&&!readOnly||positionHostedQa&&ReferenceEquals(sender,DesktopPositionHide)&&PositionDraftControls)&&
                DisablePositionWorker(requireCurrentDraft:false))
            {
                DesktopWidgetIndependent.IsChecked = false;
                DesktopWidgetStatus.Text = revoked?"Фоновая раскладка отключена. Для уже работающего Desktop Runtime выбери в трее «Перечитать настройки рабочего стола».":
                    TranslateStudio("Не удалось отозвать снимок, фото или заметку. Фоновая раскладка отключена; перечитай настройки в трее.");
                return;
            }
            DesktopWidgetStatus.Text = revoked?"Виджеты скрыты. Раскладка сохранена.":TranslateStudio("Виджеты скрыты, но снимок, фото или заметку не удалось отозвать.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { DesktopWidgetStatus.Text = "Не удалось отключить фоновую раскладку. Можно остановить рабочий стол через нативный трей."; }
        finally { RefreshDesktopPositionStudio(); }
    }
}
