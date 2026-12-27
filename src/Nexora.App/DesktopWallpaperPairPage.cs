using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Nexora.Core;
using Forms=System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    private CancellationTokenSource? pairSave;
    private bool pairPageClosed;
    private bool MaySetWorkerPair=>MaySetWorkerWallpaper&&desktopNotificationsActive&&
        WindowState!=WindowState.Minimized&&WallpaperPage.IsVisible&&!pairPageClosed;
    private void InitializeWorkerPairControls()
    {
        StateChanged+=(_,_)=>UpdateWorkerPairControls();
        IsVisibleChanged+=(_,_)=>UpdateWorkerPairControls();
        WallpaperPage.IsVisibleChanged+=(_,_)=>{UpdateWorkerPairControls();if(WallpaperPage.IsVisible)ShowSavedWorkerPair();};
        Closed+=(_,_)=>{pairPageClosed=true;pairSave?.Cancel();};
    }
    private void UpdateWorkerPairControls()
    {
        if(WorkerWallpaperAddSecond==null)return;
        if(!MaySetWorkerPair)pairSave?.Cancel();
        WorkerWallpaperAddSecond.IsEnabled=MaySetWorkerPair&&pairSave==null&&
            SelectedMedia is {} item&&(item.Video!=null||item.Animation!=null)&&ScreenName.Length>0;
    }
    private void ShowSavedWorkerPair()
    {
        if(!MaySetWorkerPair)return;
        try
        {
            if(new DesktopWallpaperSelectionStore(store.DirectoryPath).LoadConfiguration().Pair is {} pair)
                WorkerWallpaperInfo.Text=PairSavedText(pair);
        }
        catch(Exception ex)when(DesktopWorkerWallpaper.Expected(ex)){}
    }
    private string PairSavedText(DesktopWallpaperPair pair)=>TranslateStudio("Два монитора сохранены. Запусти рабочий стол или перечитай настройки в нативном трее. Это не подтверждает воспроизведение.")+
        "\n"+string.Join(" · ",pair.Entries.Select(x=>x.Display+" ("+(x.SourceKind==DesktopWallpaperSource.Mp4?"MP4":"GIF")+")"));
    private static DesktopWallpaperPair MakeWorkerPair(DesktopWallpaperSelection first,DesktopWallpaperSelection second)
    {
        var pair=new DesktopWallpaperPair(Guid.NewGuid().ToString("N"),[first,second]);
        if(!pair.Valid)throw new InvalidDataException("Pair needs distinct bound targets and at most one MP4 at 30 fps.");
        return pair;
    }
    private static bool PairMonitorsCurrent(DesktopWallpaperPair pair)
    {
        if(!pair.Valid)return false;
        var screens=Forms.Screen.AllScreens;
        var a=screens.SingleOrDefault(x=>x.DeviceName==pair.Entries[0].Display);
        var b=screens.SingleOrDefault(x=>x.DeviceName==pair.Entries[1].Display);
        return a is not null&&b is not null&&a.Bounds.Width>0&&a.Bounds.Height>0&&b.Bounds.Width>0&&b.Bounds.Height>0&&
            !a.Bounds.IntersectsWith(b.Bounds)&&pair.Entries.All(x=>DesktopWorkerWallpaper.DisplayToken(x.Display)==x.TargetToken);
    }
    private DesktopWallpaperSelection CurrentPairChoice(StudioItem item,string display,string token)=>
        WorkerWallpaperChoice(item,display,token,Choice(FitKey(item)),Math.Min(30,GifFps),
            UseGpuVideo.IsChecked==true,LimitVideo.IsChecked==true?30:60);

    private async void ConfigureWorkerWallpaperPair(object sender,RoutedEventArgs e)
    {
        if(!MaySetWorkerPair||pairSave!=null||SelectedMedia is not {} item||(item.Video==null&&item.Animation==null))return;
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        pairSave=limit;UpdateWorkerPairControls();
        try
        {
            var config=new DesktopWallpaperSelectionStore(store.DirectoryPath);
            var saved=config.LoadConfiguration();
            if(saved.Selection is not {} first)
            {WorkerWallpaperInfo.Text=TranslateStudio("Сначала сохрани один монитор. Затем выбери другой экран.");return;}
            string display=ScreenName;string? token=DesktopWorkerWallpaper.DisplayToken(display);
            if(token is null)throw new InvalidDataException("Unverified monitor.");
            var second=CurrentPairChoice(item,display,token);
            var pair=MakeWorkerPair(first,second);
            if(!PairMonitorsCurrent(pair))throw new InvalidDataException("Monitor configuration changed.");
            int version=mediaVersion;
            WorkerWallpaperInfo.Text=TranslateStudio("Проверяем оба локальных файла и мониторы…");
            // Read only: verify source SHA, strict same-handle local identity
            // and paired GIF/MP4 budget. No decoder or desktop action.
            foreach(var choice in pair.Entries)
            {
                var lease=await DesktopWorkerMedia.OpenAsync(store.DirectoryPath,config,choice,false,limit.Token,pair:true);
                try{lease.File.Dispose();}finally{lease.Pins.Dispose();}
            }
            limit.Token.ThrowIfCancellationRequested();
            var latest=config.LoadConfiguration();
            if(!MaySetWorkerPair||pairSave!=limit||mediaVersion!=version||ScreenName!=display||SelectedMedia!=item||
                CurrentPairChoice(item,display,token)!=second||!PairMonitorsCurrent(pair))throw new InvalidOperationException("Pair selection changed.");
            if(latest.Identity!=saved.Identity||latest.Selection!=first)
                throw new DesktopWallpaperSelectionConflictException("The saved first wallpaper selection changed.");
            config.SavePair(pair,saved);
            WorkerWallpaperInfo.Text=PairSavedText(pair);
        }
        catch(OperationCanceledException)
        {if(MaySetWorkerPair)WorkerWallpaperInfo.Text=TranslateStudio("Проверка отменена. Сохранённые обои не изменены.");}
        catch(DesktopWallpaperSelectionConflictException)
        {if(MaySetWorkerPair)WorkerWallpaperInfo.Text=TranslateStudio("Сохранённый первый монитор изменился или занят. Пара не сохранена; повтори выбор.");}
        catch(Exception ex)when(DesktopWorkerWallpaper.Expected(ex))
        {if(MaySetWorkerPair)WorkerWallpaperInfo.Text=TranslateStudio("Пара не сохранена. Нужны разные мониторы, GIF+GIF или MP4 до 1080p/30 + GIF; каждый GIF до 48 МБ декодированных кадров, вывод до 30 кадров/с.");}
        finally{if(pairSave==limit)pairSave=null;UpdateWorkerPairControls();}
    }
}
