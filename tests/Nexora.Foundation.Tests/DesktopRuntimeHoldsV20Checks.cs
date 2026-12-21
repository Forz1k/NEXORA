using Nexora.Core;

internal static class DesktopRuntimeHoldsV20Checks
{
    internal static void ComposedTriggers(string _)
    {
        var transitions = new List<bool>();
        var holds = new DesktopRuntimeHoldsV20(transitions.Add);
        holds.SetGaming(true); holds.SetGaming(true);
        holds.SetLocked(true); holds.SetSuspended(true);
        holds.SetGaming(false); holds.SetLocked(false); holds.SetGaming(false);
        Check(holds.IsHeld && transitions.SequenceEqual([true]), "Ending the game resumed locked or suspended modules.");
        holds.SetSuspended(false); holds.SetSuspended(false);
        Check(!holds.IsHeld && transitions.SequenceEqual([true,false]), "Last hold did not cause exactly one restore.");
        holds.SetLocked(true); holds.SetGaming(true); holds.SetLocked(false);
        Check(holds.IsHeld && transitions.SequenceEqual([true,false,true]), "Unlock overrode an independent game request.");
        holds.SetGaming(false);
        Check(!holds.IsHeld && transitions.SequenceEqual([true,false,true,false]), "Final game exit did not restore processing.");
    }

    internal static void StopDoesNotRestore(string _)
    {
        var left = new List<bool>();
        var holds = new DesktopRuntimeHoldsV20(left.Add);
        holds.SetGaming(true); holds.SetLocked(true);
        holds.Stop();
        holds.SetLocked(false); holds.SetGaming(false); holds.SetSuspended(false);
        Check(left.SequenceEqual([true]), "Teardown asked consumers to resume.");
        var replacement = new DesktopRuntimeHoldsV20(left.Add);
        replacement.SetLocked(false); replacement.SetGaming(false);
        Check(!replacement.IsHeld && left.SequenceEqual([true]), "Fresh worker inherited a stale hold.");
    }

    internal static void CoalescedFrames(string _)
    {
        var changes = new List<bool>();
        var holds = new DesktopRuntimeHoldsV20(changes.Add);
        holds.SetSuspended(true);
        holds.Batch(() => { holds.SetSuspended(false); holds.SetGaming(true); });
        holds.Batch(() => { holds.SetGaming(false); holds.Batch(() => holds.SetSuspended(true)); });
        Check(changes.SequenceEqual([true]), "Trade of independent reasons briefly woke the desktop.");
        try
        {
            holds.Batch(() => { holds.SetSuspended(false); throw new ArgumentException(); });
            throw new InvalidOperationException("The failing update was not propagated.");
        }
        catch (ArgumentException) { }
        Check(holds.IsHeld && changes.SequenceEqual([true]), "A failed batch published an unhold.");
        holds.Batch(() => { holds.SetSuspended(false); holds.SetGaming(false); });
        Check(!holds.IsHeld && changes.SequenceEqual([true,false]), "The successful final unhold was not published once.");
    }

    private static void Check(bool success,string detail) { if (!success) throw new InvalidOperationException(detail); }
}
