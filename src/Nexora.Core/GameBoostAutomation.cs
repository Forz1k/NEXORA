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
    private GameProcessGeneration pending;
    private int absentSamples, unconfirmedSamples;

    public GameBoostAction Observe(GamePresence presence, bool enabled, GameProcessGeneration generation = default,
        bool consecutive = true)
    {
        if (!consecutive) { pending = default; absentSamples = 0; }
        if (presence == GamePresence.Running && generation.IsVerified)
        {
            absentSamples = unconfirmedSamples = 0;
            bool verifiedTwice = pending == generation;
            pending = enabled || suppressUntilExit ? default : generation;
            if (enabled || suppressUntilExit || !verifiedTwice) return GameBoostAction.Nothing;
            ownsSession = true;
            pending = default;
            return GameBoostAction.Enter;
        }

        pending = default;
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
        pending = default;
        absentSamples = unconfirmedSamples = 0;
    }

    public GameBoostAction Disarm(bool enabled)
    {
        bool stop = ownsSession && enabled;
        ownsSession = suppressUntilExit = false;
        ResetEvidence();
        return stop ? GameBoostAction.Exit : GameBoostAction.Nothing;
    }
}
