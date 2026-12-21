namespace Nexora.Core;

/// <summary>Single in-memory policy for the detached desktop. One source can release
/// only its own hold. Consumers are called once per effective transition on the owner's
/// dispatcher; teardown never restarts renderers or telemetry.</summary>
internal sealed class DesktopRuntimeHoldsV20(Action<bool> applyEffectiveHold)
{
    [Flags]
    private enum Hold : byte { None=0, Gaming=1, Locked=2, Suspended=4 }
    private Hold current;
    private bool stopping;
    private int batchDepth;
    internal bool IsHeld => current != Hold.None;

    internal void SetGaming(bool held) => Set(Hold.Gaming,held);
    internal void SetLocked(bool held) => Set(Hold.Locked,held);
    internal void SetSuspended(bool held) => Set(Hold.Suspended,held);
    internal void Stop() => stopping = true;

    // One control frame may change both the power and manual game reasons. Trade
    // them atomically so an unchanged combined hold never wakes a renderer/sampler.
    // The owner batches setters only; never await or start observable work in this callback.
    internal void Batch(Action update)
    {
        if (stopping) return;
        var before = current;
        batchDepth++;
        try { update(); }
        catch { current = before; throw; }
        finally { batchDepth--; }
        Publish(before != Hold.None);
    }

    private void Set(Hold reason, bool enabled)
    {
        if (stopping) return;
        bool before = IsHeld;
        current = enabled ? current | reason : current & ~reason;
        Publish(before);
    }

    private void Publish(bool before)
    {
        if (!stopping && batchDepth == 0 && before != IsHeld) applyEffectiveHold(IsHeld);
    }
}
