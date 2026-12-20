namespace Nexora.Core;

/// <summary>Windows process byte counters, not physical-disk or network-only traffic.</summary>
public readonly record struct ProcessIoCounters(ulong Read, ulong Written);

public readonly record struct ProcessIoRate(double ReadBytesPerSecond, double WrittenBytesPerSecond)
{
    public static ProcessIoRate? Between(ProcessIoCounters before, ProcessIoCounters after, TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.FromMilliseconds(500) || elapsed > TimeSpan.FromSeconds(30) ||
            after.Read < before.Read || after.Written < before.Written)
            return null;

        return new((after.Read - before.Read) / elapsed.TotalSeconds,
            (after.Written - before.Written) / elapsed.TotalSeconds);
    }
}
