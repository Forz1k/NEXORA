namespace Nexora.Core;

public readonly record struct WidgetCpuSample(ulong Idle, ulong Kernel, ulong User)
{
    public int? UsageSince(WidgetCpuSample before)
    {
        if (Idle < before.Idle || Kernel < before.Kernel || User < before.User) return null;
        ulong idle = Idle - before.Idle;
        ulong kernel = Kernel - before.Kernel;
        ulong user = User - before.User;
        // GetSystemTimes includes idle in kernel time.
        if (idle > kernel || (kernel == 0 && user == 0)) return null;
        return (int)Math.Round(100.0 * ((kernel - idle) + (double)user) / (kernel + (double)user),
            MidpointRounding.AwayFromZero);
    }
}
