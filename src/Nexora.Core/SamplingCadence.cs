namespace Nexora.Core;

// Volatile by design. A crash ends the timer and a new process gets a new identity.
public sealed class SamplingCadence : IGameSettingBackend
{
    private GameSettingValue state = new("2", Guid.NewGuid());
    public int Seconds => Read("interval").Value == "6" ? 6 : 2;
    public bool Supports(string capability, string value) => capability == "interval" && value is "2" or "6";
    public GameSettingValue Read(string capability) => capability == "interval"
        ? Volatile.Read(ref state) : throw new ArgumentException(nameof(capability));

    public bool CompareExchange(string capability, GameSettingValue expected, GameSettingValue replacement)
    {
        if (!Supports(capability, replacement.Value) || replacement.Stamp == Guid.Empty ||
            expected.Stamp == replacement.Stamp) return false;
        var current = Read(capability);
        return current == expected && ReferenceEquals(Interlocked.CompareExchange(ref state, replacement, current), current);
    }
}
