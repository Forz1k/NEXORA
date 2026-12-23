namespace Nexora.Core;

public sealed class GifTimeline
{
    private readonly int[] ends;

    public GifTimeline(int[] delays)
    {
        if (delays.Length == 0) throw new ArgumentException("Expected a frame.", nameof(delays));
        ends = new int[delays.Length];
        int total = 0;
        for (int i = 0; i < delays.Length; i++)
        {
            if (delays[i] <= 0) throw new ArgumentOutOfRangeException(nameof(delays));
            ends[i] = total = checked(total + delays[i]);
        }
    }

    public (int Frame, int WaitMilliseconds) Sample(long elapsedMilliseconds, int fps)
    {
        if (fps is < 15 or > 60) throw new ArgumentOutOfRangeException(nameof(fps));
        if (elapsedMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(elapsedMilliseconds));
        int position = (int)(elapsedMilliseconds % ends[^1]);
        int frame = Array.BinarySearch(ends, position + 1);
        if (frame < 0) frame = ~frame;
        int wait = Math.Max((1000 + fps - 1) / fps, ends[frame] - position);
        return (frame, wait);
    }
}
