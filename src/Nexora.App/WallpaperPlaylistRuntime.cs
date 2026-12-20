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
    private long ownedPlaylistGameEpoch;

    private bool IsPlaylistCurrent(string display, WallpaperPlaylistRun run) =>
        ReferenceEquals(playlistRuns.GetValueOrDefault(display), run);

    private bool PlaylistHeld(string display, WallpaperPlaylistRun run) =>
        run.Paused || gaming || desktopSessionLocked || wallpaperSessions.Get(display)?.UserPaused == true || FullScreenForeground(display);

    private void SyncOwnedPlaylistPolling()
    {
        if (gaming || playlistRuns.Count == 0) playlistTimer.Stop();
        else playlistTimer.Start();
    }

    private bool WallpaperStartCrossedGameBoundary(long startEpoch) => gaming || startEpoch != ownedPlaylistGameEpoch;

    private void ApplyGameOwnedPlaylistHold()
    {
        // Any in-flight source check that crossed this boundary must discard its old result.
        ownedPlaylistGameEpoch++;
        long now = Environment.TickCount64;
        foreach (var (display,run) in playlistRuns)
            run.Clock.RebaseSuspension(now,PlaylistHeld(display,run));
        SyncOwnedPlaylistPolling();
    }

    private void ParkPlaylistPreparation(string display,WallpaperPlaylistRun run)
    {
        if (wallpaperSessions.Get(display) is { Visible:true } current && current.Playlist == run)
        {
            // Keep the existing desktop surface and cursor. A later fresh tick may reconsider
            // the next source, but nothing is installed or auto-restarted here.
            run.Clock.ParkTransition(Environment.TickCount64,PlaylistHeld(display,run));
        }
        else StopPlaylistRun(display,run,"Плейлист остановлен во время подготовки.");
    }

    private void PollWallpaperPlaylists(object? sender, EventArgs e)
    {
        // A dispatcher callback enqueued immediately before Stop must not advance content.
        if (gaming) return;
        foreach (var (display, run) in playlistRuns.ToArray())
        {
            if (run.Busy) continue;
            if (wallpaperSessions.Get(display) is not { Visible: true } session || session.Playlist != run)
            {
                StopPlaylistRun(display, run, "Плейлист остановлен: слой рабочего стола больше недоступен.");
                continue;
            }
            if (run.Clock.Advance(Environment.TickCount64, PlaylistHeld(display, run)))
                _ = AdvancePlaylist(display, run, automatic: true);
        }
    }

    private async Task AdvancePlaylist(string display, WallpaperPlaylistRun run, bool first = false, bool automatic = false)
    {
        if (!IsPlaylistCurrent(display, run) || run.Busy) return;
        if (gaming || desktopSessionLocked || run.Paused || (!first && PlaylistHeld(display, run)))
        {
            if (automatic) run.Clock.Reset(Environment.TickCount64, true);
            if (!automatic && display == PlaylistDisplayId)
                PlaylistStatus.Text = "Переключение приостановлено. Сними паузу или выйди из полноэкранного режима.";
            return;
        }
        run.Busy = true;
        long gameEpoch = ownedPlaylistGameEpoch;
        string? priorKey = wallpaperSessions.Get(display)?.Playlist == run ? run.Cursor : null;
        RenderPlaylistControls();
        try
        {
            foreach (string key in run.Order.Next(run.Cursor, run.Rejected, first))
            {
                if (!IsPlaylistCurrent(display, run)) return;
                if (gaming || desktopSessionLocked)
                {
                    ParkPlaylistPreparation(display,run);
                    return;
                }
                var item = catalogItems.FirstOrDefault(x => x.Key == key && !Choice(x.Key).Hidden);
                if (item == null)
                {
                    run.Rejected.Add(key);
                    continue;
                }

                // Validate the next source before removing a healthy running wallpaper.
                bool sourceReady = await CanPreparePlaylistSource(item, display);
                if (!IsPlaylistCurrent(display, run)) return;
                if (WallpaperStartCrossedGameBoundary(gameEpoch) || desktopSessionLocked || (!first && PlaylistHeld(display, run)))
                {
                    ParkPlaylistPreparation(display,run);
                    return;
                }
                if (!sourceReady)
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
                var started = await StartPlaylistSource(item, display, run);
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

            if (wallpaperSessions.Get(display) == null && priorKey != null &&
                catalogItems.FirstOrDefault(x => x.Key == priorKey && !Choice(x.Key).Hidden) is { } prior &&
                !PlaylistHeld(display, run))
            {
                // A codec can still reject a structurally valid stream. Try the
                // previous item once, without retrying the bad item or taking other monitors.
                await StartPlaylistSource(prior, display, run);
                if (!IsPlaylistCurrent(display, run)) return;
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

    private Task<bool> CanPreparePlaylistSource(StudioItem item, string display)
    {
        var limits = SelectedWallpaperLimits(item, display);
        var library = WallLibrary;
        return Task.Run(() =>
        {
            try
            {
                if (item.Video is { } video)
                {
                    using var file = WallpaperProjects.OpenLocalVideo(video.Path);
                    return limits.AllowsVideo(Mp4PreviewProbe.Inspect(file));
                }
                if (item.Animation != null) { _ = StudioLibrary.ReadAnimation(item.Animation); return true; }
                if (item.Picture != null) { _ = library.Read(item.Picture); return true; }
                return false;
            }
            catch (Exception ex) when (IsWallpaperError(ex)) { return false; }
        });
    }

    private Task<WallpaperStart> StartPlaylistSource(StudioItem item, string display, WallpaperPlaylistRun run)
    {
        var choice = Choice(item.Key + "|" + display);
        var fit = choice.Fit switch { 1 => Stretch.Uniform, 2 => Stretch.Fill, _ => Stretch.UniformToFill };
        return item.Video is { } video ? StartWallpaperVideo(video, item, display, fit, choice.Speed, run) :
            StartWallpaperPicture(item, display, fit, run);
    }

    private void StopPlaylistRun(string display, WallpaperPlaylistRun run, string message, bool closing = false)
    {
        if (!IsPlaylistCurrent(display, run)) return;
        playlistRuns.Remove(display);
        SyncOwnedPlaylistPolling();
        if (wallpaperSessions.Get(display) is { } session && session.Playlist == run)
            EndBackground(display, session, message, closing);
        RememberPlaylistPosition(display, run);
        if (!closing) { RenderPlaylistControls(); RefreshWallpaperSessionControls(); }
        if (!closing && display == PlaylistDisplayId) PlaylistStatus.Text = message;
    }

    // Hosted isolated Studio verification; it touches no media, Explorer or Windows settings.
    private void VerifyGameOwnedPlaylistPollingSmoke()
    {
        if (desktopAllowed || gaming || playlistRuns.Count != 0 || playlistTimer.IsEnabled)
            throw new InvalidOperationException("The scheduler fixture requires an isolated, idle Studio.");
        const string display = "qa-owned-playlist";
        var run = new WallpaperPlaylistRun(new("qa","QA",10,false,["fixture"]),null) { Paused=true };
        try
        {
            playlistRuns.Add(display,run);
            SyncOwnedPlaylistPolling();
            if (!playlistTimer.IsEnabled) throw new InvalidOperationException("Owned playlist polling did not start.");
            long previousStart = ownedPlaylistGameEpoch;
            if (WallpaperStartCrossedGameBoundary(previousStart))
                throw new InvalidOperationException("The scheduler fixture started with stale wallpaper authority.");
            gaming = true;
            ApplyGameOwnedPlaylistHold();
            // The interval is parked and even a queued tick must not remove this synthetic run.
            PollWallpaperPlaylists(null,EventArgs.Empty);
            if (playlistTimer.IsEnabled || !IsPlaylistCurrent(display,run))
                throw new InvalidOperationException("Gaming did not park owned playlist polling.");
            gaming = false;
            ApplyGameOwnedPlaylistHold();
            if (!playlistTimer.IsEnabled || !run.Paused)
                throw new InvalidOperationException("Resuming the scheduler lost the manual hold.");
            if (!WallpaperStartCrossedGameBoundary(previousStart) ||
                WallpaperStartCrossedGameBoundary(ownedPlaylistGameEpoch))
                throw new InvalidOperationException("A media request crossed a complete game round trip unnoticed.");
            playlistRuns.Remove(display);
            ApplyGameOwnedPlaylistHold();
            if (playlistTimer.IsEnabled) throw new InvalidOperationException("An empty scheduler reactivated.");
            log.Write("gaming_owned_playlist_polling_smoke_pass");
        }
        finally
        {
            gaming = false;
            playlistRuns.Remove(display);
            playlistTimer.Stop();
        }
    }

    private void StopAllPlaylists()
    {
        foreach (var (display, run) in playlistRuns.ToArray())
            StopPlaylistRun(display, run, "", closing: true);
        playlistTimer.Stop();
    }
}
