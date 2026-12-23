using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private static readonly bool WorkerWallpaperPackaged = typeof(MainWindow).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Any(m => m.Key == "NexoraPortableRuntimeSha256" && m.Value is { Length: 64 } hash && hash.All(char.IsAsciiHexDigit));

    private bool MaySetWorkerWallpaper => WorkerWallpaperPackaged && NamedRuntimePilot.IsPackaged && desktopAllowed && !safeMode &&
        !readOnly && !preferencesLocked && !desktopSessionLocked && !gaming && IsVisible;

    private void UpdateWorkerWallpaperControls()
    {
        if (WorkerWallpaperSave == null || WorkerWallpaperDisable == null) return;
        WorkerWallpaperSave.IsEnabled = MaySetWorkerWallpaper && SelectedMedia?.Video != null && ScreenName.Length > 0;
        WorkerWallpaperDisable.IsEnabled = MaySetWorkerWallpaper;
        if (!WorkerWallpaperPackaged) WorkerWallpaperInfo.Text = "Для независимого воспроизведения нужен проверенный комплект с Native Host.";
    }

    private void ConfigureWorkerWallpaper(object sender, RoutedEventArgs e)
    {
        if (!MaySetWorkerWallpaper || SelectedMedia is not { Video: { } video } item) return;
        try
        {
            var token = DesktopWorkerWallpaper.DisplayToken(ScreenName);
            if (token is null) { WorkerWallpaperInfo.Text = "Не удалось подтвердить выбранный монитор."; return; }
            var choice = Choice(FitKey(item));
            var selection = new DesktopWallpaperSelection(ScreenName, token, Path.GetFileName(Path.GetDirectoryName(video.Path)) ?? "",
                UseGpuVideo.IsChecked == true, LimitVideo.IsChecked == true ? 30 : 60, choice.Fit, choice.Speed,
                choice.Quality, choice.CustomSize, choice.CustomRate);
            new DesktopWallpaperSelectionStore(store.DirectoryPath).Save(selection);
            WorkerWallpaperInfo.Text = "Сохранено. В нативном трее выбери «Запустить рабочий стол» или «Перечитать настройки рабочего стола».";
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Runtime.InteropServices.ExternalException)
        { WorkerWallpaperInfo.Text = "Не удалось сохранить выбор. Рабочий стол не изменён."; }
    }

    private void DisableWorkerWallpaper(object sender, RoutedEventArgs e)
    {
        if (!MaySetWorkerWallpaper) return;
        try
        {
            new DesktopWallpaperSelectionStore(store.DirectoryPath).Save(null);
            WorkerWallpaperInfo.Text = "Фоновое видео отключено в настройках. В трее перечитай настройки или останови рабочий стол.";
        }
        catch (Exception ex) when (IsWallpaperError(ex)) { WorkerWallpaperInfo.Text = "Не удалось сохранить настройки."; }
    }
}
