using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

/// <summary>One query-only game observer for the entire opt-in desktop worker, independent
/// of Studio. All renderer decisions are dispatched on the creating STA; only process
/// queries and file notifications occur off-thread. No monitor, mutation, or history writes.</summary>
internal sealed class DesktopGameObserverV19 : IDisposable
{
    private readonly string root;
    private readonly GameLibraryStore profiles;
    private readonly Action<bool> setOwnGamingHold;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer timer;
    private readonly DesktopGameHoldV19 policy = new();
    private FileSystemWatcher? watcher;
    private bool started, reading, disposed, published;
    private int revision, reloadQueued, watcherFailed;
    private long? lastTick;
    internal bool IsObservingProfiles => !disposed && timer.IsEnabled;

    internal DesktopGameObserverV19(string profileRoot, Action<bool> setOwnGamingHold)
    {
        root = Path.GetFullPath(profileRoot);
        profiles = new(root);
        this.setOwnGamingHold = setOwnGamingHold ?? throw new ArgumentNullException(nameof(setOwnGamingHold));
        timer = new(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += Tick;
    }

    internal void Start()
    {
        dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (started) return;
        started = true;
        try
        {
            // Profile directory belongs to Studio. A missing or unreadable directory does
            // not justify creating a new one, recursively scanning, or watching a parent.
            WallpaperLibrary.RequireLocal(root);
            watcher = new(root, "gaming-library-v1.json") {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            watcher.Changed += OnChange;
            watcher.Created += OnChange;
            watcher.Deleted += OnChange;
            watcher.Renamed += OnChange;
            watcher.Error += OnWatchError;
            watcher.EnableRaisingEvents = true;
            Reload(); // Subscribe before reading to cover an atomic replacement during startup.
        }
        catch (Exception ex) when (Expected(ex)) { DisableWatcher(); }
    }

    private static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or
        JsonException or SecurityException or ArgumentException or NotSupportedException or Win32Exception or InvalidDataException;

    private void OnChange(object sender, FileSystemEventArgs e) => QueueReload();
    private void OnWatchError(object sender, ErrorEventArgs e)
    {
        Interlocked.Exchange(ref watcherFailed, 1);
        QueueReload();
    }

    private void QueueReload()
    {
        if (dispatcher.HasShutdownStarted || Interlocked.Exchange(ref reloadQueued, 1) != 0) return;
        dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
        {
            Interlocked.Exchange(ref reloadQueued, 0);
            if (disposed || watcher is null) return;
            if (Volatile.Read(ref watcherFailed) != 0) DisableWatcher();
            else Reload();
        }));
    }

    private void DisableWatcher()
    {
        watcher?.Dispose(); watcher = null;
        ApplyProfiles([]);
    }

    private void Reload()
    {
        try { ApplyProfiles(profiles.Load()?.Games ?? []); }
        catch (Exception ex) when (Expected(ex)) { ApplyProfiles([]); }
    }

    private void ApplyProfiles(GameProfile[] games)
    {
        if (!policy.Configure(games)) return; // History-only writes cannot invalidate evidence.
        ++revision;
        lastTick = null;
        Publish();
        if (policy.Armed.Count == 0) timer.Stop();
        else timer.Start(); // No process enumeration without an explicit automatic rule.
    }

    internal void SetManual(bool enabled)
    {
        dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        // Any in-flight automatic sample belongs to the old decision, even on manual off.
        ++revision; lastTick = null;
        policy.SetManual(enabled);
        Publish();
    }

    private void Publish()
    {
        if (published == policy.Active) return;
        setOwnGamingHold(policy.Active);
        published = policy.Active;
    }

    private async void Tick(object? sender, EventArgs e)
    {
        if (disposed || reading || policy.Armed.Count == 0) return;
        reading = true;
        int captured = revision;
        var watched = policy.Armed.ToArray();
        long tick = Stopwatch.GetTimestamp();
        try
        {
            GameProfileObservation[] samples;
            try
            {
                var batch = await Task.Run(() => GameProcessProbe.ReadBatch(watched,tick));
                if (disposed || captured != revision) return;
                samples = batch.Observations;
                GameProcessProbe.ValidateFreshness(samples, batch.Foreground,tick);
            }
            catch (Exception ex) when (Expected(ex) || ex is InvalidOperationException)
            {
                if (disposed || captured != revision) return;
                samples = watched.Select(p => new GameProfileObservation(p, GamePresence.Unknown, default)).ToArray();
            }
            bool consecutive = lastTick is long prior && Stopwatch.GetElapsedTime(prior,tick) <= TimeSpan.FromSeconds(9);
            lastTick = tick;
            policy.Observe(samples,consecutive);
            Publish();
        }
        finally { reading = false; }
    }

    public void Dispose()
    {
        dispatcher.VerifyAccess();
        if (disposed) return;
        disposed = true;
        watcher?.Dispose(); watcher = null;
        timer.Stop(); timer.Tick -= Tick;
        if (published) { setOwnGamingHold(false); published = false; }
    }
}
