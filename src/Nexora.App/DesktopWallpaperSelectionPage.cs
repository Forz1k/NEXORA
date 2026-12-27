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
        WorkerWallpaperSave.IsEnabled = MaySetWorkerWallpaper && SelectedMedia is {} item &&
            (item.Video != null || item.Animation != null) && ScreenName.Length > 0;
        WorkerWallpaperDisable.IsEnabled = MaySetWorkerWallpaper;
        UpdateWorkerPlaylistControls();UpdateWorkerPairControls();
        if (!WorkerWallpaperPackaged) WorkerWallpaperInfo.Text = "Для независимого воспроизведения нужен проверенный комплект с Native Host.";
    }

    private void ConfigureWorkerWallpaper(object sender, RoutedEventArgs e)
    {
        if (!MaySetWorkerWallpaper || SelectedMedia is not {} item || (item.Video is null && item.Animation is null)) return;
        try
        {
            var token = DesktopWorkerWallpaper.DisplayToken(ScreenName);
            if (token is null) { WorkerWallpaperInfo.Text = "Не удалось подтвердить выбранный монитор."; return; }
            var choice = Choice(FitKey(item));
            var selection=WorkerWallpaperChoice(item,ScreenName,token,choice,GifFps,
                UseGpuVideo.IsChecked==true,LimitVideo.IsChecked==true?30:60);
            new DesktopWallpaperSelectionStore(store.DirectoryPath).Save(selection);
            WorkerWallpaperInfo.Text = "Сохранено. В нативном трее выбери «Запустить рабочий стол» или «Перечитать настройки рабочего стола».";
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Runtime.InteropServices.ExternalException)
        { WorkerWallpaperInfo.Text = "Не удалось сохранить выбор. Рабочий стол не изменён."; }
    }

    private static DesktopWallpaperSelection WorkerWallpaperChoice(StudioItem item,string display,string token,StudioChoice choice,
        int gifFps,bool accelerate,int videoFps)
    {
        if((item.Animation is null)==(item.Video is null))throw new InvalidDataException("Expected one imported animated format.");
        bool gif=item.Animation!=null;
        // Gallery GIF key is the imported immutable filename. The worker
        // independently resolves the unique managed SHA and verifies bytes.
        string hash=gif ? item.Key.Length>=75 && item.Key.StartsWith("gif-",StringComparison.Ordinal) &&
            item.Key.EndsWith(".gif",StringComparison.Ordinal) && item.Key[^70..^68]=="--"
            ? item.Key[^68..^4] : "" : Path.GetFileName(Path.GetDirectoryName(item.Video!.Path)) ?? "";
        var selected=new DesktopWallpaperSelection(display,token,hash,!gif&&accelerate,gif?gifFps:videoFps,
            choice.Fit,choice.Speed,choice.Quality,choice.CustomSize,choice.CustomRate,
            gif?DesktopWallpaperSource.Gif:DesktopWallpaperSource.Mp4);
        if(!selected.Valid)throw new InvalidDataException("Invalid imported wallpaper choice.");
        return selected;
    }

    private void DisableWorkerWallpaper(object sender, RoutedEventArgs e)
    {
        if (!MaySetWorkerWallpaper) return;
        try
        {
            new DesktopWallpaperSelectionStore(store.DirectoryPath).Save(null);
            WorkerWallpaperInfo.Text = "Фоновые обои отключены в настройках. В трее перечитай настройки или останови рабочий стол.";
        }
        catch (Exception ex) when (IsWallpaperError(ex)) { WorkerWallpaperInfo.Text = "Не удалось сохранить настройки."; }
    }
}
