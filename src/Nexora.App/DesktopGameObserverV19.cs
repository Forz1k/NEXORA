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
/// queries and file notifications occur off-thread. No telemetry collector or settings mutation. Delegated metadata is only an outbox receipt.</summary>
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
    private readonly Func<bool>? hasVerifiedParent;
    private readonly WorkerHubSessions hub=new();
    private GameProfile[] delegated=[];
    private WorkerHubReceipt[] waiting=[];
    private IDisposable? producer;
    private bool suspended,locked;
    internal bool IsObservingProfiles => !disposed && timer.IsEnabled;

    internal DesktopGameObserverV19(string profileRoot, Action<bool> setOwnGamingHold,Func<bool>? hasVerifiedParent=null)
    {
        root = Path.GetFullPath(profileRoot);
        profiles = new(root);this.hasVerifiedParent=hasVerifiedParent;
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
        var next=hasVerifiedParent?.Invoke()==true?games.Where(GameLibraryStore.WorkerProfile).ToArray():[];
        bool changed=policy.Configure(games);
        if (!changed && next.SequenceEqual(delegated)) return;
        delegated=next;hub.Retain(next);var grants=next.Select(p=>p.WorkerGrant).ToHashSet();
        waiting=waiting.Where(x=>grants.Contains(x.Grant)).ToArray();
        if(next.Length==0){producer?.Dispose();producer=null;}
        if(next.Length!=0 && producer==null)try{producer=profiles.OpenWorkerProducer();}catch(Exception e)when(Expected(e)){delegated=[];hub.Retain([]);} // History-only writes cannot invalidate evidence.
        ++revision;
        lastTick = null;
        Publish();
        if (policy.Armed.Count == 0 && delegated.Length==0) timer.Stop();
        else timer.Start(); // No enumeration without an explicit auto or delegated record profile.
    }

    internal void SetSensitiveState(bool? isLocked=null,bool? isSuspended=null)
    {
        if(isLocked is {} a)locked=a;if(isSuspended is {} b)suspended=b;
        ++revision;lastTick=null;if(locked||suspended)hub.Retain([]);
    }
    private bool WorkerScope()=>!disposed&&producer!=null&&!locked&&!suspended&&hasVerifiedParent?.Invoke()==true&&DesktopWorkerWallpaper.InputDesktopIsDefault();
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
        if(disposed||reading||(policy.Armed.Count==0&&delegated.Length==0))return;
        reading = true;
        int captured = revision;
        bool background=WorkerScope();
        if(!background)hub.Retain([]);
        var watched=policy.Armed.Concat(background?delegated:[]).DistinctBy(p=>p.Executable,StringComparer.OrdinalIgnoreCase).ToArray();
        if(watched.Length==0){reading=false;return;}
        long tick = Stopwatch.GetTimestamp();
        try
        {
            GameProfileObservation[] samples;
            try
            {
                var batch = await Task.Run(() => GameProcessProbe.ReadBatch(watched,tick,hub:background,inHub:GameLibraryStore.WorkerProfile));
                if (disposed || captured != revision) return;
                samples = batch.Observations;
                GameProcessProbe.ValidateFreshness(samples,batch.Foreground,tick,hub:background,inHub:GameLibraryStore.WorkerProfile);
            }
            catch (Exception ex) when (Expected(ex) || ex is InvalidOperationException)
            {
                if (disposed || captured != revision) return;
                samples = watched.Select(p => new GameProfileObservation(p, GamePresence.Unknown, default)).ToArray();
            }
            bool consecutive = lastTick is long prior && Stopwatch.GetElapsedTime(prior,tick) <= TimeSpan.FromSeconds(9);
            lastTick = tick;
            policy.Observe(samples.Where(s=>s.Profile.Auto).ToArray(),consecutive);
            Publish();
            if(background && WorkerScope()){
                var ended=hub.Observe(samples.Where(s=>GameLibraryStore.WorkerProfile(s.Profile)).ToArray(),consecutive,DateTimeOffset.UtcNow,tick);
                var batch=waiting.Concat(ended).DistinctBy(x=>x.Row.Id).TakeLast(GameLibraryData.HistoryLimit).ToArray();
                if(batch.Length>0){
                    waiting=batch;
                    try{
                        bool stored=await Task.Run(()=>{if(hasVerifiedParent?.Invoke()!=true)return false;profiles.AppendWorker(batch);return true;});
                        if(stored){var done=batch.Select(x=>x.Row.Id).ToHashSet();waiting=waiting.Where(x=>!done.Contains(x.Row.Id)).ToArray();}
                    }catch(Exception ex)when(Expected(ex)){} // Retry the bounded batch on the next authorized observer tick.
                }
            }else hub.Retain([]);
        }
        finally { reading = false; }
    }

    private void StopHubWrites(){hub.Retain([]);delegated=[];producer?.Dispose();producer=null;waiting=[];if(policy.Armed.Count==0)timer.Stop();}
    public void Dispose()
    {
        dispatcher.VerifyAccess();
        if (disposed) return;
        // Graceful STOP may retain only the last confirmed endpoint; a killed worker never invents exit/downtime.
        if(WorkerScope())try{profiles.AppendWorker(waiting.Concat(hub.Stop()).DistinctBy(r=>r.Row.Id).TakeLast(GameLibraryData.HistoryLimit).ToArray());}catch(Exception ex)when(Expected(ex)){}
        disposed = true;StopHubWrites();
        watcher?.Dispose(); watcher = null;
        timer.Stop(); timer.Tick -= Tick;
        if (published) { setOwnGamingHold(false); published = false; }
    }
}
