using System.Diagnostics;

namespace Nexora.Core;

internal enum GameFocusState { Unknown, Background, Foreground }
internal readonly record struct GameProfileObservation(GameProfile Profile, GamePresence Presence,
    GameProcessGeneration Generation, GameFocusState Focus = GameFocusState.Unknown,string? MatchedExecutable=null,bool HubAmbiguous=false)
{
    internal GamePresence Eligible => !Profile.ForegroundOnly || Presence != GamePresence.Running
        ? Presence : Focus switch {
            GameFocusState.Foreground => GamePresence.Running,
            GameFocusState.Background => GamePresence.NotRunning,
            _ => GamePresence.Unknown,
        };
}
internal enum GameSamplerScope { Full, CpuRam, Paused }
internal readonly record struct GameSessionRestrictions(bool PauseDetailedSampler,bool OwnResourcesOnly,bool CpuRamSummary=false)
{
    internal GameSamplerScope SamplerScope(bool gaming) => !gaming ? GameSamplerScope.Full :
        PauseDetailedSampler ? GameSamplerScope.Paused :
        CpuRamSummary ? GameSamplerScope.CpuRam : GameSamplerScope.Full;
}
internal readonly record struct TimelineUpdate(string[] Active, GameSessionEntry[] Finished);

/// <summary>Independent profiles share one Studio boost, not one process identity or one duration.</summary>
internal sealed class GameProfileTimeline
{
    private sealed class Slot
    {
        internal readonly GameBoostAutomation Probe = new();
        internal bool Active;
        internal GameProcessGeneration Generation;
        internal (GameProcessGeneration Generation, DateTimeOffset SeenUtc, long Tick, bool Recording)? PendingReplacement;
        internal (string Name, DateTimeOffset Started, long Tick)? Recording;
    }

    private readonly Dictionary<string,Slot> slots = new(StringComparer.OrdinalIgnoreCase);

    // Key by executable, not display name: different games may intentionally share a title.
    internal GameSessionRestrictions Restrictions(GameLibraryData library) => new(
        library.Games.Any(g => g.Auto && g.PauseDetailedSampler && IsActive(g)),
        library.Games.Any(g => g.Auto && g.OwnResourcesOnly && IsActive(g)),
        library.Games.Any(g => g.Auto && g.CpuRamSummary && IsActive(g)));

    private bool IsActive(GameProfile game) => slots.TryGetValue(game.Executable,out var slot) && slot.Active;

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
            var action = slot.Probe.Observe(observed.Eligible,slot.Active,observed.Generation,consecutive);
            // The profile can stay active while its recording changes process generation.
            // One ambiguous/transient switch is not enough to end or create a history entry.
            if (action == GameBoostAction.Enter)
            {
                slot.Active = true;
                slot.Generation = observed.Generation;
            }
            else if (action is GameBoostAction.Exit or GameBoostAction.ExitUnconfirmed)
            {
                slot.Active = false;
                slot.Generation = default;
            }

            if (slot.Active && observed.Eligible == GamePresence.Running && observed.Generation.IsVerified &&
                observed.Generation != slot.Generation)
            {
                if (consecutive && slot.PendingReplacement is { } prior && prior.Generation == observed.Generation)
                {
                    Close(slot,finished,prior.Tick);
                    if (recording && prior.Recording) slot.Recording = (game.Name,prior.SeenUtc,prior.Tick);
                    slot.Generation = observed.Generation;
                    slot.PendingReplacement = null;
                }
                else slot.PendingReplacement = (observed.Generation,now,tick,recording);
            }
            else slot.PendingReplacement = null;

            if (slot.Active) active.Add(game.Name);
            if (!recording || !slot.Active) Close(slot,finished,tick);
            else if (slot.Recording == null) slot.Recording = (game.Name,now,tick);
        }
        return new(active.ToArray(),finished.ToArray());
    }

    internal GameSessionEntry[] Finish(long tick)
    {
        var finished=new List<GameSessionEntry>();
        foreach (var slot in slots.Values)
        {
            Close(slot,finished,tick);
            slot.PendingReplacement = null;
        }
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
