namespace Nexora.Core;

public enum GamePresence { Unknown, NotRunning, Running }
public enum GameBoostAction { Nothing, Enter, Exit }

/// <summary>Automatic activation only stops a session it started. User overrides win.</summary>
public sealed class GameBoostAutomation
{
    private bool ownsSession, suppressUntilExit;
    private int absentSamples;

    public GameBoostAction Observe(GamePresence presence, bool enabled)
    {
        if (presence == GamePresence.Unknown)
        {
            absentSamples = 0;
            return GameBoostAction.Nothing;
        }
        if (presence == GamePresence.Running)
        {
            absentSamples = 0;
            if (enabled || suppressUntilExit) return GameBoostAction.Nothing;
            ownsSession = true;
            return GameBoostAction.Enter;
        }

        // Two consecutive misses bridge launcher/game transitions and process-query races.
        absentSamples = Math.Min(2, absentSamples + 1);
        if (absentSamples < 2) return GameBoostAction.Nothing;
        suppressUntilExit = false;
        return Disarm(enabled);
    }

    public void OnManualToggle(bool wasEnabled)
    {
        if (wasEnabled) suppressUntilExit = true;
        ownsSession = false;
        absentSamples = 0;
    }

    public GameBoostAction Disarm(bool enabled)
    {
        bool stop = ownsSession && enabled;
        ownsSession = suppressUntilExit = false;
        absentSamples = 0;
        return stop ? GameBoostAction.Exit : GameBoostAction.Nothing;
    }
}
