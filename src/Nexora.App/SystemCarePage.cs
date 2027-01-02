using System;
using System.Linq;
using System.Diagnostics;
using System.IO;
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
    private int careWorkerMode=-1, careStagingMode=-1;
    private readonly System.Windows.Controls.ComboBox careBackend = new()
    {
        Name = "SystemCareScanBackend", HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new(0,0,0,8), MinWidth = 205,
        ToolTip = "Инвентаризация Rust ограничена кэшем NEXORA. Сверка форматов нескольких категорий не создаёт разрешения на удаление."
    };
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
        // A category belongs to this explicit host, never to the incidental parent or child
        // indices of the Analyze button (which lives inside a separate reviewable card).
        var panel = CarePlanOptionsHost;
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
        panel.Children.Add(careSize);
        panel.Children.Add(careOptions);
        panel.Children.Add(careProgress);
        careAdvancedGroup.Content=careAdvanced;
        panel.Children.Add(careAdvancedGroup);
        CareExternalToolsHost.Children.Add(nativeStorage);
        CareExternalToolsHost.Children.Add(componentCare);
        componentCare.Click+=ServiceComponentStore;
        AddBin(CareExternalToolsHost);
        careSize.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Accent");
        if (!safeMode && !readOnly && NativePilot.IsPackaged)
        {
            careBackend.Items.Add("Обычный анализ (C#)");
            careBackend.Items.Add("Инвентаризация кэша (Rust)");
            careBackend.Items.Add("Сверить форматы C# и Rust");
            careBackend.Items.Add("Сверить списки C# и Rust (без удаления)");
            careBackend.Items.Add("Проверить архив журнала NEXORA (без удаления)");
            if(NativePilot.IsOwnedLabBuild)careBackend.Items.Add("Лаборатория: два одноразовых отчёта (не очистка компьютера)");
            if(NamedRuntimePilot.IsPackaged){
                careWorkerMode=careBackend.Items.Add("Rust Worker · отдельный процесс, без удаления");
                careStagingMode=careBackend.Items.Add("Rust Worker · незавершённый импорт обоев, без удаления");
            }
            careBackend.SelectedIndex = 0;
            System.Windows.Automation.AutomationProperties.SetName(careBackend, "Метод сканирования");
            careBackend.SelectionChanged += (_, _) => DiscardCacheCarePlan();
            panel.Children.Insert(panel.Children.IndexOf(careOptions), careBackend);
        }
        nativeStorage.IsEnabled = !safeMode && !readOnly && !gaming;
        nativeStorage.Click += OpenNativeStorage;
        CachePlanItems.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "Ground");
        CachePlanItems.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "Ink");
        ((System.Windows.Controls.TextBlock)PermitCache.Content).Text =
            "Разрешаю безвозвратно удалить только оставшиеся файлы этого плана";
        InstallCarePlanReview();
    }

    private bool cacheCareBusy;
    private CareRegistry.Batch? cachePlan;
    private CancellationTokenSource? cacheCareOperation;
    private sealed record PlanRow(string Name, long Bytes)
    {
        // Name remains the exact original opaque key for exclusions. Presentation is one-way only.
        public string DisplayName {get;}=FileLabel(Name);
        private static string FileLabel(string id)
        {
            int prefix=id.LastIndexOf(" / ",StringComparison.Ordinal);
            var key=prefix>=0?id[(prefix+3)..]:id;
            var leaf=key[(Math.Max(key.LastIndexOf('/'),key.LastIndexOf('\\'))+1)..];
            if(leaf.Length==0)return "—";
            return leaf.Length<=46?leaf:leaf[..29]+"…"+leaf[^12..];
        }
        public string Category {get;}=Name.Contains(" / ",StringComparison.Ordinal)?Name[..Name.IndexOf(" / ",StringComparison.Ordinal)]:"—";
        public string Size {get;}=CareVolume(Bytes);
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
        careBackend.IsEnabled = !busy && !gaming && !safeMode && !readOnly;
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
        var entries=safeMode?Array.Empty<CleanupHistoryEntry>():log.ReadCleanupHistory();
        var latest=entries.FirstOrDefault();
        CareHistoryRemoved.Text=latest?.Removed?.ToString("N0")??"—"; CareHistorySkipped.Text=latest?.Skipped?.ToString("N0")??"—";
        CareHistoryBytes.Text=latest?.LogicalBytes is long bytes?CareVolume(bytes):"—";
        if(safeMode){CleanupHistory.ItemsSource=null;CareLatestResult.Text=TranslateStudio("Недоступно в безопасном режиме");return;}
        CleanupHistory.ItemsSource = entries.Select(entry =>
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
        CareLatestResult.Text=CleanupHistory.Items.Cast<string>().FirstOrDefault()??TranslateStudio("Нет сохранённых итогов очистки.");

    }

    private void DiscardCacheCarePlan()
    {
        cacheCareOperation?.Cancel();
        ClearCareFileDetail();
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
        if (!CareFilesPane.IsVisible || desktopSessionLocked || cacheCareBusy || diskScan != null || safeMode || readOnly || gaming || PermitCache.IsChecked != true ||
            !PermitCache.IsEnabled || cachePlan is not { Count: > 0 } plan)
            return;
        // Re-evaluate the exact reviewed plan and exclusions before the existing one-shot executor.
        if (!TryTakeCareReviewApproval(plan, out var excluded))
        {
            PermitCache.IsChecked = false;
            CareReport.Text = "Подтверждение устарело или состав плана не совпадает. Проверь список заново.";
            return;
        }
        PermitCache.IsChecked = false;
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
        if (!CareAnalysisPane.IsVisible || desktopSessionLocked || cacheCareBusy || diskScan != null || safeMode || gaming) return;
        PermitCache.IsChecked = false;
        careSize.Text = "— МиБ";
        cachePlan = null;
        CachePlanItems.ItemsSource = null;
        using var cancel = new CancellationTokenSource();
        cacheCareOperation = cancel;
        SetCacheCareBusy(true);
        int mode = !readOnly && NativePilot.IsPackaged ? Math.Max(0, careBackend.SelectedIndex) : 0;
        CareReport.Text = mode switch
        {
            1 => "Читаем метаданные кэша NEXORA. Файлы не изменяются…",
            2 => "Сверяем форматы C# и Rust. Файлы не изменяются…",
            3 => "Сверяем списки C# и Rust. Файлы не изменяются…",
            4 => "Проверяем только архив журнала NEXORA. Файлы не изменяются…",
            _ when mode==careWorkerMode || mode==careStagingMode => "Запускаем отдельный Rust-процесс. Файлы не изменяются…",
            _ => TranslateStudio("Собираем план. Файлы не изменяются…")
        };
        try
        {
            if(mode==careStagingMode){
                await RunSystemCareWorkerV20(7,cancel);
                return;
            }
            if(mode==5 && NativePilot.IsOwnedLabBuild){
                if(MessageBox.Show(this,"Создать в новом тестовом каталоге два синтетических отчёта (MSI и Java), удалить их и проверить сохранность контрольного файла? Реальные файлы не используются. Пустая папка лаборатории остаётся в Temp.",
                    "Только лабораторные данные",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes){
                    CareReport.Text="Проверка отменена до создания файлов.";return;
                }
                cancel.Token.ThrowIfCancellationRequested();
                CancelCacheCare.IsEnabled=false;
                CareReport.Text=await Task.Run(NativePilot.RunConfirmedOwnedDiagnostics);
                return;
            }
            if (mode == 4)
            {
                string profile = store.DirectoryPath;
                try
                {
                    CareReport.Text = await Task.Run(() => CompareOwnedLogArchive(profile,cancel.Token));
                    cancel.Token.ThrowIfCancellationRequested();
                }
                catch (Exception ex) when (NativePilot.IsUnavailable(ex) || ex is System.Security.SecurityException)
                {
                    CareReport.Text = "Архив не удалось проверить. Активный журнал не читался; удаление недоступно.";
                }
                return;
            }
            var choices = careOptions.Children.OfType<System.Windows.Controls.Border>().Concat(careAdvanced.Children.OfType<System.Windows.Controls.Border>())
                .Select(tile => (System.Windows.Controls.CheckBox)tile.Child)
                .Where(x => x.IsChecked == true).Select(x => (int)x.Tag).ToArray();
            if (choices.Length == 0) { CareReport.Text = "Выбери категорию."; return; }
            if(mode==careWorkerMode){
                var rule=choices.Length==1?CareRegistry.NormalizedKind(choices[0]) switch{
                    CareRegistry.Kind.Video=>1, CareRegistry.Kind.Msi=>2, CareRegistry.Kind.Dump=>3,
                    CareRegistry.Kind.JavaFatal=>4, CareRegistry.Kind.MsbuildFailure=>5, _=>0
                }:0;
                if(rule==0){CareReport.Text="Выбери одну категорию: копии MP4, журналы MSI, дампы приложений, отчёты Java или MSBuild.";return;}
                await RunSystemCareWorkerV20((byte)rule,cancel);
                return;
            }
            if (mode == 3)
            {
                if (choices.Length != 1 || CareRegistry.NormalizedKind(choices[0]) is not { } normalizedKind)
                {
                    CareReport.Text = "Для сверки выбери одну категорию: копии MP4, завершённые журналы MSI, дампы приложений, отчёты Java или MSBuild (Temp/MSBuildTemp), миниатюры Firefox или HTTP-кэш Firefox / Chrome / Edge.";
                    return;
                }
                var progress = new Progress<NativePilot.ScanProgress>();
                progress.ProgressChanged += (_, change) =>
                {
                    if (ReferenceEquals(cacheCareOperation, cancel) && !cancel.IsCancellationRequested)
                        CareReport.Text = $"Сверяем списки кандидатов: просмотрено {change.Visited:N0}. Файлы не изменяются.";
                };
                try
                {
                    string profile = store.DirectoryPath;
                    var previewReport = await Task.Run(() => CompareOwnedPreviewPlans(profile, normalizedKind, progress, cancel.Token));
                    cancel.Token.ThrowIfCancellationRequested();
                    CareReport.Text = previewReport;
                }
                catch (Exception ex) when (NativePilot.IsUnavailable(ex) || ex is System.Security.SecurityException)
                {
                    CareReport.Text = "Сверка списков недоступна на этом каталоге. Удаление недоступно.";
                }
                return;
            }
            if (mode == 1)
            {
                if (choices.Length != 1 || choices[0] != 0)
                {
                    CareReport.Text = "Инвентаризация Rust работает только с кэшем NEXORA. Для других категорий выбери C# или сверку форматов.";
                    return;
                }
                var updates = new Progress<NativePilot.ScanProgress>();
                updates.ProgressChanged += (_, value) =>
                {
                    if (ReferenceEquals(cacheCareOperation, cancel) && !cancel.IsCancellationRequested)
                        CareReport.Text = $"Читаем кэш NEXORA: просмотрено {value.Visited:N0}. Файлы не изменяются.";
                };
                try
                {
                    var scanned = await Task.Run(() => ScanOwnedCache(updates, cancel.Token));
                    cancel.Token.ThrowIfCancellationRequested();
                    CareReport.Text = FormatNativeCareProgress(scanned.result, scanned.elapsed) + "\nПлан удаления не создавался.";
                }
                catch (Exception ex) when (NativePilot.IsUnavailable(ex) || ex is System.Security.SecurityException)
                {
                    CareReport.Text = "Инвентаризация Rust недоступна. План удаления не создан. Для штатного анализа выбери C#.";
                }
                return;
            }

            var managed = await Task.Run(() =>
            {
                NativePilot? pilot = null;
                try
                {
                    if (mode == 2)
                    {
                        try { pilot = NativePilot.OpenPackaged(); }
                        catch (Exception ex) when (NativePilot.IsUnavailable(ex) || ex is System.Security.SecurityException) { }
                    }
                    CareFormatComparison? comparison = pilot?.CanValidateAssets == true
                        ? new(pilot.CompareCareFormat)
                        : null;
                    var plan = CareRegistry.Prepare(store.DirectoryPath, choices, cancel.Token, comparison);
                    return (plan, counts: comparison?.Counts);
                }
                finally { pilot?.Dispose(); }
            });
            var result = managed.plan;
            cancel.Token.ThrowIfCancellationRequested();
            cachePlan = mode == 2 ? null : result;
            careSize.Text = mode == 2
                ? $"{CareVolume(result.LogicalBytes)}   ·   Кандидатов C#  {result.Count:N0}"
                : $"{CareVolume(result.LogicalBytes)}   ·   Файлов в плане  {result.Count:N0}";
            CachePlanItems.ItemsSource = mode == 2 ? null : result.Files.Select(x => new PlanRow(x.Id, x.LogicalBytes)).ToArray();
            CareReport.Text = (mode == 2
                ? $"Кандидатов C#: {result.Count:N0}. План удаления недоступен в режиме сверки."
                : string.Format(TranslateStudio("Файлов в плане: {0}   ·   Объём: {1:N0} байт   ·   Пропущено: {2}. Ничего не удалено."),
                    result.Count, result.LogicalBytes, result.Scanned - result.Count)) +
                (result.Truncated ? " " + TranslateStudio("Проверены первые 512 файлов.") : "") +
                (result.Count > 0 && mode != 2 ? " " + TranslateStudio("Перед удалением сверим содержимое и пропустим всё, что изменилось.") : "");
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
            if (mode == 2) CareReport.Text += "\n\n" + FormatCareParity(managed.counts);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            CareReport.Text = TranslateStudio("Подготовка отменена. Ничего не удалено.");
        }
        catch (Exception ex) when (IsWallpaperError(ex)) { CareReport.Text = TranslateStudio("Кэш недоступен."); }
        finally { cacheCareOperation = null; SetCacheCareBusy(false); }
    }
    private static string FormatCareParity(System.Collections.Generic.IReadOnlyList<CareFormatComparison.RuleCounts>? counts)
    {
        const string boundary = " Сверка проверяет только формат на одинаковых байтах. Удаление в этом режиме недоступно.";
        if (counts is null)
            return "Проверка Rust недоступна; показан результат C#." + boundary;
        if (counts.Count == 0)
            return "Нет подходящих файлов для сверки. Поддерживаются MSI, минидампы, MSBuild, HotSpot и миниатюры Firefox." + boundary;
        return string.Join(Environment.NewLine, counts.Select(item =>
        {
            string label = item.Rule switch
            {
                CareRegistry.Kind.Msi => "MSI",
                CareRegistry.Kind.Dump => "Минидампы",
                CareRegistry.Kind.MsbuildFailure => "MSBuild",
                CareRegistry.Kind.JavaFatal => "HotSpot",
                _ => "Миниатюры Firefox"
            };
            string details = item.Unavailable == 0 ? "" : $" Границы формата: {item.InputBounds:N0}; " +
                $"лимит сверки: {item.BudgetReached:N0}; не прошли предварительные условия: {item.PrecheckUnverified:N0}; " +
                $"не получен снимок: {item.SnapshotUnavailable:N0}; Rust недоступен: {item.NativeUnavailable:N0}.";
            string observation = item.ObservationOnly == 0 ? "" :
                $" Отдельные имена вне правил удаления: {item.ObservationOnly:N0}; эти файлы не входят в план.";
            return $"{label}: сверено {item.Compared:N0}, расхождений {item.Mismatches:N0}, пропущено в сверке {item.Unavailable:N0}." +
                details + observation;
        })) + boundary;
    }

    private (NativePilot.ScanProgress result, TimeSpan elapsed) ScanOwnedCache(
        IProgress<NativePilot.ScanProgress> progress, CancellationToken token)
    {
        string path = Path.Combine(store.DirectoryPath, "mp4-preview-cache");
        using var pilot = NativePilot.OpenPackaged();
        var clock = Stopwatch.StartNew();
        var nextProgress = TimeSpan.Zero;
        var result = pilot.ScanDirectoryBatches(path, 256, 1_000_000, 16, token, value =>
        {
            if (value.State == NativePilot.ScanState.More && clock.Elapsed >= nextProgress)
            {
                progress.Report(value);
                nextProgress = clock.Elapsed + TimeSpan.FromMilliseconds(200);
            }
        });
        return (result, clock.Elapsed);
    }

    private static string FormatNativeCareProgress(NativePilot.ScanProgress view, TimeSpan elapsed)
    {
        bool incomplete = view.State != NativePilot.ScanState.Complete ||
                          view.Inaccessible != 0 || view.EnumerationErrors != 0;
        return $"Rust: {view.Eligible:N0} файлов, {view.LogicalBytes:N0} логических байт, {elapsed.TotalMilliseconds:N0} мс. " +
            $"Пропущено по правилам: {view.Skipped:N0}; недоступно: {view.Inaccessible:N0}; " +
            $"ошибок перечисления: {view.EnumerationErrors:N0}." +
            (incomplete ? " Показан частичный результат." : "");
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
