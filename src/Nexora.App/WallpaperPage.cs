using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly SemaphoreSlim previewGate = new(1, 1);
    private WallpaperLibrary? wallpaperLibrary;
    private WallpaperUndoStore? wallpaperUndo;
    private bool undoProblem;
    private bool offerManualWallpaperRecovery;
    private bool undoPending;
    // Single explicit COM operation, independently fenced from ExperimentalWallpaper
    // (batch/experimental paths) and from the Explorer live wallpaper layer.
    private bool StaticWallpaperContext => StaticWallpaperPolicy.AllowsContext(
        desktopAllowed && desktopNotificationsActive, safeMode, readOnly, gaming, desktopSessionLocked,
        System.Windows.Forms.SystemInformation.TerminalServerSession);
    private WallpaperTargetReader StaticDesktop(WallpaperTarget[] topology) =>
        new(allowMultiple: true, exactTopology: topology, requireFixedStatic: true);
    private WallpaperUndoStore DesktopUndo => wallpaperUndo ??= new(Path.Combine(store.DirectoryPath, "wallpaper-rollback"));
    private bool ExperimentalWallpaper => !safeMode && Application.Current is App { ExperimentalWallpaper: true };
    private int previewRevision;
    private int previewWidth, previewHeight;
    private const string SpanTargetId = "@nexora-span";
    private WallpaperTarget[] wallpaperActiveTargets = [];
    private DispatcherTimer? wallpaperTopologyRetry;
    private int wallpaperTopologyRetries;
    private bool importInProgress;
    private WallpaperEntry[] cachedWallpaperEntries = [];
    private WallpaperLibrary WallLibrary => wallpaperLibrary ??= new(Path.Combine(store.DirectoryPath, "wallpapers"));

    private void OpenWallpapers(object sender, RoutedEventArgs e)
    {
        WallpaperNav.IsChecked = true;
        UpdateWallpaperActionButtons();
        WallpaperBack.Focus();
    }

    private void CloseWallpapers(object sender, RoutedEventArgs e)
    {
        HomeNav.IsChecked = true;
        WallpaperShortcut.Focus();
    }

    private void ClearWallpaperSearch(object sender, RoutedEventArgs e)
    {
        WallpaperSearch.Clear();
        WallpaperSearch.Focus();
    }

    private void WallpaperSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (WallpaperList is null || WallpaperClearSearch is null || WallpaperSearchStatus is null || WallpaperSearch is null) return;
        RenderWallpaperSearch(WallpaperList.SelectedItem as WallpaperEntry);
    }

    private void StepWallpaperPreview(object sender, RoutedEventArgs e)
    {
        if (WallpaperList.ItemsSource is not WallpaperEntry[] entries || sender is not Button { Tag: string direction }) return;
        var current = WallpaperList.SelectedItem as WallpaperEntry;
        if (WallpaperLibrary.StepPreview(entries, current, direction == "next") is { } next)
        {
            WallpaperList.SelectedItem = next;
            WallpaperList.ScrollIntoView(next);
        }
    }

    private void UpdateWallpaperPreviewNavigation()
    {
        if (WallpaperPrevious is null || WallpaperNext is null || WallpaperList is null) return;
        bool canNavigate = WallpaperList.Items.Count > 1 ||
            (WallpaperList.Items.Count == 1 && WallpaperList.SelectedItem is null);
        WallpaperPrevious.IsEnabled = WallpaperNext.IsEnabled = canNavigate;
    }

    private void RenderWallpaperSearch(WallpaperEntry? selected)
    {
        string query = WallpaperSearch.Text.Trim();
        WallpaperClearSearch.IsEnabled = WallpaperSearch.Text.Length != 0;
        var matches = WallpaperLibrary.FilterTitles(cachedWallpaperEntries, query);
        if (WallpaperList.ItemsSource is not WallpaperEntry[] visible || !visible.SequenceEqual(matches))
            WallpaperList.ItemsSource = matches;
        if (selected is not null)
            WallpaperList.SelectedItem = matches.FirstOrDefault(e => e.FileName == selected.FileName);
        WallpaperSearchStatus.Text = query.Length == 0 ? "" : matches.Length == 0
            ? "Совпадений нет." : $"Найдено: {matches.Length} из {cachedWallpaperEntries.Length}.";
        UpdateWallpaperPreviewNavigation();
    }

    private void ReloadWallpapers(WallpaperEntry? selected = null)
    {
        try
        {
            cachedWallpaperEntries = WallLibrary.List();
            RenderWallpaperSearch(selected ?? WallpaperList.SelectedItem as WallpaperEntry);
            WallpaperStatus.Text = cachedWallpaperEntries.Length == 0 ? "Библиотека пока пуста." : $"Изображений: {cachedWallpaperEntries.Length}";
            WallpaperImport.IsEnabled = !safeMode && !importInProgress;
        }
        catch (Exception ex) when (IsWallpaperError(ex))
        {
            cachedWallpaperEntries = [];
            RenderWallpaperSearch(null);
            WallpaperImport.IsEnabled = false;
            WallpaperStatus.Text = "Не удалось открыть локальную библиотеку.";
            log.Write("wallpaper_library_unavailable");
        }
    }

    private async void ImportWallpaper(object sender, RoutedEventArgs e)
    {
        if (safeMode || importInProgress || batchBusy) return;
        var dialog = new OpenFileDialog
        {
            Title = "Добавить изображения PNG",
            Filter = "Изображения PNG (*.png)|*.png",
            CheckFileExists = true,
            Multiselect = true,
            DereferenceLinks = false
        };
        if (dialog.ShowDialog(this) != true) return;
        string[] paths = dialog.FileNames;
        if (paths.Length > MaxPngsPerImport)
        {
            WallpaperStatus.Text = $"Выбери не больше {MaxPngsPerImport} PNG за один раз. Библиотека не изменена.";
            return;
        }
        importInProgress = true;
        WallpaperImport.IsEnabled = false;
        WallpaperRemove.IsEnabled = false;
        WallpaperStatus.Text = "Проверка изображений…";
        try
        {
            var library = WallLibrary;
            var result = await Task.Run(() => ImportPngs(library, paths));
            if (result.Last is not null) ReloadWallpapers(result.Last);
            WallpaperStatus.Text = result.Added == 0 && result.Duplicates == 0
                ? "Не удалось добавить PNG. Проверь файлы и свободное место в библиотеке."
                : $"Добавлено: {result.Added} · Уже в библиотеке: {result.Duplicates} · Не добавлено: {result.Rejected}.";
            if (result.Rejected != 0) log.Write("wallpaper_import_rejected");
        }
        catch (Exception ex) when (IsWallpaperError(ex))
        {
            WallpaperStatus.Text = "Не удалось добавить PNG. Проверь файл и свободное место в библиотеке.";
            log.Write("wallpaper_import_rejected");
        }
        finally
        {
            importInProgress = false;
            LoadGallery();
            WallpaperImport.IsEnabled = !safeMode;
            UpdateWallpaperActionButtons();
        }
    }

    private const int MaxPngsPerImport = 96;

    private static (WallpaperEntry? Last, int Added, int Duplicates, int Rejected) ImportPngs(WallpaperLibrary library, string[] paths)
    {
        if (paths.Length > MaxPngsPerImport)
            throw new InvalidDataException("Too many PNGs selected for a single import.");
        WallpaperEntry? last = null;
        int added = 0, duplicates = 0, rejected = 0;
        foreach (string path in paths)
        {
            try
            {
                var png = WallpaperLibrary.ReadPng(path);
                _ = DecodeWallpaper(png);
                var entry = library.Import(path, png);
                last = entry.Entry;
                if (entry.Added) added++;
                else duplicates++;
            }
            catch (Exception ex) when (IsWallpaperError(ex))
            {
                // A failed file must not discard earlier imports or skip later selections.
                rejected++;
            }
        }
        return (last, added, duplicates, rejected);
    }

    private async void PreviewWallpaper(object sender, SelectionChangedEventArgs e)
    {
        UpdateWallpaperPreviewNavigation();
        int revision = ++previewRevision;
        WallpaperPreview.Source = null;
        previewWidth = previewHeight = 0;
        UpdateWallpaperFrame();
        WallpaperDimensions.Text = "";
        UpdateWallpaperActionButtons();
        if (WallpaperList.SelectedItem is not WallpaperEntry entry) return;
        var library = WallLibrary;
        await previewGate.WaitAsync();
        try
        {
            if (revision != previewRevision) return;
            var result = await Task.Run(() =>
            {
                var png = library.Read(entry);
                return (Image: DecodeWallpaper(png), png.Width, png.Height);
            });
            if (revision != previewRevision) return;
            WallpaperPreview.Source = result.Image;
            previewWidth = result.Width;
            previewHeight = result.Height;
            UpdateWallpaperFrame();
            WallpaperDimensions.Text = $"{result.Width} × {result.Height} · PNG";
            UpdateWallpaperActionButtons();
        }
        catch (Exception ex) when (IsWallpaperError(ex))
        {
            if (revision == previewRevision)
                WallpaperDimensions.Text = "Эту копию не удалось прочитать. Можно убрать её из библиотеки.";
            log.Write("wallpaper_preview_unavailable");
        }
        finally { previewGate.Release(); }
    }

    private void RemoveWallpaper(object sender, RoutedEventArgs e)
    {
        if (sender!=WallpaperRemove||WallpaperList.SelectedItem is not WallpaperEntry entry) return;
        var selectionEpoch=previewRevision;
        bool Current()=>WallpaperRemove.IsEnabled&&!importInProgress&&!undoProblem&&!undoPending&&!batchPending&&!batchBusy&&!batchUnavailable&&!planUnavailable&&
            selectionEpoch==previewRevision&&Equals(WallpaperList.SelectedItem,entry)&&!cachedPlan.Any(a=>a.FileName==entry.FileName);
        try
        {
            if(!ready||safeMode||readOnly||gaming||desktopSessionLocked||!WallpaperRemove.IsVisible||!Current())return;
            using(WallLibrary.HoldCopyForRemoval(entry)){
                if(!ConfirmReferenceOperation(StudioConsentKind.RemoveLibraryCopy,WallpaperRemove,Current,entry.Title))return;
                UpdateWallpaperActionButtons();
                if(!WallLibrary.List().Contains(entry)||!Current())return;
            }
            // Release the read pin only for the existing synchronous removal. Never open/delete the original source.
            WallLibrary.Remove(entry);
            ReloadWallpapers();
        }
        catch (Exception ex) when (IsWallpaperError(ex))
        {
            WallpaperStatus.Text = "Не удалось убрать копию.";
            log.Write("wallpaper_remove_failed");
        }
    }

    private void RefreshWallpaperTargets(bool retrying = false)
    {
        if (safeMode) return;
        wallpaperTopologyRetry?.Stop();
        if (!retrying) wallpaperTopologyRetries = 3;
        string? selected = (WallpaperTargetList.SelectedItem as WallpaperTarget)?.Id;
        try
        {
            wallpaperActiveTargets = WallpaperTargetReader.Active();
            var options = new[] { new WallpaperTarget("", 0, 0, 0, 0, "Как в исходном PNG") }.Concat(wallpaperActiveTargets).ToList();
            var span = WallpaperPreviewLayout.Span(wallpaperActiveTargets.Select(t => new PlaybackBounds(t.X, t.Y, t.X + t.Width, t.Y + t.Height)).ToArray());
            if (span is { } area)
            {
                options.Add(new(SpanTargetId, area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top,
                    $"Все экраны · {area.Right - area.Left} × {area.Bottom - area.Top} · макет"));
            }
            WallpaperTargetList.ItemsSource = options;
            WallpaperTargetList.SelectedItem = options.FirstOrDefault(e => e.Id == selected) ?? options[0];
            WallpaperTargetNotice.Text = wallpaperActiveTargets.Length == 0 ? "Размеры экранов Windows недоступны." : "";
            UpdateWallpaperActionButtons();
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is InvalidCastException)
        {
            wallpaperActiveTargets = [];
            WallpaperTargetList.ItemsSource = new[] { new WallpaperTarget("", 0, 0, 0, 0, "Как в исходном PNG") };
            WallpaperTargetList.SelectedIndex = 0;
            UpdateWallpaperActionButtons();
            if (IsVisible && WallpaperPage.Visibility == Visibility.Visible && wallpaperTopologyRetries > 0)
            {
                wallpaperTopologyRetries--;
                WallpaperTargetNotice.Text = "Windows обновляет список экранов. Пока доступен исходный предпросмотр.";
                wallpaperTopologyRetry ??= CreateWallpaperTopologyRetry();
                wallpaperTopologyRetry.Start();
            }
            else
            {
                WallpaperTargetNotice.Text = "Не удалось получить размеры экранов. Исходный предпросмотр доступен.";
                log.Write("wallpaper_targets_unavailable");
            }
        }
    }

    private DispatcherTimer CreateWallpaperTopologyRetry()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (IsVisible && WallpaperPage.Visibility == Visibility.Visible) RefreshWallpaperTargets(retrying: true);
        };
        return timer;
    }

    private void ChangeWallpaperFrame(object sender, SelectionChangedEventArgs e)
    {
        UpdateWallpaperFrame();
        UpdateWallpaperActionButtons();
    }
    private void ResizeWallpaperFrame(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) UpdateWallpaperFrame();
    }

    private void UpdateWallpaperFrame()
    {
        if (WallpaperFrame is null || WallpaperTargetList is null || WallpaperMode is null || WallpaperFrameArea is null) return;
        var target = WallpaperTargetList.SelectedItem as WallpaperTarget;
        bool useTarget = target is { Width: > 0, Height: > 0 };
        WallpaperMode.IsEnabled = useTarget;
        WallpaperPreview.Stretch = useTarget && WallpaperMode.SelectedIndex == 1 ? Stretch.UniformToFill : Stretch.Uniform;
        int sourceWidth = useTarget ? target!.Width : Math.Max(1, previewWidth);
        int sourceHeight = useTarget ? target!.Height : Math.Max(1, previewHeight);
        double available = WallpaperFrameArea.ActualWidth > 0 ? Math.Min(520, WallpaperFrameArea.ActualWidth) : 320;
        var size = WallpaperPreviewLayout.FitFrame(sourceWidth, sourceHeight, available, 250);
        WallpaperFrame.Width = Math.Max(1, size.Width);
        WallpaperFrame.Height = Math.Max(1, size.Height);
        DrawWallpaperSpanBounds(target);
    }

    private void DrawWallpaperSpanBounds(WallpaperTarget? target)
    {
        if (WallpaperSpanLines is null) return;
        WallpaperSpanLines.Children.Clear();
        if (target is not { Id: SpanTargetId, Width: > 0, Height: > 0 }) return;
        double sx = Math.Max(0, WallpaperFrame.Width - 2) / target.Width;
        double sy = Math.Max(0, WallpaperFrame.Height - 2) / target.Height;
        foreach (var monitor in wallpaperActiveTargets)
        {
            var border = new System.Windows.Shapes.Rectangle
            {
                Stroke = ResourceBrush("Accent"), StrokeThickness = 2,
                Width = monitor.Width * sx, Height = monitor.Height * sy
            };
            Canvas.SetLeft(border, ((long)monitor.X - target.X) * sx);
            Canvas.SetTop(border, ((long)monitor.Y - target.Y) * sy);
            WallpaperSpanLines.Children.Add(border);
        }
    }

    private void UpdateWallpaperActionButtons()
    {
        if (WallpaperApply is null || WallpaperManualRestore is null || WallpaperTargetList is null || WallpaperList is null) return;
        try
        {
            undoPending = !safeMode && DesktopUndo.Read() is not null;
            undoProblem = false;
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        {
            undoProblem = true;
            undoPending = false;
        }
        ReadBatchState();
        bool exactDisplay = WallpaperTargetList.SelectedItem is WallpaperTarget selected &&
            StaticWallpaperPolicy.AllowsTarget(selected.Id, wallpaperActiveTargets.Select(t => t.Id));
        bool canEdit = StaticWallpaperContext && !batchBusy && !importInProgress;
        bool canApply = canEdit && exactDisplay && !undoPending && !undoProblem && !batchPending &&
            !batchUnavailable && wallpaperSessions.Snapshot().Length == 0;
        bool canRestore = canEdit && undoPending && !undoProblem && wallpaperSessions.Snapshot().Length == 0;
        WallpaperSystemPanel.Visibility = StaticWallpaperContext || undoPending || undoProblem ? Visibility.Visible : Visibility.Collapsed;
        WallpaperApply.IsEnabled = canApply && WallpaperList.SelectedItem is WallpaperEntry && WallpaperPreview?.Source is not null;
        WallpaperRestore.IsEnabled = canRestore;
        WallpaperManualRestore.IsEnabled = WallpaperRestore.IsEnabled && offerManualWallpaperRecovery;
        WallpaperManualRestore.Visibility = WallpaperManualRestore.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        WallpaperRemove.IsEnabled = !safeMode && !importInProgress && !undoPending && !undoProblem &&
            !batchPending && !batchBusy && !batchUnavailable && WallpaperList.SelectedItem is WallpaperEntry;
        UpdateWallpaperPlanControls();
        UpdateBatchControls();
        WallpaperSystemStatus.Text = undoProblem ? "Сохранённое состояние не читается. Применение и удаление копий заблокированы." :
            undoPending ? "Сохранена копия для возврата. Сначала верни прежние обои." :
            exactDisplay ? "Применение изменит только выбранный экран. Windows сохранит фон после закрытия NEXORA." :
            "Выбери локальный экран и PNG. Режим размещения Windows не изменится.";
    }

    private void ApplyWallpaper(object sender, RoutedEventArgs e)
    {
        if (!StaticWallpaperContext || !WallpaperApply.IsEnabled || WallpaperList.SelectedItem is not WallpaperEntry entry ||
            WallpaperTargetList.SelectedItem is not WallpaperTarget target ||
            !StaticWallpaperPolicy.AllowsTarget(target.Id, wallpaperActiveTargets.Select(t => t.Id))) return;
        var topology = wallpaperActiveTargets.ToArray();
        var wallpaperDesktop = StaticDesktop(topology);
        string message;
        try
        {
            if (wallpaperDesktop.Read(target.Id) is not { IsRestorable: true } expected)
            {
                WallpaperSystemStatus.Text = "Windows не предоставляет статичные обои, которые можно безопасно вернуть.";
                return;
            }
            if (MessageBox.Show(this, $"Установить «{entry.Title}» как фон Windows?\n{target.Label}\nСнимок прежнего фона останется доступен после закрытия NEXORA.",
                "Сменить обои Windows", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (!StaticWallpaperContext || !WallpaperApply.IsEnabled || wallpaperSessions.Snapshot().Length != 0 ||
                !topology.SequenceEqual(wallpaperActiveTargets) ||
                WallpaperTargetList.SelectedItem is not WallpaperTarget confirmed || confirmed != target ||
                WallpaperList.SelectedItem is not WallpaperEntry current || current != entry) return;
            using var heldImage = WallLibrary.PinVerified(entry);
            var outcome = new WallpaperTransaction(wallpaperDesktop, DesktopUndo).Apply(expected, heldImage.Name);
            message = outcome switch
            {
                WallpaperOperation.Applied => "Обои изменились. Прежние можно вернуть.",
                WallpaperOperation.NoChange => "Эти обои уже установлены.",
                WallpaperOperation.Stale => "Обои или экран изменились. Ничего не применено.",
                WallpaperOperation.Unsupported => "Этот режим Windows пока нельзя безопасно изменить.",
                _ => "Windows не подтвердила смену. Проверь фон; копия для возврата сохранена."
            };
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        {
            message = "Не удалось подтвердить смену обоев. Если доступен возврат, сохранилась резервная копия.";
            log.Write("wallpaper_apply_unconfirmed");
        }
        UpdateWallpaperActionButtons();
        WallpaperSystemStatus.Text = message;
    }

    private void RestoreWallpaper(object sender, RoutedEventArgs e)
    {
        if(sender!=WallpaperRestore||!StaticWallpaperContext||!WallpaperRestore.IsVisible||!WallpaperRestore.IsEnabled)return;
        var topology=wallpaperActiveTargets.ToArray();string message;
        try
        {
            var record=DesktopUndo.Read();
            bool Current()=>StaticWallpaperContext&&WallpaperRestore.IsEnabled&&wallpaperSessions.Snapshot().Length==0&&topology.SequenceEqual(wallpaperActiveTargets);
            if(record==null||!ConfirmReferenceOperation(StudioConsentKind.RestoreStaticWallpaper,WallpaperRestore,Current)||!Equals(record,DesktopUndo.Read()))return;
            var outcome = new WallpaperTransaction(StaticDesktop(topology), DesktopUndo).Restore();
            offerManualWallpaperRecovery = outcome == WallpaperOperation.ExternalChange;
            message = outcome switch
            {
                WallpaperOperation.Restored => "Прежние обои возвращены.",
                WallpaperOperation.ExternalChange or WallpaperOperation.Stale => "Фон изменили вне NEXORA; программа не будет его перезаписывать.",
                WallpaperOperation.Unsupported => "Экран или текущее состояние Windows не позволяет вернуть обои сейчас.",
                _ => "Windows не подтвердила возврат. Резервная копия сохранена."
            };
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        {
            message = "Не удалось вернуть обои. Если резервная копия осталась, она не изменялась.";
            log.Write("wallpaper_restore_unconfirmed");
        }
        UpdateWallpaperActionButtons();
        WallpaperSystemStatus.Text = message;
    }

    private void ManualRestoreWallpaper(object sender, RoutedEventArgs e)
    {
        if (!StaticWallpaperContext || !WallpaperManualRestore.IsEnabled) return;
        var topology = wallpaperActiveTargets.ToArray();
        var wallpaperDesktop = StaticDesktop(topology);
        string message;
        try
        {
            var record = DesktopUndo.Read();
            if (record is null || wallpaperDesktop.Read(record.DisplayId) is not { IsRestorable: true } current)
            {
                WallpaperSystemStatus.Text = "Не удалось подтвердить текущий фон на том же экране.";
                return;
            }
            if (MessageBox.Show(this, "Windows показывает другой фон. Заменить его сохранённым снимком NEXORA?",
                "Явное восстановление обоев", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (!StaticWallpaperContext || !WallpaperManualRestore.IsEnabled || wallpaperSessions.Snapshot().Length != 0 ||
                !topology.SequenceEqual(wallpaperActiveTargets)) return;
            var result = new WallpaperTransaction(wallpaperDesktop, DesktopUndo).RestoreAfterConfirmation(current);
            if (result == WallpaperOperation.Restored) offerManualWallpaperRecovery = false;
            message = result == WallpaperOperation.Restored ? "Снимок обоев восстановлен." :
                result == WallpaperOperation.Stale ? "Фон снова изменился; ничего не перезаписано." :
                "Windows не подтвердила восстановление. Снимок остаётся доступен.";
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        {
            message = "Не удалось восстановить снимок. Файл отката не удалён.";
            log.Write("wallpaper_manual_restore_unconfirmed");
        }
        UpdateWallpaperActionButtons();
        WallpaperSystemStatus.Text = message;
    }

    internal static BitmapImage DecodeWallpaper(WallpaperPng png, bool original = false,int maximumPreviewSide=1280)
    {
        using var buffer = new MemoryStream(png.Bytes, writable: false);
        var preview = new BitmapImage();
        preview.BeginInit();
        preview.StreamSource = buffer;
        preview.CacheOption = BitmapCacheOption.OnLoad;
        preview.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (!original)
        {
            if (png.Width >= png.Height) preview.DecodePixelWidth = Math.Min(maximumPreviewSide, png.Width);
            else preview.DecodePixelHeight = Math.Min(maximumPreviewSide, png.Height);
        }
        preview.EndInit();
        if (preview.PixelWidth < 1 || preview.PixelHeight < 1)
            throw new InvalidDataException("A PNG preview could not be decoded.");
        preview.Freeze();
        return preview;
    }

    private static bool IsWallpaperError(Exception ex) =>
        ex is InvalidDataException or IOException or UnauthorizedAccessException or FormatException or NotSupportedException or ArgumentException or
            InvalidOperationException or System.Runtime.InteropServices.COMException;

    private void SmokeWallpaper(string directory)
    {
        WallpaperNav.IsChecked = true;
        if (WallpaperPage.Visibility != Visibility.Visible || WallpaperImport.IsEnabled || WallpaperApply.IsEnabled ||
            WallpaperPlanAssign.IsEnabled || WallpaperPlanClear.IsEnabled || WallpaperApplyPlan.IsEnabled)
            throw new InvalidOperationException("The read-only wallpaper page did not initialize.");

        string fixture = Path.Combine(directory, "fixture-" + Guid.NewGuid().ToString("N") + ".png");
        string libraryPath = Path.Combine(directory, "wallpaper-smoke-" + Guid.NewGuid().ToString("N"));
        var library = new WallpaperLibrary(libraryPath);
        WallpaperEntry? added = null;
        try
        {
            byte[] pixels = [0xCF, 0x48, 0x73, 0xFF, 0x95, 0x5E, 0x49, 0xFF];
            var source = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, pixels, 8);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var file = File.Create(fixture)) encoder.Save(file);
            string broken = fixture + ".broken.png";
            try
            {
                File.WriteAllBytes(broken, [1, 2, 3]);
                bool limitRejected = false;
                try { _ = ImportPngs(library, Enumerable.Repeat(fixture, MaxPngsPerImport + 1).ToArray()); }
                catch (InvalidDataException) { limitRejected = true; }
                if (!limitRejected || library.List().Length != 0)
                    throw new InvalidOperationException("The oversized batch touched the library.");
                var result = ImportPngs(library, [fixture, broken, fixture]);
                added = result.Last;
                if (result.Added != 1 || result.Duplicates != 1 || result.Rejected != 1 || added is null || library.List().Length != 1)
                    throw new InvalidOperationException("Mixed import lost a valid selection or duplicated the PNG.");
            }
            finally { File.Delete(broken); }
            cachedWallpaperEntries = library.List();
            try
            {
                WallpaperSearch.Text = "несуществующее название";
                if (WallpaperList.Items.Count != 0 || !WallpaperClearSearch.IsEnabled || WallpaperSearchStatus.Text != "Совпадений нет.")
                    throw new InvalidOperationException("The wallpaper filter did not report zero matches.");
                WallpaperSearch.Text = added.Title.ToUpperInvariant();
                if (WallpaperList.Items.Count != 1 || WallpaperList.SelectedItem is not null || !WallpaperSearchStatus.Text.StartsWith("Найдено:", StringComparison.Ordinal))
                    throw new InvalidOperationException("The wallpaper filter did not match the title without applying it.");
                WallpaperSearch.Clear();
                if (!WallpaperNext.IsEnabled || !WallpaperPrevious.IsEnabled)
                    throw new InvalidOperationException("The visible preview could not be selected from the navigation buttons.");
                var oldLibrary = wallpaperLibrary;
                wallpaperLibrary = library;
                try
                {
                    WallpaperNext.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (!Equals(WallpaperList.SelectedItem, added) || WallpaperNext.IsEnabled ||
                        WallpaperPrevious.IsEnabled || WallpaperApply.IsEnabled)
                        throw new InvalidOperationException("Preview navigation did not select the only visible PNG read-only.");
                }
                finally
                {
                    WallpaperList.SelectedItem = null;
                    wallpaperLibrary = oldLibrary;
                }
                if (WallpaperList.Items.Count != 1 || WallpaperClearSearch.IsEnabled)
                    throw new InvalidOperationException("Clearing the filter did not restore the full list.");
            }
            finally
            {
                cachedWallpaperEntries = [];
                WallpaperSearch.Clear();
                RenderWallpaperSearch(null);
            }
            var preview = DecodeWallpaper(library.Read(added));
            if (preview.PixelWidth != 2 || preview.PixelHeight != 1 || !library.List().Any(e => e.FileName == added.FileName))
                throw new InvalidOperationException("The stored PNG preview did not round-trip.");
            WallpaperPreview.Source = preview;
            previewWidth = preview.PixelWidth;
            previewHeight = preview.PixelHeight;
            var portrait = new WallpaperTarget("fixture-portrait", 0, 0, 900, 1600, "Портретный экран для теста");
            WallpaperTargetList.ItemsSource = new[] { portrait };
            WallpaperTargetList.SelectedIndex = 0;
            WallpaperMode.SelectedIndex = 1;
            UpdateWallpaperFrame();
            if (WallpaperPreview.Stretch != Stretch.UniformToFill || WallpaperFrame.Width >= WallpaperFrame.Height)
                throw new InvalidOperationException("The selected target did not change the preview shape and fill mode.");
            // Exercise the real handlers in the installed, isolated WPF smoke. A
            // synthetic monitor and decoded PNG must not bypass the entry gate.
            wallpaperActiveTargets = [portrait];
            UpdateWallpaperActionButtons();
            if (WallpaperSystemPanel.Visibility == Visibility.Visible || WallpaperApply.IsEnabled ||
                WallpaperRestore.IsEnabled || WallpaperManualRestore.IsEnabled)
                throw new InvalidOperationException("Safe smoke enabled system wallpaper actions.");
            ApplyWallpaper(WallpaperApply, new RoutedEventArgs(Button.ClickEvent));
            RestoreWallpaper(WallpaperRestore, new RoutedEventArgs(Button.ClickEvent));
            ManualRestoreWallpaper(WallpaperManualRestore, new RoutedEventArgs(Button.ClickEvent));
            if (Directory.Exists(Path.Combine(store.DirectoryPath, "wallpaper-rollback")))
                throw new InvalidOperationException("Safe smoke touched system wallpaper recovery.");
            log.Write("static_wallpaper_entry_fails_closed");

            wallpaperActiveTargets = [portrait, new("fixture-landscape", -1920, 0, 1920, 1080, "Тестовый экран 2")];
            WallpaperTargetList.ItemsSource = new[] { new WallpaperTarget(SpanTargetId, -1920, 0, 2820, 1600, "Тестовый макет") };
            WallpaperTargetList.SelectedIndex = 0;
            UpdateWallpaperFrame();
            if (WallpaperSpanLines.Children.Count != 2 || WallpaperFrame.Width <= WallpaperFrame.Height || WallpaperApply.IsEnabled)
                throw new InvalidOperationException("The span preview did not draw both test screen boundaries.");
        }
        finally
        {
            if (added is not null) library.Remove(added);
            if (Directory.Exists(libraryPath)) Directory.Delete(libraryPath);
            File.Delete(fixture);
        }
    }
}
