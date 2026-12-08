using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private bool batchPending, batchBusy, batchUnavailable;
    private string[] batchDisplays = [];
    private WallpaperBatchStore WallBatch => new(Path.Combine(store.DirectoryPath, "wallpaper-batch"));

    private void ReadBatchState()
    {
        if (safeMode) return;
        try
        {
            var pending = WallBatch.Read();
            batchPending = pending is not null;
            batchDisplays = pending?.Displays ?? [];
            batchUnavailable = false;
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        {
            batchPending = false;
            batchDisplays = [];
            batchUnavailable = true;
        }
    }

    private void UpdateBatchControls()
    {
        if (WallpaperApplyPlan is null || WallpaperRestorePlan is null || WallpaperRestorePlanDisplay is null || WallpaperBatchMessage is null) return;
        bool full = wallpaperActiveTargets.Length is >= 2 and <= 8 && wallpaperActiveTargets.All(t => cachedPlan.Any(p => p.DisplayId == t.Id));
        WallpaperApplyPlan.Visibility = ExperimentalWallpaper ? Visibility.Visible : Visibility.Collapsed;
        WallpaperRestorePlan.Visibility = batchPending ? Visibility.Visible : Visibility.Collapsed;
        WallpaperApplyPlan.IsEnabled = ExperimentalWallpaper && full && !batchBusy && !batchUnavailable &&
            !undoPending && !undoProblem && !planUnavailable && !importInProgress;
        WallpaperApplyPlan.IsEnabled &= !batchPending;
        WallpaperRestorePlan.IsEnabled = ExperimentalWallpaper && batchPending && !batchBusy;
        bool selectedHasSnapshot = SelectedPlanDisplay is { } selected && batchDisplays.Contains(selected.Id, StringComparer.Ordinal);
        WallpaperRestorePlanDisplay.Visibility = selectedHasSnapshot ? Visibility.Visible : Visibility.Collapsed;
        WallpaperRestorePlanDisplay.IsEnabled = WallpaperRestorePlan.IsEnabled && selectedHasSnapshot;
        WallpaperBatchMessage.Text = batchUnavailable ? "Не читается снимок нескольких экранов. Применение заблокировано." :
            batchBusy ? "Проверка и сохранение состояния экранов…" :
            batchPending ? "Снимки экранов сохранены. Можно начать безопасный возврат." :
            ExperimentalWallpaper ? "Для пробного применения укажи PNG для каждого из 2–8 локальных экранов." : "";
    }

    private async void ApplyWallpaperPlan(object sender, RoutedEventArgs e)
    {
        if (!ExperimentalWallpaper || !WallpaperApplyPlan.IsEnabled || batchBusy) return;
        var displays = wallpaperActiveTargets.Select(t => t.Id).ToArray();
        if (MessageBox.Show(this, $"Применить сохранённые PNG к {displays.Length} экранам? Для каждого изменяемого экрана будет сохранён снимок для возврата.",
            "Применить план обоев", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        batchBusy = true;
        UpdateWallpaperActionButtons();
        string message;
        try
        {
            var library = WallLibrary;
            var plan = PlanStore;
            var journal = WallBatch;
            string directory = store.DirectoryPath;
            var result = await RunWallpaperSta(() =>
            {
                var native = new WallpaperTargetReader(allowMultiple: true);
                if (!native.ActiveDisplayIds().OrderBy(id => id, StringComparer.Ordinal).SequenceEqual(
                    displays.OrderBy(id => id, StringComparer.Ordinal), StringComparer.Ordinal)) return WallpaperBatchStatus.Stale;
                var assignments = plan.Load();
                var images = library.List();
                var targets = new System.Collections.Generic.List<WallpaperBatchTarget>();
                foreach (string display in displays)
                {
                    var choice = assignments.SingleOrDefault(a => a.DisplayId == display);
                    var entry = choice is null ? null : images.SingleOrDefault(a => a.FileName == choice.FileName);
                    if (entry is null || native.Read(display) is not { IsRestorable: true } baseline)
                        return WallpaperBatchStatus.Unsupported;
                    _ = library.Read(entry);
                    targets.Add(new(baseline, Path.Combine(directory, "wallpapers", entry.FileName)));
                }
                return new WallpaperBatchTransaction(native, journal).Apply(targets);
            });
            message = result switch
            {
                WallpaperBatchStatus.Applied => "План применён. Для возврата каждого изменённого экрана сохранён снимок.",
                WallpaperBatchStatus.NoChange => "На указанных экранах уже стоят эти обои.",
                WallpaperBatchStatus.Unsupported => "Для каждого локального экрана нужны статичные обои, которые можно сохранить, и PNG в плане.",
                WallpaperBatchStatus.Stale => "План, экраны или обои изменились. Применение не начато.",
                _ => "Применение не подтверждено полностью. Проверь фон и при необходимости верни обои по снимкам."
            };
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException || ex is InvalidCastException)
        {
            log.Write("wallpaper_batch_apply_unconfirmed");
            message = "Не удалось подтвердить применение. Если изменения начались, снимки остаются для возврата.";
        }
        finally
        {
            batchBusy = false;
            UpdateWallpaperActionButtons();
        }
        WallpaperBatchMessage.Text = message;
    }

    private async void RestoreWallpaperPlan(object sender, RoutedEventArgs e)
    {
        if (!ExperimentalWallpaper || !WallpaperRestorePlan.IsEnabled || batchBusy) return;
        if (MessageBox.Show(this, "Вернуть прежние обои на доступных экранах? Обои, изменённые вне NEXORA, не будут перезаписаны.",
            "Вернуть обои по снимкам", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        batchBusy = true;
        UpdateWallpaperActionButtons();
        string message;
        try
        {
            var journal = WallBatch;
            var result = await RunWallpaperSta(() => new WallpaperBatchTransaction(new WallpaperTargetReader(allowMultiple: true), journal).RestoreAvailable());
            message = result.Remaining == 0 ? $"Возврат завершён. Восстановлено экранов: {result.Restored}." :
                $"Восстановлено экранов: {result.Restored}. Снимков осталось: {result.Remaining}. Отключённые экраны и сторонние изменения не тронуты.";
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException || ex is InvalidCastException)
        {
            log.Write("wallpaper_batch_restore_unconfirmed");
            message = "Не удалось подтвердить возврат. Непроверенные снимки не удалены.";
        }
        finally
        {
            batchBusy = false;
            UpdateWallpaperActionButtons();
        }
        WallpaperBatchMessage.Text = message;
    }

    private async void RestoreWallpaperPlanDisplay(object sender, RoutedEventArgs e)
    {
        if (!ExperimentalWallpaper || batchBusy || !WallpaperRestorePlanDisplay.IsEnabled || SelectedPlanDisplay is not { } target) return;
        DesktopWallpaperState? current;
        string message;
        try
        {
            var native = new WallpaperTargetReader(allowMultiple: true);
            current = native.Read(target.Id);
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is InvalidCastException)
        {
            WallpaperBatchMessage.Text = "Windows не подтвердила состояние выбранного экрана.";
            return;
        }
        if (current is not { IsRestorable: true })
        {
            WallpaperBatchMessage.Text = "Этот экран отключён или не использует поддерживаемый статичный фон.";
            return;
        }
        if (MessageBox.Show(this, $"Заменить текущий фон выбранного экрана («{target.Label}») его сохранённым снимком?",
            "Ручной возврат одного экрана", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var acknowledged = current;
        batchBusy = true;
        UpdateWallpaperActionButtons();
        try
        {
            var journal = WallBatch;
            var result = await RunWallpaperSta(() => new WallpaperBatchTransaction(
                new WallpaperTargetReader(allowMultiple: true), journal).RestoreConfirmedDisplay(acknowledged));
            message = result == WallpaperOperation.Restored ? "Фон выбранного экрана возвращён. Другие экраны не изменены." :
                result == WallpaperOperation.Stale ? "Фон изменился после проверки. Копия оставлена, запись не выполнена." :
                result == WallpaperOperation.NoBackup ? "У выбранного экрана нет незавершённого снимка." :
                "Windows не подтвердила возврат этого экрана. Снимки не удалены.";
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException || ex is InvalidCastException)
        {
            message = "Не удалось подтвердить возврат выбранного экрана.";
            log.Write("wallpaper_batch_manual_restore_unconfirmed");
        }
        finally
        {
            batchBusy = false;
            UpdateWallpaperActionButtons();
        }
        WallpaperBatchMessage.Text = message;
    }

    private static Task<T> RunWallpaperSta<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { completion.SetResult(work()); }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true, Name = "NEXORA wallpaper transaction" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return completion.Task;
    }
}
