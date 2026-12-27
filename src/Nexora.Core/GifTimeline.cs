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

    // Active wall-clock time only (pauses excluded by the caller). Scale the
    // variable media deadlines, then apply a wall-clock FPS cap. Large elapsed
    // values wrap without overflowing the original integer timeline.
    public (int Frame,int WaitMilliseconds,long Loops) SamplePlayback(long elapsedMilliseconds,int fps,double speed)
    {
        if(fps is <15 or >60 || !double.IsFinite(speed) || speed is <.5 or >2 || elapsedMilliseconds<0)
            throw new ArgumentOutOfRangeException(nameof(elapsedMilliseconds));
        double mediaTime=elapsedMilliseconds*speed;
        double total=ends[^1];
        double cycles=Math.Floor(mediaTime/total);
        long loops=cycles>=long.MaxValue?long.MaxValue:(long)cycles;
        int position=(int)(mediaTime%total);
        int frame=Array.BinarySearch(ends,position+1);
        if(frame<0)frame=~frame;
        int wait=Math.Max((1000+fps-1)/fps,(int)Math.Ceiling((ends[frame]-position)/speed));
        return (frame,wait,loops);
    }

}
