namespace Nexora.Core;

/// <summary>One reversible, process-local hold on NEXORA's own desktop renderers.
/// Never carries authority to change another process, the profile or the underlying layout.</summary>
internal sealed class DesktopGameHoldV19
{
    private readonly GameBoostAutomation automatic = new();
    private GameProfile[] armed = [];
    internal IReadOnlyList<GameProfile> Armed => armed;
    internal bool Active { get; private set; }

    internal bool Configure(IEnumerable<GameProfile> selected)
    {
        // GameLibraryStore validated the path uniqueness and size. Refuse truncation if
        // another caller supplies a larger library. Never turn a display label into a path.
        var next = selected.Where(p => p.Auto).Take(GameLibraryData.Limit + 1).ToArray();
        if (next.Length > GameLibraryData.Limit) next = [];
        if (armed.SequenceEqual(next)) return false;
        armed = next;
        if (automatic.OwnsSession && automatic.Disarm(Active) == GameBoostAction.Exit) Active = false;
        if (armed.Length == 0) automatic.Disarm(Active);
        else automatic.ResetEvidence(); // A manual stop still suppresses the current game.
        return true;
    }

    internal void SetManual(bool enabled)
    {
        if (enabled == Active && !automatic.OwnsSession) return;
        automatic.OnManualToggle(Active && !enabled);
        Active = enabled;
    }

    internal void Observe(IReadOnlyList<GameProfileObservation> sample, bool consecutive)
    {
        if (armed.Length == 0 || sample.Count != armed.Length) return;
        for (var i = 0; i < sample.Count; ++i)
            if (armed[i] != sample[i].Profile) return; // Old async read, not current consent.
        var action = automatic.ObserveMany(GameLibraryData.MergePresence(sample.Select(o => o.Eligible)),
            Active, sample.Where(o => o.Eligible == GamePresence.Running).Select(o => o.Generation).ToArray(),
            consecutive, GameLibraryData.MergePresence(sample.Select(o => o.Presence)));
        if (action == GameBoostAction.Enter) Active = true;
        else if (action is GameBoostAction.Exit or GameBoostAction.ExitUnconfirmed) Active = false;
    }
}
