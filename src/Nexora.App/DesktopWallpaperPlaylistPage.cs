using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private bool CanSaveWorkerPlaylist=>MaySetWorkerWallpaper&&CanEditPlaylists&&PlaylistPanel.IsVisible&&
        SelectedPlaylist is { Keys.Length:>=2 and <=DesktopWallpaperPlaylist.MaxEntries } list&&PlaylistDraftIsSaved(list)&&
        PlaylistDisplayId.Length>0&&!playlistRuns.ContainsKey(PlaylistDisplayId)&&wallpaperSessions.Get(PlaylistDisplayId) is null&&
        list.Keys.All(key=>catalogItems.Any(item=>item.Key==key&&(item.Video!=null||item.Animation!=null)&&!Choice(key).Hidden));

    private void UpdateWorkerPlaylistControls()
    {
        if(WorkerPlaylistSave==null||WorkerPlaylistDisable==null||PlaylistName==null||PlaylistPanel==null)return;
        WorkerPlaylistSave.IsEnabled=CanSaveWorkerPlaylist;
        WorkerPlaylistDisable.IsEnabled=MaySetWorkerWallpaper&&PlaylistPanel.IsVisible;
    }

    private static DesktopWallpaperPlaylist WorkerPlaylistChoice(WallpaperPlaylist saved,IEnumerable<StudioItem> items,
        IReadOnlyDictionary<string,StudioChoice> options,string display,string token,int gifFps,bool accelerate,int videoFps)
    {
        if(saved.Keys is not {Length:>=2 and <=DesktopWallpaperPlaylist.MaxEntries})throw new InvalidDataException("Playlist size.");
        var entries=ImmutableArray.CreateBuilder<DesktopWallpaperSelection>(saved.Keys.Length);
        foreach(string key in saved.Keys)
        {
            var item=items.SingleOrDefault(x=>x.Key==key)??throw new InvalidDataException("Missing playlist item.");
            if(options.GetValueOrDefault(key)?.Hidden==true)throw new InvalidDataException("Hidden playlist item.");
            var choice=options.GetValueOrDefault(key+"|"+display)??new StudioChoice();
            entries.Add(WorkerWallpaperChoice(item,display,token,choice,gifFps,accelerate,videoFps));
        }
        var result=new DesktopWallpaperPlaylist(saved.Id,Guid.NewGuid().ToString("N"),saved.Seconds,saved.Shuffle,entries.MoveToImmutable());
        if(!result.Valid)throw new InvalidDataException("Invalid playlist snapshot.");
        return result;
    }

    private void ConfigureWorkerPlaylist(object sender,RoutedEventArgs e)
    {
        if(!CanSaveWorkerPlaylist||SelectedPlaylist is not {} selected)return;
        try
        {
            string display=PlaylistDisplayId;
            string? token=DesktopWorkerWallpaper.DisplayToken(display);
            if(token is null)throw new InvalidDataException("Monitor identity unavailable.");
            // Re-read the actual saved list and selected local catalog, not
            // an unsaved draft or stale gallery card. This is a fixed copy;
            // subsequent list edits do not silently reconfigure the worker.
            var saved=PlaylistStore.Load().Lists.SingleOrDefault(x=>x.Id==selected.Id);
            if(saved is null||saved.Name!=selected.Name||saved.Seconds!=selected.Seconds||saved.Shuffle!=selected.Shuffle||
                !saved.Keys.SequenceEqual(selected.Keys))throw new InvalidDataException("Playlist changed.");
            var snapshot=WorkerPlaylistChoice(saved,Catalog.List([],Projects.List()),Catalog.ReadChoices(),display,token,
                GifFps,UseGpuVideo.IsChecked==true,LimitVideo.IsChecked==true?30:60);
            if(!CanSaveWorkerPlaylist||DesktopWorkerWallpaper.DisplayToken(display)!=token||display!=PlaylistDisplayId)
                throw new InvalidDataException("Playlist authority changed.");
            new DesktopWallpaperSelectionStore(store.DirectoryPath).SavePlaylist(snapshot);
            WorkerPlaylistStatus.Text=TranslateStudio("Копия сохранена. Запусти рабочий стол или перечитай настройки в нативном трее. Это не запускает обои автоматически.");
        }
        catch(Exception ex)when(IsWallpaperError(ex)||ex is System.Text.Json.JsonException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {WorkerPlaylistStatus.Text=TranslateStudio("Не удалось сохранить копию. Проверь сохранённый список, файлы и монитор. Рабочий стол не изменён.");}
    }

    private void DisableWorkerPlaylist(object sender,RoutedEventArgs e)
    {
        if(!MaySetWorkerWallpaper||!PlaylistPanel.IsVisible)return;
        try
        {
            new DesktopWallpaperSelectionStore(store.DirectoryPath).Save(null);
            WorkerPlaylistStatus.Text=TranslateStudio("Фоновые обои отключены в настройках. Перечитай настройки или останови рабочий стол в нативном трее.");
        }
        catch(Exception ex)when(IsWallpaperError(ex)){WorkerPlaylistStatus.Text=TranslateStudio("Не удалось сохранить настройки.");}
    }
}
