using System;
using System.Threading.Tasks;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private bool cacheCareBusy;

    private void SetCacheCareBusy(bool busy)
    {
        cacheCareBusy = busy;
        PermitCache.IsEnabled = !busy && !safeMode && !readOnly && !gaming;
        CacheAnalysis.IsEnabled = !busy && !safeMode;
    }

    private async void QuickCleanClick(object sender, RoutedEventArgs e)
    {
        if (cacheCareBusy || safeMode || readOnly || gaming || PermitCache.IsChecked != true || !PermitCache.IsEnabled)
            return;
        PermitCache.IsChecked = false; // Permission applies to this run only.
        SetCacheCareBusy(true);
        CareReport.Text = TranslateStudio("Проверяем кэш перед очисткой…");
        try
        {
            string profile = store.DirectoryPath;
            var report = await Task.Run(() => new PreviewCleanup(profile).Run(default));
            CareReport.Text = string.Format(TranslateStudio("Удалено копий: {0}. Пропущено: {1}. Размер файлов: {2:N0} байт."),
                report.Removed, report.Skipped, report.LogicalBytes);
            log.Write("preview_cache_clean_completed");
        }
        catch (Exception ex) when (IsWallpaperError(ex))
        {
            CareReport.Text = TranslateStudio("Не удалось проверить кэш.");
            log.Write("preview_cache_clean_failed");
        }
        finally { SetCacheCareBusy(false); }
    }

    private async void AnalyzeCache(object sender, RoutedEventArgs e)
    {
        if (cacheCareBusy || safeMode) return;
        SetCacheCareBusy(true);
        CareReport.Text = TranslateStudio("Оцениваем размер кэша…");
        try
        {
            string profile = store.DirectoryPath;
            var result = await Task.Run(() => SystemCare.AnalyzePreviewCache(profile, default));
            CareReport.Text = string.Format(TranslateStudio("Старые копии: {0}, {1:N0} байт. Пропущено: {2}. Ничего не удалено."),
                result.Candidates, result.LogicalBytes, result.Skipped) +
                (result.Truncated ? " " + TranslateStudio("Проверены первые 512 файлов.") : "") + " " +
                TranslateStudio("Файлов, допустимых к удалению, может быть меньше.");
        }
        catch (Exception ex) when (IsWallpaperError(ex)) { CareReport.Text = TranslateStudio("Кэш недоступен."); }
        finally { SetCacheCareBusy(false); }
    }
}
