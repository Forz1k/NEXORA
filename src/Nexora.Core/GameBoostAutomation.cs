namespace Nexora.Core;

public enum GamePresence { Unknown, NotRunning, Running }
public enum GameBoostAction { Nothing, Enter, Exit, ExitUnconfirmed }

public readonly record struct GameProcessGeneration(int Pid, long CreationFileTime)
{
    internal bool IsVerified => Pid > 0 && CreationFileTime > 0;
}

/// <summary>Automatic activation only stops a session it started. User overrides win.</summary>
public sealed class GameBoostAutomation
{
    private bool ownsSession, suppressUntilExit;
    private readonly HashSet<GameProcessGeneration> pending = [];
    private int absentSamples, unconfirmedSamples, suppressionAbsentSamples;
    internal bool OwnsSession => ownsSession;

    public GameBoostAction Observe(GamePresence presence, bool enabled, GameProcessGeneration generation = default,
        bool consecutive = true) => ObserveMany(presence, enabled, [generation], consecutive);

    internal GameBoostAction ObserveMany(GamePresence presence, bool enabled,
        IReadOnlyList<GameProcessGeneration> generations, bool consecutive, GamePresence? actualProcessPresence = null)
    {
        if (suppressUntilExit)
        {
            if (!consecutive) suppressionAbsentSamples = 0;
            // A game that has lost focus did not exit. Only real process absence can
            // release an explicit manual stop, even if its profile is foreground-only.
            suppressionAbsentSamples = (actualProcessPresence ?? presence) == GamePresence.NotRunning
                ? Math.Min(2,suppressionAbsentSamples + 1) : 0;
            if (suppressionAbsentSamples < 2) return GameBoostAction.Nothing;
            suppressUntilExit = false;
            ResetEvidence();
            return GameBoostAction.Nothing;
        }
        if (!consecutive) { pending.Clear(); absentSamples = 0; }
        if (presence == GamePresence.Running && generations.Any(g => g.IsVerified))
        {
            absentSamples = unconfirmedSamples = 0;
            bool verifiedTwice = generations.Any(g => g.IsVerified && pending.Contains(g));
            pending.Clear();
            if (enabled) return GameBoostAction.Nothing;
            if (!verifiedTwice)
            {
                foreach (var generation in generations.Take(GameLibraryData.Limit).Where(g => g.IsVerified))
                    pending.Add(generation);
                return GameBoostAction.Nothing;
            }
            ownsSession = true;
            return GameBoostAction.Enter;
        }

        pending.Clear();
        absentSamples = presence == GamePresence.NotRunning ? Math.Min(2, absentSamples + 1) : 0;
        if (absentSamples >= 2) return Disarm(enabled);

        // A prolonged lack of confirmation is not proof of exit. Release only our own effects pause.
        if (enabled && ownsSession && ++unconfirmedSamples >= 4)
        {
            ownsSession = false;
            ResetEvidence();
            return GameBoostAction.ExitUnconfirmed;
        }
        return GameBoostAction.Nothing;
    }

    public void OnManualToggle(bool wasEnabled)
    {
        if (wasEnabled) suppressUntilExit = true;
        ownsSession = false;
        ResetEvidence();
    }

    public void ResetEvidence()
    {
        pending.Clear();
        absentSamples = unconfirmedSamples = suppressionAbsentSamples = 0;
    }

    public GameBoostAction Disarm(bool enabled)
    {
        bool stop = ownsSession && enabled;
        ownsSession = suppressUntilExit = false;
        ResetEvidence();
        return stop ? GameBoostAction.Exit : GameBoostAction.Nothing;
    }
}
