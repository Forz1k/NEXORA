namespace Nexora.Core;

public enum EffectsOperatorStage { WaitingForMotion, WaitingForFullscreen, WaitingForReturn, Passed, Failed }

/// <summary>Assessment of one explicit, bounded operator test. Does not read the environment or control focus.</summary>
public sealed class EffectsOperatorWitness
{
    private int fullscreenTicks;
    public EffectsOperatorStage Stage { get; private set; }

    public void Observe(bool previewActive, bool moving, bool otherFullscreen)
    {
        switch (Stage)
        {
            case EffectsOperatorStage.WaitingForMotion when previewActive && moving:
                Stage = EffectsOperatorStage.WaitingForFullscreen;
                break;
            case EffectsOperatorStage.WaitingForFullscreen:
                if (previewActive || !otherFullscreen) { fullscreenTicks = 0; break; }
                if (moving) { Stage = EffectsOperatorStage.Failed; break; }
                if (++fullscreenTicks >= 5) Stage = EffectsOperatorStage.WaitingForReturn;
                break;
            case EffectsOperatorStage.WaitingForReturn:
                if (moving) Stage = EffectsOperatorStage.Failed;
                else if (previewActive) Stage = EffectsOperatorStage.Passed;
                break;
        }
    }
}
