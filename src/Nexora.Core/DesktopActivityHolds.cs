namespace Nexora.Core;

// Lock and suspend are independent Windows notifications. Releasing one must
// never resume rendering/sampling while the other still applies.
public sealed class DesktopActivityHolds
{
    private bool locked, suspended;
    public bool Held => locked || suspended;
    public bool SetLocked(bool value) => Update(ref locked, value);
    public bool SetSuspended(bool value) => Update(ref suspended, value);

    private bool Update(ref bool state, bool value)
    {
        bool previous = Held;
        state = value;
        return previous != Held;
    }
}
