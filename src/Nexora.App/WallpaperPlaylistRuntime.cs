using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed class WallpaperPlaylistRun(WallpaperPlaylist playlist, string? cursor)
    {
        public WallpaperPlaylist Playlist { get; } = playlist;
        public WallpaperPlaylistOrder Order { get; } = new(playlist.Keys, playlist.Shuffle);
        public WallpaperPlaylistClock Clock { get; } = new(playlist.Seconds);
        public HashSet<string> Rejected { get; } = new(StringComparer.Ordinal);
        public string? Cursor = cursor;
        public bool Busy, Paused;
        public string Status = "Подготовка плейлиста…";
    }

    private readonly Dictionary<string, WallpaperPlaylistRun> playlistRuns = new(StringComparer.Ordinal);
    private readonly DispatcherTimer playlistTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };

    private bool IsPlaylistCurrent(string display, WallpaperPlaylistRun run) =>
        ReferenceEquals(playlistRuns.GetValueOrDefault(display), run);

    private bool PlaylistHeld(string display, WallpaperPlaylistRun run) =>
        run.Paused || gaming || desktopSessionLocked || wallpaperSessions.Get(display)?.UserPaused == true || FullScreenForeground(display);

    private void PollWallpaperPlaylists(object? sender, EventArgs e)
    {
        foreach (var (display, run) in playlistRuns.ToArray())
        {
            if (run.Busy) continue;
            if (wallpaperSessions.Get(display) is not { Visible: true } session || session.Playlist != run)
            {
                StopPlaylistRun(display, run, "Плейлист остановлен: слой рабочего стола больше недоступен.");
                continue;
            }
            if (run.Clock.Advance(Environment.TickCount64, PlaylistHeld(display, run)))
                _ = AdvancePlaylist(display, run);
        }
    }

    private async Task AdvancePlaylist(string display, WallpaperPlaylistRun run, bool first = false)
    {
        if (!IsPlaylistCurrent(display, run) || run.Busy) return;
        if (gaming || desktopSessionLocked || run.Paused || (!first && PlaylistHeld(display, run)))
        {
            run.Clock.Reset(Environment.TickCount64, true);
            return;
        }
        run.Busy = true;
        RenderPlaylistControls();
        try
        {
            foreach (string key in run.Order.Next(run.Cursor, run.Rejected, first))
            {
                if (!IsPlaylistCurrent(display, run)) return;
                if (gaming || desktopSessionLocked)
                {
                    StopPlaylistRun(display, run, "Плейлист остановлен во время подготовки.");
                    return;
                }
                var item = catalogItems.FirstOrDefault(x => x.Key == key && !Choice(x.Key).Hidden);
                if (item == null)
                {
                    run.Rejected.Add(key);
                    continue;
                }

                if (wallpaperSessions.Get(display) is { } previous)
                {
                    if (previous.Playlist != run)
                    {
                        StopPlaylistRun(display, run, "На мониторе уже запущены другие обои.");
                        return;
                    }
                    EndBackground(display, previous, "Переключаем обои плейлиста…");
                }
                var choice = Choice(item.Key + "|" + display);
                var fit = choice.Fit switch { 1 => Stretch.Uniform, 2 => Stretch.Fill, _ => Stretch.UniformToFill };
                var started = item.Video is { } video
                    ? await StartWallpaperVideo(video, item, display, fit, choice.Speed, run)
                    : await StartWallpaperPicture(item, display, fit, run);
                if (!IsPlaylistCurrent(display, run)) return;
                if (started == WallpaperStart.Interrupted)
                {
                    StopPlaylistRun(display, run, "Плейлист остановлен. Проверь монитор и слой Windows.");
                    return;
                }
                if (started == WallpaperStart.MediaRejected)
                {
                    run.Rejected.Add(key);
                    continue;
                }

                run.Cursor = key;
                run.Status = item.Title + (run.Rejected.Count != 0 ? $" · пропущено: {run.Rejected.Count}" : "");
                run.Clock.Reset(Environment.TickCount64, PlaylistHeld(display, run));
                return;
            }

            if (wallpaperSessions.Get(display)?.Playlist == run)
            {
                run.Status = "Других доступных обоев нет. Текущие оставлены.";
                run.Clock.Reset(Environment.TickCount64, PlaylistHeld(display, run));
            }
            else StopPlaylistRun(display, run, "Нет доступных файлов плейлиста.");
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Runtime.InteropServices.ExternalException)
        {
            StopPlaylistRun(display, run, "Не удалось продолжить плейлист.");
            log.Write("wallpaper_playlist_transition_failed");
        }
        finally
        {
            run.Busy = false;
            RenderPlaylistControls();
            RefreshWallpaperSessionControls();
        }
    }

    private void StopPlaylistRun(string display, WallpaperPlaylistRun run, string message, bool closing = false)
    {
        if (!IsPlaylistCurrent(display, run)) return;
        playlistRuns.Remove(display);
        if (playlistRuns.Count == 0) playlistTimer.Stop();
        if (wallpaperSessions.Get(display) is { } session && session.Playlist == run)
            EndBackground(display, session, message, closing);
        RememberPlaylistPosition(display, run);
        if (!closing) { RenderPlaylistControls(); RefreshWallpaperSessionControls(); }
        if (!closing && display == PlaylistDisplayId) PlaylistStatus.Text = message;
    }

    private void StopAllPlaylists()
    {
        foreach (var (display, run) in playlistRuns.ToArray())
            StopPlaylistRun(display, run, "", closing: true);
        playlistTimer.Stop();
    }
}
