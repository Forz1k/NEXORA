using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed record PlaylistDisplayOption(string Id, string Title);
    private sealed record PlaylistTile(string Key, string Title, int Order, string Kind,string IntervalLabel);
    private WallpaperPlaylistData playlists = WallpaperPlaylistData.Empty();
    private readonly List<string> playlistDraft = [];
    private bool playlistReadOnly, playlistLoaded, editingPlaylist, playlistDraftInitialized;
    private WallpaperPlaylistStore PlaylistStore => new(store.DirectoryPath);
    private string PlaylistDisplayId => (PlaylistDisplay?.SelectedItem as PlaylistDisplayOption)?.Id ?? "";
    private WallpaperPlaylist? SelectedPlaylist => PlaylistPicker?.SelectedItem as WallpaperPlaylist;
    private bool CanEditPlaylists => !safeMode && !readOnly && !playlistReadOnly;
    private bool CanEditSelectedPlaylist => CanEditPlaylists && !playlistRuns.Values.Any(x => x.Playlist.Id == SelectedPlaylist?.Id);

    private void OpenPlaylistPanel(object sender, RoutedEventArgs e)
    {
        PlaylistItems.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "Ground");
        PlaylistItems.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "Ink");
        PlaylistItems.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "Divider");
        if (!playlistLoaded && !safeMode)
        {
            playlistLoaded = true;
            try { playlists = PlaylistStore.Load(); }
            catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
            {
                playlistReadOnly = true;
                PlaylistStatus.Text = "Не удалось прочитать плейлисты. Исходный файл не изменён.";
            }
        }
        GalleryTab(sender, e);
        RefreshPlaylistDisplays();
        PlaylistMedia.ItemsSource = catalogItems.Where(x => !Choice(x.Key).Hidden)
            .OrderBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
        PlaylistMedia.SelectedItem = SelectedMedia;
        if (PlaylistMedia.SelectedIndex < 0 && PlaylistMedia.Items.Count > 0) PlaylistMedia.SelectedIndex = 0;
        RefreshPlaylistCollections();
        if (!playlistDraftInitialized)
            LoadPlaylistEditor(playlists.Displays.GetValueOrDefault(PlaylistDisplayId)?.PlaylistId);
        else
        {
            // Merely visiting the library or another Studio page is not a request to discard the draft.
            RenderPlaylistItems(PlaylistItems.SelectedIndex);
            RenderPlaylistControls();
        }
    }

    private void RefreshPlaylistCollections()
    {
        var names = WallpaperCollections.Names(catalogItems, choices);
        bool hasSelection = PlaylistCollection.SelectedItem is string;
        string? selected = hasSelection ? (string?)PlaylistCollection.SelectedItem : SelectedGalleryCollection;
        editingPlaylist = true;
        try
        {
            PlaylistCollection.ItemsSource = names;
            PlaylistCollection.SelectedItem = names.FirstOrDefault(name =>
                string.Equals(name, selected, StringComparison.OrdinalIgnoreCase)) ?? names.FirstOrDefault();
        }
        finally { editingPlaylist = false; }
        PlaylistCollectionStatus.Text = names.Length == 0
            ? TranslateStudio("В библиотеке пока нет коллекций с доступными обоями.") : "";
    }

    private void PlaylistCollectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (editingPlaylist || PlaylistCollectionStatus == null) return;
        PlaylistCollectionStatus.Text = "";
        RenderPlaylistControls();
    }

    private void AddPlaylistCollection(object sender, RoutedEventArgs e)
    {
        if (!CanEditSelectedPlaylist || preferencesLocked || PlaylistCollection.SelectedItem is not string collection) return;
        var batch = WallpaperPlaylistDraft.AddCollection(catalogItems, choices, collection, playlistDraft);
        int first = playlistDraft.Count;
        if (batch.Additions.Length != 0)
        {
            playlistDraft.AddRange(batch.Additions);
            RenderPlaylistItems(first);
        }
        RenderPlaylistControls();
        PlaylistCollectionStatus.Text = batch.Additions.Length ==
            0 ? TranslateStudio("Новых доступных обоев в коллекции нет.") :
            string.Format(TranslateStudio("Добавлено в черновик: {0}. Чтобы применить изменения, сохрани список."), batch.Additions.Length);
        if (batch.Remaining > 0)
            PlaylistCollectionStatus.Text += " " + string.Format(
                TranslateStudio("Не поместилось: {0}. Максимум в списке: {1}."), batch.Remaining, WallpaperPlaylistStore.MaxEntries);
    }

    private void RefreshPlaylistDisplays()
    {
        if (PlaylistDisplay == null || !playlistLoaded) return;
        string selected = PlaylistDisplayId.Length > 0 ? PlaylistDisplayId : ScreenName;
        var screens = Forms.Screen.AllScreens.OrderByDescending(x => x.Primary).ThenBy(x => x.Bounds.Left)
            .Select((s, i) => new PlaylistDisplayOption(s.DeviceName, $"Экран {i + 1} · {s.Bounds.Width}×{s.Bounds.Height}")).ToArray();
        editingPlaylist = true;
        PlaylistDisplay.ItemsSource = screens;
        PlaylistDisplay.SelectedItem = screens.FirstOrDefault(x => x.Id == selected) ?? screens.FirstOrDefault();
        editingPlaylist = false;
        RenderPlaylistControls();
    }

    private void LoadPlaylistEditor(string? id)
    {
        playlistDraftInitialized = true;
        editingPlaylist = true;
        PlaylistPicker.ItemsSource = playlists.Lists;
        PlaylistPicker.SelectedItem = playlists.Lists.FirstOrDefault(x => x.Id == id);
        var list = SelectedPlaylist;
        playlistDraft.Clear();
        if (list != null) playlistDraft.AddRange(list.Keys);
        PlaylistName.Text = list?.Name ?? "";
        PlaylistSeconds.Text = (list?.Seconds ?? 60).ToString(CultureInfo.InvariantCulture);
        PlaylistShuffle.IsChecked = list?.Shuffle ?? false;
        PlaylistCollectionStatus.Text = PlaylistCollection.Items.Count == 0
            ? TranslateStudio("В библиотеке пока нет коллекций с доступными обоями.") : "";
        RenderPlaylistItems(-1);
        editingPlaylist = false;
        RenderPlaylistControls();
    }

    private void RenderPlaylistItems(int selected)
    {
        var items = catalogItems.ToDictionary(x => x.Key, StringComparer.Ordinal);
        // A playlist has a real, uniform display interval; this is not a claim about clip duration.
        string interval=int.TryParse(PlaylistSeconds.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int seconds) &&
            seconds is >=WallpaperPlaylistStore.MinSeconds and <=WallpaperPlaylistStore.MaxSeconds
            ? TimeSpan.FromSeconds(seconds).ToString(seconds>=86400?@"d\.hh\:mm\:ss":seconds>=3600?@"h\:mm\:ss":@"m\:ss",CultureInfo.InvariantCulture) : "—";
        PlaylistItems.ItemsSource = playlistDraft.Select((key,index) =>
            new PlaylistTile(key, items.GetValueOrDefault(key)?.Title ?? TranslateStudio("Недоступные обои"), index+1, items.GetValueOrDefault(key)?.Kind ?? "—",interval)).ToArray();
        if (selected >= 0 && selected < playlistDraft.Count) PlaylistItems.SelectedIndex = selected;
    }

    private void PlaylistSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (editingPlaylist || PlaylistStatus == null || PlaylistName == null) return;
        if (sender == PlaylistPicker) LoadPlaylistEditor(SelectedPlaylist?.Id);
        else
        {
            if (sender == PlaylistDisplay && !playlistReadOnly && !playlistRuns.ContainsKey(PlaylistDisplayId))
                PlaylistStatus.Text = "На этом мониторе плейлист не запущен.";
            RenderPlaylistControls();
        }
    }

    private bool PlaylistDraftIsSaved(WallpaperPlaylist saved) =>
        saved.Name == PlaylistName.Text.Trim() && saved.Seconds.ToString(CultureInfo.InvariantCulture) == PlaylistSeconds.Text &&
        saved.Shuffle == (PlaylistShuffle.IsChecked == true) && saved.Keys.SequenceEqual(playlistDraft);

    private void PlaylistDraftChanged(object sender, RoutedEventArgs e)
    {
        if (!editingPlaylist){
            if(sender==PlaylistSeconds && PlaylistItems!=null)RenderPlaylistItems(PlaylistItems.SelectedIndex);
            RenderPlaylistControls();
        }
    }

    private void RenderPlaylistControls()
    {
        if (PlaylistStatus == null || PlaylistStart == null || PlaylistDisplay == null || PlaylistAddCollection == null) return;
        string display = PlaylistDisplayId;
        var run = playlistRuns.GetValueOrDefault(display);
        bool edit = CanEditSelectedPlaylist;
        foreach (var control in new Control[] { PlaylistName, PlaylistSeconds, PlaylistShuffle, PlaylistMedia,
            PlaylistAdd, PlaylistRemove, PlaylistUp, PlaylistDown, PlaylistSave })
            control.IsEnabled = edit;
        PlaylistCollection.IsEnabled = edit && !preferencesLocked && PlaylistCollection.Items.Count > 0;
        PlaylistAddCollection.IsEnabled = PlaylistCollection.IsEnabled &&
            PlaylistCollection.SelectedItem is string && playlistDraft.Count < WallpaperPlaylistStore.MaxEntries;
        PlaylistNew.IsEnabled = CanEditPlaylists;
        PlaylistPersistedDelete.IsEnabled = edit && SelectedPlaylist != null;
        PlaylistStart.IsEnabled = CanEditPlaylists && CanStartWallpaperOn(display) && run == null &&
            SelectedPlaylist is { Keys.Length: > 0 } saved && PlaylistDraftIsSaved(saved);
        PlaylistNext.IsEnabled = run is { Busy: false, Paused: false };
        PlaylistPause.IsEnabled = run is { Busy: false };
        PlaylistPause.Content = run?.Paused == true ? "Продолжить" : "Пауза";
        PlaylistStop.IsEnabled = run != null;
        UpdateWorkerPlaylistControls();
        if (run != null) PlaylistStatus.Text = run.Paused ? "Плейлист на ручной паузе." : run.Status;
        else if (playlistReadOnly) PlaylistStatus.Text = "Не удалось прочитать плейлисты. Исходный файл не изменён.";
    }

    private void NewPlaylist(object sender, RoutedEventArgs e)
    {
        if (CanEditPlaylists) { LoadPlaylistEditor(null); PlaylistName.Focus(); }
    }

    private void EditPlaylistItems(object sender, RoutedEventArgs e)
    {
        if (!CanEditSelectedPlaylist) return;
        int index = PlaylistItems.SelectedIndex;
        if (sender == PlaylistAdd && PlaylistMedia.SelectedItem is StudioItem item &&
            playlistDraft.Count < WallpaperPlaylistStore.MaxEntries && !playlistDraft.Contains(item.Key))
        {
            playlistDraft.Add(item.Key);
            index = playlistDraft.Count - 1;
        }
        else if (index >= 0 && index < playlistDraft.Count)
        {
            if (sender == PlaylistRemove)
            {
                playlistDraft.RemoveAt(index);
                index = Math.Min(index, playlistDraft.Count - 1);
            }
            int next = sender == PlaylistUp ? index - 1 : sender == PlaylistDown ? index + 1 : index;
            if (next != index && next >= 0 && next < playlistDraft.Count)
            {
                (playlistDraft[index], playlistDraft[next]) = (playlistDraft[next], playlistDraft[index]);
                index = next;
            }
        }
        RenderPlaylistItems(index);
        RenderPlaylistControls();
    }

    private void SavePlaylist(object sender, RoutedEventArgs e)
    {
        if (!CanEditSelectedPlaylist) return;
        string name = PlaylistName.Text.Trim();
        if (name.Length == 0 || !int.TryParse(PlaylistSeconds.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) ||
            seconds is < WallpaperPlaylistStore.MinSeconds or > WallpaperPlaylistStore.MaxSeconds)
        {
            PlaylistStatus.Text = "Укажи название и интервал от 10 до 86 400 секунд.";
            return;
        }
        var previous = SelectedPlaylist;
        string id = previous?.Id ?? Guid.NewGuid().ToString("N");
        var revised = new WallpaperPlaylist(id, name, seconds, PlaylistShuffle.IsChecked == true, playlistDraft.ToArray());
        var lists = previous == null ? playlists.Lists.Append(revised).ToArray() : playlists.Lists.Select(x => x.Id == id ? revised : x).ToArray();
        var bindings = new Dictionary<string, WallpaperPlaylistBinding>(playlists.Displays, StringComparer.Ordinal);
        foreach (var (display, binding) in bindings.ToArray())
            if (binding.PlaylistId == id && binding.LastKey != null && !revised.Keys.Contains(binding.LastKey))
                bindings[display] = binding with { LastKey = null };
        if (PlaylistDisplayId is { Length: > 0 } target && !playlistRuns.ContainsKey(target))
            if (bindings.GetValueOrDefault(target)?.PlaylistId != id) bindings[target] = new(id);
        if (!CommitPlaylists(new(lists, bindings))) return;
        LoadPlaylistEditor(id);
        PlaylistStatus.Text = "Плейлист сохранён. Запуск только по кнопке.";
    }

    private void DeletePlaylist(object sender, RoutedEventArgs e)
    {
        if (!CanEditSelectedPlaylist || SelectedPlaylist is not { } selected) return;
        var lists = playlists.Lists.Where(x => x.Id != selected.Id).ToArray();
        var bindings = playlists.Displays.Where(x => x.Value.PlaylistId != selected.Id).ToDictionary(StringComparer.Ordinal);
        if (CommitPlaylists(new(lists, bindings))) { LoadPlaylistEditor(null); PlaylistStatus.Text = "Список удалён. Обои остались в библиотеке."; }
    }

    private bool CommitPlaylists(WallpaperPlaylistData next)
    {
        if (!CanEditPlaylists) return false;
        try { PlaylistStore.Save(next); playlists = next; return true; }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        {
            PlaylistStatus.Text = "Не удалось сохранить плейлисты. Текущие настройки не изменены.";
            return false;
        }
    }

    private void RememberPlaylistPosition(string display, WallpaperPlaylistRun run)
    {
        if (run.Cursor == null || !CanEditPlaylists ||
            !playlists.Lists.Any(x => x.Id == run.Playlist.Id && x.Keys.Contains(run.Cursor))) return;
        var binding = new WallpaperPlaylistBinding(run.Playlist.Id, run.Cursor);
        if (binding == playlists.Displays.GetValueOrDefault(display)) return;
        var next = new Dictionary<string, WallpaperPlaylistBinding>(playlists.Displays, StringComparer.Ordinal) { [display] = binding };
        CommitPlaylists(playlists with { Displays = next });
    }

    private async void StartPlaylist(object sender, RoutedEventArgs e)
    {
        string display = PlaylistDisplayId;
        if (!CanEditPlaylists || playlistRuns.ContainsKey(display) || !CanStartWallpaperOn(display) ||
            SelectedPlaylist is not { Keys.Length: > 0 } list || !PlaylistDraftIsSaved(list)) return;
        if (FindWallpaperLayer(display).Parent == IntPtr.Zero)
        {
            PlaylistStatus.Text = "Нет свободного слоя. Подготовь слой Windows в библиотеке обоев.";
            return;
        }
        var previous = playlists.Displays.GetValueOrDefault(display);
        var binding = previous?.PlaylistId == list.Id ? previous : new WallpaperPlaylistBinding(list.Id);
        if (binding != previous && !CommitPlaylists(playlists with
            { Displays = new Dictionary<string, WallpaperPlaylistBinding>(playlists.Displays, StringComparer.Ordinal) { [display] = binding } })) return;
        var run = new WallpaperPlaylistRun(list, binding.LastKey);
        playlistRuns.Add(display, run);
        SyncOwnedPlaylistPolling();
        await AdvancePlaylist(display, run, first: true);
    }

    private async void NextPlaylist(object sender, RoutedEventArgs e)
    {
        string display = PlaylistDisplayId;
        if (playlistRuns.GetValueOrDefault(display) is { } run) await AdvancePlaylist(display, run);
    }

    private void TogglePlaylistPause(object sender, RoutedEventArgs e)
    {
        string display = PlaylistDisplayId;
        if (playlistRuns.GetValueOrDefault(display) is not { Busy: false } run) return;
        run.Paused = !run.Paused;
        run.Clock.Advance(Environment.TickCount64, PlaylistHeld(display, run));
        if (wallpaperSessions.Get(display) is { Playlist: var owner } current && owner == run)
            SetBackgroundPause(display, current, DesktopWallpaperHold(display, current));
        RenderPlaylistControls();
    }

    private void VerifyPlaylistEditorSmoke()
    {
        if (!safeMode || desktopAllowed) throw new InvalidOperationException("Playlist smoke must be isolated.");
        var previous = playlists;
        var list = new WallpaperPlaylist(Guid.NewGuid().ToString("N"), "Проверка", 60, true, ["missing"]);
        try
        {
            playlists = new([list], new());
            OpenPlaylistPanel(PlaylistTab, new RoutedEventArgs());
            LoadPlaylistEditor(list.Id);
            if (!PlaylistPanel.IsVisible || GalleryBody.IsVisible || WallpaperSessionBar.IsVisible ||
                PlaylistName.Text != list.Name || PlaylistSeconds.Text != "60" || PlaylistShuffle.IsChecked != true ||
                PlaylistItems.Items.Count != 1 || PlaylistStart.IsEnabled || PlaylistSave.IsEnabled || PlaylistAddCollection.IsEnabled)
                throw new InvalidOperationException("Playlist editor did not reflect the saved list or allowed unsafe actions.");
            PlaylistAddCollection.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (playlistDraft.Count != 1) throw new InvalidOperationException("Safe-mode draft changed through the collection action.");
            PlaylistStart.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (playlistRuns.Count != 0 || System.IO.File.Exists(System.IO.Path.Combine(store.DirectoryPath, "wallpaper-playlists-v1.json")))
                throw new InvalidOperationException("Read-only playlist smoke created a session or wrote configuration.");
            log.Write("wallpaper_playlist_panel_safe_mode_passed");
        }
        finally
        {
            playlists = previous;
            LoadPlaylistEditor(null);
            GalleryTab(AllMedia, new RoutedEventArgs());
        }
    }

    private void StopPlaylist(object sender, RoutedEventArgs e)
    {
        string display = PlaylistDisplayId;
        if (playlistRuns.GetValueOrDefault(display) is { } run) StopPlaylistRun(display, run, "Плейлист остановлен.");
        RenderPlaylistControls();
    }
}
