using System.Diagnostics;
using Nexora.Core;

internal static class GameTimelineChecks
{
    internal static void Run(string root)
    {
        static void Check(bool ok,string detail) { if (!ok) throw new InvalidOperationException(detail); }
        var boost=new GameBoostAutomation();
        var a=new GameProcessGeneration(101,1000); var b=new GameProcessGeneration(102,1100);
        Check(boost.ObserveMany(GamePresence.Running,false,[a,b],consecutive:false)==GameBoostAction.Nothing &&
              boost.ObserveMany(GamePresence.Running,false,[b],consecutive:true)==GameBoostAction.Enter,
            "An overlap/order change discarded a separately verified game");
        var tracker=new GameProfileTimeline();
        var one=new GameProfile("One",Path.Combine(root,"one.exe"),true);
        var two=new GameProfile("Two",Path.Combine(root,"two.exe"),true);
        var start=DateTimeOffset.UtcNow;
        long seed=Stopwatch.GetTimestamp(), hz=Stopwatch.Frequency;
        TimelineUpdate At(int i, GamePresence left, GamePresence right, bool recording=true) =>
            tracker.Advance([new(one,left,a),new(two,right,b)],recording,i!=0,start.AddSeconds(i*4),seed+i*4*hz);
        Check(At(0,GamePresence.Running,GamePresence.NotRunning).Active.Length==0,"One observation creates a session");
        Check(At(1,GamePresence.Running,GamePresence.Running).Active.SequenceEqual(["One"]),"Second title confirmed prematurely");
        Check(At(2,GamePresence.Running,GamePresence.Running).Active.SequenceEqual(["One","Two"]),"Second game hidden while first was running");
        Check(At(3,GamePresence.NotRunning,GamePresence.Running).Finished.Length==0,"One miss ended a game");
        var first=At(4,GamePresence.NotRunning,GamePresence.Running);
        Check(first.Active.SequenceEqual(["Two"]) && first.Finished.Single() is {Name:"One",Seconds:12},"Overlapping games shared one duration");
        var uncertain=At(5,GamePresence.NotRunning,GamePresence.Unknown);
        Check(uncertain.Finished.Length==0,"A temporary observation failure ended the active game");
        Check(tracker.Finish(seed+24*hz).Single() is {Name:"Two",Seconds:16} &&
              tracker.Finish(seed+24*hz).Length==0,"Manual stop overwrote a game's duration or recorded it twice");
        Check(At(7,GamePresence.NotRunning,GamePresence.Running,false).Active.SequenceEqual(["Two"]) &&
              tracker.Finish(seed+28*hz).Length==0,"Manual state records an unauthorized history entry");
    }

    internal static void ValidateReplacement(string root)
    {
        static void Check(bool ok,string detail) { if (!ok) throw new InvalidOperationException(detail); }
        var start = DateTimeOffset.UtcNow;
        long seed = Stopwatch.GetTimestamp(), hz = Stopwatch.Frequency;
        var tracker = new GameProfileTimeline();
        var one = new GameProfile("One",Path.Combine(root,"one.exe"),true);
        var two = new GameProfile("Two",Path.Combine(root,"two.exe"),true);
        var first = new GameProcessGeneration(101,1000);
        var replacement = new GameProcessGeneration(101,2000); // PID reuse alone is not the same running process.
        var other = new GameProcessGeneration(102,1100);
        TimelineUpdate At(int i, GameProcessGeneration left, bool consecutive = true, bool recording = true) =>
            tracker.Advance([new(one,GamePresence.Running,left), new(two,GamePresence.Running,other)],
                recording,consecutive,start.AddSeconds(i*4),seed+i*4*hz);

        At(0,first,false);
        Check(At(1,first).Active.SequenceEqual(["One","Two"]),"Expected both game profiles to be active");
        Check(At(2,replacement).Finished.Length == 0 && At(3,first).Finished.Length == 0,
            "One transient generation observation split history");
        Check(At(4,replacement).Finished.Length == 0 && At(5,replacement,false).Finished.Length == 0,
            "An interruption in the probe sequence failed to reset replacement evidence");
        var split = At(6,replacement);
        Check(split.Active.SequenceEqual(["One","Two"]) && split.Finished.Single() is { Name:"One", Seconds:16 },
            "A confirmed replacement did not split only its own history at first fresh evidence");
        var sessions = tracker.Finish(seed+9*4*hz);
        Check(sessions.Single(x=>x.Name=="One") is { Seconds:16 } next && next.StartedUtc == start.AddSeconds(20) &&
              sessions.Single(x=>x.Name=="Two") is { Seconds:32 },
            "Replacement lost elapsed time or interrupted concurrent profile");

        tracker = new GameProfileTimeline();
        At(0,first,false);
        At(1,first);
        At(2,replacement,false,false);
        Check(At(3,replacement).Finished.Length == 0 &&
              tracker.Finish(seed+4*4*hz).All(x=>x.StartedUtc == start.AddSeconds(12)),
            "A session went back in time across an interval without history recording");
    }

    internal static void ValidateHistoryOutbox(string root)
    {
        static void Check(bool ok,string detail) { if (!ok) throw new InvalidOperationException(detail); }
        static GameSessionEntry Content(GameSessionEntry entry) => entry with { HistoryOperationId = Guid.Empty };
        var start = DateTimeOffset.UtcNow;
        var store = new GameLibraryStore(Path.Combine(root,"test-gaming-history-outbox"));
        var outbox = new GameHistoryOutbox();
        var older = new GameSessionEntry("Old",start.AddMinutes(-1),10);
        var one = new GameSessionEntry("One",start,20);
        var two = new GameSessionEntry("Two",start.AddSeconds(4),30);
        GameLibraryData current = new([], [older]);
        store.Save(current);
        outbox.Enqueue([two,one]);
        Check(!outbox.TryFlush(store,current, _=>false) && outbox.NeedsFlush &&
              store.Load()?.History.SequenceEqual([older]) == true, "Failed write falsely committed completed games");
        var staged = store.LoadHistoryJournal();
        Check(staged.Select(Content).SequenceEqual([one,two]) &&
              staged.All(x=>x.HistoryOperationId != Guid.Empty) &&
              staged.Select(x=>x.HistoryOperationId).Distinct().Count() == 2,
            "Game history was not staged durably before trying the authoritative write");

        // Fresh process-equivalent objects read only disk after the first failed library commit.
        outbox = new();
        Check(!outbox.TryFlush(store,current,_=>false) && outbox.NeedsFlush &&
              store.LoadHistoryJournal().SequenceEqual(staged), "A failed retry did not retain the staged ids");
        var profile = new GameProfile("Third",Path.Combine(root,"three.exe"),false);
        current = current.Put(profile);
        store.Save(current);
        bool Save(GameLibraryData next) { store.Save(next); current = next; return true; }
        Check(outbox.TryFlush(store,current,Save) && !outbox.NeedsFlush &&
              store.LoadHistoryJournal().Length == 0, "Restored Studio did not commit and acknowledge pending history");
        Check(store.Load() is { } saved && saved.History.Select(Content).SequenceEqual([two,one,older]) &&
              saved.Games.SequenceEqual([profile]), "History retry overwrote a profile edit");

        // Model termination after successful authoritative persistence but before removing intent.
        store.ReplaceHistoryJournal([],staged);
        outbox = new();
        Check(outbox.TryFlush(store,current,_=>throw new InvalidOperationException("Duplicate write after commit")) &&
              store.LoadHistoryJournal().Length == 0 && current.History.Select(Content).SequenceEqual([two,one,older]),
              "Restart after commit duplicated an already persisted record or failed to acknowledge it");

        outbox.Enqueue([one,one]); // Legitimate identical content in a separate pair of completed runs.
        Check(outbox.TryFlush(store,current,Save) &&
              current.History.Take(2).Select(Content).SequenceEqual([one,one]) &&
              current.History[0].HistoryOperationId != current.History[1].HistoryOperationId,
              "Comparison by content collapsed two real entries");

        var many = Enumerable.Range(1,GameLibraryData.HistoryLimit+7)
            .Select(i=>new GameSessionEntry($"Game {i}",start.AddMinutes(i),60)).ToArray();
        outbox.Enqueue(many);
        Check(outbox.TryFlush(store,current,Save) &&
              current.History.Select(Content).SequenceEqual(many.TakeLast(GameLibraryData.HistoryLimit).Reverse()),
            "Pending history did not retain precisely the bounded newest records");
    }

    internal static void RejectInvalidHistoryJournal(string root)
    {
        static void Check(bool ok,string detail) { if (!ok) throw new InvalidOperationException(detail); }
        string profile = Path.Combine(root,"test-invalid-gaming-journal");
        var store = new GameLibraryStore(profile);
        var entry = new GameSessionEntry("Game",DateTimeOffset.UtcNow,42) { HistoryOperationId = Guid.NewGuid() };
        GameLibraryData current = new([],[]);
        store.Save(current);
        string file = Path.Combine(profile,"gaming-history-pending-v1.json");
        store.ReplaceHistoryJournal([],[entry]);
        try
        {
            store.ReplaceHistoryJournal([],[]);
            throw new InvalidOperationException("Stale journal expectation was accepted");
        }
        catch (IOException) { }
        Check(store.LoadHistoryJournal().SequenceEqual([entry]),"Stale acknowledgement replaced live pending work");

        foreach (string bad in new[] { """{"SchemaVersion":2,"Pending":[]}""",
                                       """{"SchemaVersion":1,"Pending":[],"Pending":[]}""",
                                       """{"SchemaVersion":1,"Pending":[{"Name":"Game","StartedUtc":"2026-12-01T10:00:00Z","Seconds":42}]}""",
                                       "{", new string(' ',65537) })
        {
            File.WriteAllText(file,bad);
            var outbox = new GameHistoryOutbox();
            outbox.Enqueue([entry]);
            try
            {
                outbox.TryFlush(store,current,_=>throw new InvalidOperationException("Malformed/future journal reached library writer"));
                throw new InvalidOperationException("Malformed/future game-history journal was accepted");
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException) { }
            Check(File.ReadAllText(file)==bad && store.Load()?.History.Length==0 && outbox.NeedsFlush,
                "Invalid history journal was hidden/overwritten or changed a valid library");
        }
    }
}
