using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private CancellationTokenSource? diskScan;

    private async void AnalyzeSelectedFolder(object sender, RoutedEventArgs e)
    {
        if (safeMode || gaming || diskScan != null || cacheCareBusy) return;
        var dialog = new OpenFolderDialog { Title = "Папка для анализа без изменений", DereferenceLinks = false };
        if (dialog.ShowDialog(this) != true || gaming || diskScan != null || cacheCareBusy) return;
        using var cancel = new CancellationTokenSource();
        diskScan = cancel;
        DiskScanStatus.Text = "Считаем размеры. Содержимое файлов не читается.";
        DiskLargestFolders.ItemsSource = DiskLargestFiles.ItemsSource = null;
        SetDiskScanControls();
        try
        {
            var report = await Task.Run(() => DiskUsageScan.Scan(dialog.FolderName, cancel.Token));
            cancel.Token.ThrowIfCancellationRequested();
            DiskScanStatus.Text = $"{report.Bytes:N0} байт · файлов: {report.Files:N0} · папок: {report.Folders:N0} · пропущено: {report.Skipped:N0}." +
                (report.Limited ? " Достигнут предел проверки, результат частичный." : "");
            DiskLargestFolders.ItemsSource = report.LargestFolders.Select(SizeRow).ToArray();
            DiskLargestFiles.ItemsSource = report.LargestFiles.Select(SizeRow).ToArray();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            DiskScanStatus.Text = "Анализ отменён. Файлы не изменены.";
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Security.SecurityException)
        {
            DiskScanStatus.Text = "Эту папку нельзя безопасно проверить.";
        }
        finally { diskScan = null; SetDiskScanControls(); }
    }

    private static string SizeRow(DiskUsageEntry item) => $"{item.Bytes:N0} байт · {item.RelativeName}";

    private void CancelDiskScanClick(object sender, RoutedEventArgs e) => CancelDiskScan();

    private void CancelDiskScan()
    {
        diskScan?.Cancel();
        SetDiskScanControls();
    }

    private void SetDiskScanControls()
    {
        if (DiskScanStart == null || DiskScanCancel == null) return;
        DiskScanStart.IsEnabled = !safeMode && !gaming && !cacheCareBusy && diskScan == null;
        DiskScanCancel.IsEnabled = diskScan is { IsCancellationRequested: false };
        CacheAnalysis.IsEnabled = !cacheCareBusy && !safeMode && !gaming && diskScan == null;
        if (DeepAudit != null && GameAudit != null)
            DeepAudit.IsEnabled = GameAudit.IsEnabled = CacheAnalysis.IsEnabled;
        if (diskScan != null)
        {
            PermitCache.IsChecked = false;
            PermitCache.IsEnabled = false;
        }
        else PermitCache.IsEnabled = CareFilesPane?.IsVisible==true && !desktopSessionLocked && !cacheCareBusy && !safeMode && !readOnly && !gaming && cachePlan is { Count: > 0 };
        RefreshCareRouteControls();
    }
}
