using System.Diagnostics;

namespace Nexora.Core;

internal readonly record struct GameProfileObservation(GameProfile Profile, GamePresence Presence, GameProcessGeneration Generation);
internal readonly record struct TimelineUpdate(string[] Active, GameSessionEntry[] Finished);

/// <summary>Independent profiles share one Studio boost, not one process identity or one duration.</summary>
internal sealed class GameProfileTimeline
{
    private sealed class Slot
    {
        internal readonly GameBoostAutomation Probe = new();
        internal bool Active;
        internal (string Name, DateTimeOffset Started, long Tick)? Recording;
    }

    private readonly Dictionary<string,Slot> slots = new(StringComparer.OrdinalIgnoreCase);

    internal TimelineUpdate Advance(IReadOnlyList<GameProfileObservation> observations, bool recording,
        bool consecutive, DateTimeOffset now, long tick)
    {
        var current = observations.Select(x=>x.Profile.Executable).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var finished = new List<GameSessionEntry>();
        foreach (var obsolete in slots.Keys.Where(key=>!current.Contains(key)).ToArray())
        {
            Close(slots[obsolete],finished,tick);
            slots.Remove(obsolete);
        }
        var active = new List<string>();
        foreach (var observed in observations)
        {
            var game = observed.Profile;
            if (!slots.TryGetValue(game.Executable,out var slot)) slots[game.Executable] = slot = new();
            var action = slot.Probe.Observe(observed.Presence,slot.Active,observed.Generation,consecutive);
            slot.Active = action switch { GameBoostAction.Enter => true,
                GameBoostAction.Exit or GameBoostAction.ExitUnconfirmed => false, _ => slot.Active };
            if (slot.Active) active.Add(game.Name);
            if (!recording || !slot.Active) Close(slot,finished,tick);
            else if (slot.Recording == null) slot.Recording = (game.Name,now,tick);
        }
        return new(active.ToArray(),finished.ToArray());
    }

    internal GameSessionEntry[] Finish(long tick)
    {
        var finished=new List<GameSessionEntry>();
        foreach (var slot in slots.Values) Close(slot,finished,tick);
        return finished.ToArray();
    }

    private static void Close(Slot slot,List<GameSessionEntry> finished,long tick)
    {
        if (slot.Recording is not { } entry) return;
        slot.Recording = null;
        int seconds = (int)Math.Clamp(Stopwatch.GetElapsedTime(entry.Tick,tick).TotalSeconds,0,31_536_000);
        finished.Add(new(entry.Name,entry.Started,seconds));
    }
}
