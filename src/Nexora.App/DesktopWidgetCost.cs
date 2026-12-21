namespace Nexora.App;

// Requests are board observations, not underlying driver/kernel reads. Only
// counters are retained; no paths, texts, identifiers or samples are recorded.
internal sealed class DesktopWidgetCost
{
    internal long Ticks, SampleCycles, SharedSystemRequests, GpuRequests, NetworkRequests, WorkAreaReads, LabelWrites, ReusedLabelPairs;
}
internal readonly record struct DesktopWidgetCostSnapshot(long Ticks, long SampleCycles,
    long SharedSystemRequests, long GpuRequests, long NetworkRequests, long WorkAreaReads,
    long LabelWrites, long ReusedLabelPairs, long PixelArea, int Children);
