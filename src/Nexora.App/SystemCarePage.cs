using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly System.Windows.Controls.ComboBox careCategory = new()
    {
        ItemsSource = new[] { "NEXORA   ·   MP4 старше 7 дней   /   низкий риск",
            "npm   ·   журналы старше 30 дней   /   потеря диагностики" },
        SelectedIndex = 0, Margin = new Thickness(0,0,0,12)
    };

    private void InitializeCareCategories()
    {
        var panel = (System.Windows.Controls.StackPanel)CacheAnalysis.Parent;
        ((System.Windows.Controls.TextBlock)panel.Children[0]).Text = "Smart Clean";
        ((System.Windows.Controls.TextBlock)panel.Children[1]).Text = "Выбери категорию. Для npm проверяется только LocalAppData / npm-cache / _logs.";
        panel.Children.Insert(2, careCategory);
        careCategory.SelectionChanged += (_, _) => DiscardCacheCarePlan();
        ((System.Windows.Controls.TextBlock)PermitCache.Content).Text = "Разрешаю удалить выбранную категорию по этому плану с учётом исключений";
    }

    private bool cacheCareBusy;
    private PreviewCleanup.PreparedPlan? cachePlan;
    private CancellationTokenSource? cacheCareOperation;
    private sealed record PlanRow(string Name, long Bytes)
    {
        public override string ToString() => $"Исключить: {Name} · {Bytes:N0} байт";
    }

    private void SetCacheCareBusy(bool busy)
    {
        cacheCareBusy = busy;
        careCategory.IsEnabled = !busy && !gaming && !safeMode;
        PermitCache.IsEnabled = !busy && !safeMode && !readOnly && !gaming && cachePlan is { Count: > 0 };
        CacheAnalysis.IsEnabled = !busy && !safeMode && !gaming;
        CachePlanItems.IsEnabled = !busy;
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
            CachePlanItems.ItemsSource = null;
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
        var excluded = CachePlanItems.SelectedItems.Cast<PlanRow>().Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        CachePlanItems.ItemsSource = null;
        cachePlan = null; // A confirmed list cannot be retried or silently refreshed.
        using var cancel = new CancellationTokenSource();
        cacheCareOperation = cancel;
        SetCacheCareBusy(true);
        CareReport.Text = TranslateStudio("Проверяем и удаляем копии только из плана…");
        try
        {
            var report = await Task.Run(() => plan.Apply(cancel.Token, excluded));
            var summary = string.Format(TranslateStudio("Удалено копий: {0}. Пропущено: {1}. Размер файлов: {2:N0} байт."),
                report.Removed, report.Skipped, report.LogicalBytes);
            CareReport.Text = report.Cancelled
                ? $"{TranslateStudio("Очистка отменена.")} {summary} Не обработано: {plan.Count - excluded.Count - report.Removed - report.Skipped}."
                : summary;
            if (excluded.Count != 0) CareReport.Text += $" Исключено тобой: {excluded.Count}.";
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
        CachePlanItems.ItemsSource = null;
        using var cancel = new CancellationTokenSource();
        cacheCareOperation = cancel;
        SetCacheCareBusy(true);
        CareReport.Text = TranslateStudio("Собираем план. Файлы не изменяются…");
        try
        {
            var cleaner = careCategory.SelectedIndex == 1 ? PreviewCleanup.NpmLogs() : new PreviewCleanup(store.DirectoryPath);
            var result = await Task.Run(() => cleaner.Prepare(cancel.Token));
            cancel.Token.ThrowIfCancellationRequested();
            cachePlan = result;
            CachePlanItems.ItemsSource = result.Files.Select(x => new PlanRow(x.Id, x.LogicalBytes)).ToArray();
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
    private async void AnalyzeCleanupCategory(object sender, RoutedEventArgs e)
    {
        if (cacheCareBusy || diskScan != null || safeMode || gaming || !SystemCarePage.IsVisible) return;
        DiscardCacheCarePlan();
        using var cancel = new CancellationTokenSource();
        cacheCareOperation = cancel;
        SetCacheCareBusy(true);
        var mode = ReferenceEquals(sender, DeepAudit) ? CleanupAuditMode.Deep : CleanupAuditMode.Gaming;
        CleanupAuditStatus.Text = "Считаем размер. Файлы не изменяются.";
        try
        {
            var results = await Task.Run(() => CleanupAudit.Scan(mode, cancel.Token));
            cancel.Token.ThrowIfCancellationRequested();
            CleanupAuditStatus.Text = string.Join(Environment.NewLine, results.Select(entry =>
            {
                string name = entry.Id switch
                {
                    "windows-user-temp" => "Локальная временная папка",
                    "directx-user-shader-cache" => "Кэш шейдеров DirectX",
                    "nvidia-user-dx-cache" => "Кэш NVIDIA DXCache",
                    _ => entry.Id.Replace('-', ' ')
                };
                return entry.State switch
                {
                    CleanupAuditState.Missing => $"{name}: не найден.",
                    CleanupAuditState.Unavailable => $"{name}: недоступен для безопасной проверки.",
                    _ => $"{name}: {entry.LogicalBytes:N0} байт логического размера, {entry.Files:N0} файлов." +
                         (entry.Limited || entry.Skipped != 0 ? $" Частичный результат, пропущено: {entry.Skipped:N0}." : "")
                };
            }));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            CleanupAuditStatus.Text = "Анализ отменён. Файлы не изменены.";
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Security.SecurityException)
        {
            CleanupAuditStatus.Text = "Категория недоступна для безопасной проверки.";
        }
        finally { cacheCareOperation = null; SetCacheCareBusy(false); }
    }
}
