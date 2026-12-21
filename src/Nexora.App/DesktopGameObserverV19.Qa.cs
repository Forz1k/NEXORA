using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

internal static class DesktopGameObserverV19Qa
{
    // Called only inside the existing gated, freshly created GitHub-hosted local-features
    // profile. The only configured name is a GUID for which no executable is created.
    // These are actual settings notifications and worker control transitions, not a game/FPS test.
    internal static async Task Verify(string ownedTestProfile)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows") throw new InvalidOperationException();
        WallpaperLibrary.RequireLocal(ownedTestProfile);
        string sub = Path.Combine(ownedTestProfile, "worker-game-"+Guid.NewGuid().ToString("N"));
        if (Directory.Exists(sub) || File.Exists(sub)) throw new IOException("Unexpected existing worker fixture.");
        Directory.CreateDirectory(sub);
        var settings = new GameLibraryStore(sub);
        var events = new List<bool>();
        var dispatcher = Dispatcher.CurrentDispatcher;
        using var observer = new DesktopGameObserverV19(sub, held =>
        {
            dispatcher.VerifyAccess();
            events.Add(held);
        });
        observer.Start();
        if (observer.IsObservingProfiles || events.Count != 0) throw new InvalidDataException("Worker polled an empty library.");
        var game = new GameProfile("Owned QA",Path.Combine(sub,Guid.NewGuid().ToString("N")+".exe"),true);
        settings.Save(new([game],[]));
        await Until(() => observer.IsObservingProfiles);
        observer.SetManual(true); observer.SetManual(true); // Idempotent despite repeated commands.
        settings.Save(new([game with {Auto=false}],[]));
        await Until(() => !observer.IsObservingProfiles);
        if (!events.SequenceEqual([true])) throw new InvalidDataException("A profile edit cleared manual hold.");
        observer.SetManual(false);
        observer.SetManual(true); observer.Dispose(); observer.Dispose();
        if (!events.SequenceEqual([true,false,true,false]))
            throw new InvalidDataException("Worker retained a hold or replayed a release at shutdown.");
    }

    private static async Task Until(Func<bool> done)
    {
        long start = Stopwatch.GetTimestamp();
        while (!done())
        {
            if (Stopwatch.GetElapsedTime(start) > TimeSpan.FromSeconds(4))
                throw new TimeoutException("Worker did not observe the atomic profile change.");
            await Task.Delay(20);
        }
    }
}
