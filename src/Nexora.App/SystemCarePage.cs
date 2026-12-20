using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly System.Windows.Controls.TextBlock careSize = new()
    {
        FontSize = 28, FontWeight = FontWeights.SemiBold, Margin = new(0,0,0,10), Text = "— МиБ"
    };
    private readonly System.Windows.Controls.WrapPanel careOptions = new();
    private readonly System.Windows.Controls.WrapPanel careAdvanced = new();
    private readonly System.Windows.Controls.Expander careAdvancedGroup = new() {
        Header="Расширенная очистка · выбери вручную", Margin=new(0,0,0,8), IsExpanded=false
    };
    private readonly System.Windows.Controls.Button nativeStorage = new()
    {
        Content = "Открыть настройки хранилища Windows",
        ToolTip = "Откроется системное окно. NEXORA ничего не удаляет.",
        HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 0, 0, 8)
    };

    private void OpenNativeStorage(object sender, RoutedEventArgs args)
    {
        if (safeMode || readOnly || gaming || cacheCareBusy || !OperatingSystem.IsWindowsVersionAtLeast(10)) return;
        try
        {
            using var opened = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "ms-settings:storagesense") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        { CareReport.Text = "Не удалось открыть хранилище Windows. Настройки не изменены."; }
    }
    private readonly System.Windows.Controls.ProgressBar careProgress = new()
    {
        Height = 3, Visibility = Visibility.Collapsed, Margin = new Thickness(0,0,0,10)
    };
    private static string CareVolume(long size) => size switch
    {
        < 1024 => $"{size:N0} Б",
        < 1048576 => $"{size/1024d:N1} КиБ",
        _ => $"{size/1048576d:N2} МиБ"
    };
    private void InitializeCareCategories()
    {
        var panel = (System.Windows.Controls.StackPanel)CacheAnalysis.Parent;
        ((System.Windows.Controls.TextBlock)panel.Children[0]).Text = "Smart Clean";
        ((System.Windows.Controls.TextBlock)panel.Children[1]).Text =
            "По умолчанию выбраны только копии NEXORA. Расширенные кэши требуют повторной загрузки или компиляции; офлайн-копия может стать недоступна. Журналы нужны для диагностики. Проверь план до удаления.";
        for (int i = 0; i < CareRegistry.Labels.Count; i++)
        {
            var option = new System.Windows.Controls.CheckBox
            {
                Content = (i == 0 ? "▶  " : i is 12 or 13 ? "↓  " : i == 3 ? "⚠  " : "≡  ") + CareRegistry.Labels[i], IsChecked = i == 0, Tag = i, Margin = new Thickness(0,0,16,10)
            };
            option.Checked += (_,_) => DiscardCacheCarePlan();
            option.Unchecked += (_,_) => DiscardCacheCarePlan();
            var tile = new System.Windows.Controls.Border
            {
                Padding = new Thickness(11,10,5,0), CornerRadius = new CornerRadius(8),
                Margin = new Thickness(0,0,6,6), Child = option
            };
            tile.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Ground");
            (i==0 ? careOptions : careAdvanced).Children.Add(tile);
        }
        panel.Children.Insert(2, careOptions);
        panel.Children.Insert(3, careProgress);
        careAdvancedGroup.Content=careAdvanced;
        panel.Children.Insert(4, careAdvancedGroup);
        panel.Children.Insert(5, nativeStorage);
        panel.Children.Insert(6,componentCare);
        componentCare.Click+=ServiceComponentStore;
        AddBin(panel);
        careSize.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Accent");
        panel.Children.Insert(2, careSize);
        nativeStorage.IsEnabled = !safeMode && !readOnly && !gaming;
        nativeStorage.Click += OpenNativeStorage;
        CachePlanItems.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "Ground");
        CachePlanItems.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "Ink");
        ((System.Windows.Controls.TextBlock)PermitCache.Content).Text =
            "Разрешаю безвозвратно удалить только файлы из этого плана с учётом исключений";
    }

    private bool cacheCareBusy;
    private CareRegistry.Batch? cachePlan;
    private CancellationTokenSource? cacheCareOperation;
    private sealed record PlanRow(string Name, long Bytes)
    {
        public override string ToString() => $"Исключить: {Name} · {Bytes:N0} байт";
    }

    private void SetCacheCareBusy(bool busy)
    {
        busy |= buildingComponentPlan;
        cacheCareBusy = busy;
        componentCare.IsEnabled=!busy && !gaming && !safeMode && !readOnly && OperatingSystem.IsWindowsVersionAtLeast(10,0,19045) && Environment.Is64BitProcess;
        careAdvancedGroup.IsEnabled=!busy && !gaming && !safeMode;
        careProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        careProgress.IsIndeterminate = busy;
        careOptions.IsEnabled = !busy && !gaming && !safeMode;
        nativeStorage.IsEnabled = !busy && !gaming && !safeMode && !readOnly;
        PermitCache.IsEnabled = !busy && !safeMode && !readOnly && !gaming && cachePlan is { Count: > 0 };
        CacheAnalysis.IsEnabled = !busy && !safeMode && !gaming;
        CachePlanItems.IsEnabled = !busy;
        CancelCacheCare.Visibility = busy && !buildingComponentPlan ? Visibility.Visible : Visibility.Collapsed;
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
            careSize.Text = "— МиБ";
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
        careSize.Text = "— МиБ";
        cachePlan = null; // A confirmed list cannot be retried or silently refreshed.
        using var cancel = new CancellationTokenSource();
        cacheCareOperation = cancel;
        SetCacheCareBusy(true);
        CareReport.Text = TranslateStudio("Проверяем и удаляем только подтверждённые файлы…");
        try
        {
            var result = await Task.Run(() => {var before=plan.SampleFreeSpace();var outcome=plan.Apply(cancel.Token,excluded);return (before,outcome,after:plan.SampleFreeSpace());});
            var report=result.outcome;
            var summary = string.Format(TranslateStudio("Удалено файлов: {0}. Пропущено: {1}. Размер файлов: {2:N0} байт."),
                report.Removed, report.Skipped, report.LogicalBytes);
            careSize.Text = $"Удалено   {CareVolume(report.LogicalBytes)}";
            CareReport.Text = report.Cancelled
                ? $"{TranslateStudio("Очистка отменена.")} {summary} Не обработано: {plan.Count - excluded.Count - report.Removed - report.Skipped}."
                : summary;
            if (excluded.Count != 0) CareReport.Text += $" Исключено тобой: {excluded.Count}.";
            foreach(var (drive,before) in result.before)
                if(result.after.TryGetValue(drive,out long after))
                    CareReport.Text+=$"\n{drive} Свободное место: изменение {after-before:+#,0;-#,0;0} байт (включает другие процессы).";
            if(result.before.Count==0 || result.after.Count!=result.before.Count)CareReport.Text+="\nИзменение свободного места не измерено для всех томов.";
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
        careSize.Text = "— МиБ";
        cachePlan = null;
        CachePlanItems.ItemsSource = null;
        using var cancel = new CancellationTokenSource();
        cacheCareOperation = cancel;
        SetCacheCareBusy(true);
        CareReport.Text = TranslateStudio("Собираем план. Файлы не изменяются…");
        try
        {
            var choices = careOptions.Children.OfType<System.Windows.Controls.Border>().Concat(careAdvanced.Children.OfType<System.Windows.Controls.Border>())
                .Select(tile => (System.Windows.Controls.CheckBox)tile.Child)
                .Where(x => x.IsChecked == true).Select(x => (int)x.Tag).ToArray();
            if (choices.Length == 0) { CareReport.Text = "Выбери категорию."; return; }
            var result = await Task.Run(() => CareRegistry.Prepare(store.DirectoryPath, choices, cancel.Token));
            cancel.Token.ThrowIfCancellationRequested();
            cachePlan = result;
            careSize.Text = $"{CareVolume(result.LogicalBytes)}   ·   Файлов в плане  {result.Count:N0}";
            CachePlanItems.ItemsSource = result.Files.Select(x => new PlanRow(x.Id, x.LogicalBytes)).ToArray();
            CareReport.Text = string.Format(TranslateStudio("Файлов в плане: {0}   ·   Объём: {1:N0} байт   ·   Пропущено: {2}. Ничего не удалено."),
                result.Count, result.LogicalBytes, result.Scanned - result.Count) +
                (result.Truncated ? " " + TranslateStudio("Проверены первые 512 файлов.") : "") +
                (result.Count > 0 ? " " + TranslateStudio("Перед удалением сверим содержимое и пропустим всё, что изменилось.") : "");
            foreach (var category in result.Categories.Where(x => x.Files > 0 || x.Limited))
            {
                string kind = category.Index ==22 ? "эскизы могут оставаться пустыми до повторного открытия страниц" :
                    category.Index is 15 or 16 ? "часть страниц потребуется загрузить повторно" :
                    category.Index is 17 or 21 ? "скопированный пакет может стать недоступен офлайн" :
                    category.Index ==18 ? "следующая сборка может занять больше времени" :
                    category.Index is 0 or 12 or 13 ? "кэш можно создать заново" :
                    category.Index == 3 ? "дампы нужны для диагностики сбоев" : "только старые диагностические журналы";
                CareReport.Text += $"\n{CareRegistry.Labels[category.Index]}: файлов {category.Files:N0}, " +
                    $"{CareVolume(category.LogicalBytes)} ({kind})" +
                    (category.Limited ? "; проверена только часть папки." : ".");
            }
            if (result.Notices.Count > 0) CareReport.Text += Environment.NewLine + string.Join(Environment.NewLine, result.Notices);
            CareReport.Text += "\nПропускаем свежие, занятые, связанные и неподтверждённые файлы. Размер логический.";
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
