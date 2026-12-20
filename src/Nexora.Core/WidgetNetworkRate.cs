namespace Nexora.Core;

public readonly record struct WidgetNetworkSample(string InterfaceId, long Received, long Sent, long Tick);
public readonly record struct WidgetNetworkRate(double ReceiveBytesPerSecond, double SendBytesPerSecond)
{
    public static WidgetNetworkRate? FromSamples(WidgetNetworkSample before, WidgetNetworkSample after)
    {
        if (string.IsNullOrEmpty(before.InterfaceId) || !string.Equals(before.InterfaceId, after.InterfaceId, StringComparison.Ordinal) ||
            before.Tick < 0 || after.Tick <= before.Tick || before.Received < 0 || before.Sent < 0 ||
            after.Received < before.Received || after.Sent < before.Sent) return null;
        long elapsed = after.Tick - before.Tick;
        // Don't average across a long idle/suspended period or present an unprimed baseline as zero.
        if (elapsed is < 250 or > 7500) return null;
        return new((after.Received - before.Received) * 1000d / elapsed, (after.Sent - before.Sent) * 1000d / elapsed);
    }
}
