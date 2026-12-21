using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private bool cacheCareBusy;
    private PreviewCleanup.PreparedPlan? cachePlan;
    private CancellationTokenSource? cacheCareOperation;

    private void SetCacheCareBusy(bool busy)
    {
        cacheCareBusy = busy;
        PermitCache.IsEnabled = !busy && !safeMode && !readOnly && !gaming && cachePlan is { Count: > 0 };
        CacheAnalysis.IsEnabled = !busy && !safeMode && !gaming;
        CancelCacheCare.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelCacheCare.IsEnabled = cacheCareOperation?.IsCancellationRequested == false;
        SetDiskScanControls();
    }

    private void RefreshCleanupHistory()
    {
        if (safeMode) { CleanupHistory.ItemsSource = null; return; }
        CleanupHistory.ItemsSource = log.ReadCleanupHistory().Select(entry =>
        {
            string outcome = entry.Outcome switch
            {
                "cancelled" => "отменена",
                "failed" => "не удалось",
                _ => "завершена"
            };
            string row = $"{entry.Timestamp.ToLocalTime():dd.MM HH:mm} · {outcome}";
            if (entry.Removed is int removed && entry.Skipped is int skipped && entry.LogicalBytes is long bytes)
                row += $" · удалено: {removed} · пропущено: {skipped} · {bytes:N0} байт";
            return row;
        }).ToArray();
    }

    private void DiscardCacheCarePlan()
    {
        cacheCareOperation?.Cancel();
        PermitCache.IsChecked = false;
        if (cachePlan is not null)
        {
            cachePlan = null;
            CareReport.Text = TranslateStudio("План сброшен. Для очистки подготовь новый.");
        }
        SetCacheCareBusy(cacheCareBusy);
    }

    private void CancelCacheCareClick(object sender, RoutedEventArgs e)
    {
        cacheCareOperation?.Cancel();
        CancelCacheCare.IsEnabled = false;
    }

    private async void QuickCleanClick(object sender, RoutedEventArgs e)
    {
        if (cacheCareBusy || diskScan != null || safeMode || readOnly || gaming || PermitCache.IsChecked != true ||
            !PermitCache.IsEnabled || cachePlan is not { Count: > 0 } plan)
            return;
        PermitCache.IsChecked = false;
        cachePlan = null; // A confirmed list cannot be retried or silently refreshed.
        using var cancel = new CancellationTokenSource();
        cacheCareOperation = cancel;
        SetCacheCareBusy(true);
        CareReport.Text = TranslateStudio("Проверяем и удаляем копии только из плана…");
        try
        {
            var report = await Task.Run(() => plan.Apply(cancel.Token));
            var summary = string.Format(TranslateStudio("Удалено копий: {0}. Пропущено: {1}. Размер файлов: {2:N0} байт."),
                report.Removed, report.Skipped, report.LogicalBytes);
            CareReport.Text = report.Cancelled
                ? $"{TranslateStudio("Очистка отменена.")} {summary} Не обработано: {plan.Count - report.Removed - report.Skipped}."
                : summary;
            // Keep aggregate diagnostics only: never record filenames or profile paths.
            log.Write($"preview_cache_clean_{(report.Cancelled ? "cancelled" : "completed")}_{report.Removed}_{report.Skipped}_{report.LogicalBytes}");
        }
        catch (Exception ex) when (IsWallpaperError(ex))
        {
            CareReport.Text = TranslateStudio("Не удалось проверить кэш.");
            log.Write("preview_cache_clean_failed");
        }
        finally { cacheCareOperation = null; SetCacheCareBusy(false); if (SystemCarePage.IsVisible) RefreshCleanupHistory(); }
    }

    private async void AnalyzeCache(object sender, RoutedEventArgs e)
    {
        if (cacheCareBusy || diskScan != null || safeMode || gaming) return;
        PermitCache.IsChecked = false;
        cachePlan = null;
        using var cancel = new CancellationTokenSource();
        cacheCareOperation = cancel;
        SetCacheCareBusy(true);
        CareReport.Text = TranslateStudio("Собираем план. Файлы не изменяются…");
        try
        {
            var cleaner = new PreviewCleanup(store.DirectoryPath);
            var result = await Task.Run(() => cleaner.Prepare(cancel.Token));
            cancel.Token.ThrowIfCancellationRequested();
            cachePlan = result;
            CareReport.Text = string.Format(TranslateStudio("В плане: {0} копий, до {1:N0} байт. Вне плана: {2}. Ничего не удалено."),
                result.Count, result.LogicalBytes, result.Scanned - result.Count) +
                (result.Truncated ? " " + TranslateStudio("Проверены первые 512 файлов.") : "") +
                (result.Count > 0 ? " " + TranslateStudio("Перед удалением сверим содержимое и пропустим всё, что изменилось.") : "");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            CareReport.Text = TranslateStudio("Подготовка отменена. Ничего не удалено.");
        }
        catch (Exception ex) when (IsWallpaperError(ex)) { CareReport.Text = TranslateStudio("Кэш недоступен."); }
        finally { cacheCareOperation = null; SetCacheCareBusy(false); }
    }
}
