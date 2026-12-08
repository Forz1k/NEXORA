using System.Globalization;

namespace Nexora.Core;

public sealed class WidgetCountdown
{
    private long remaining;
    private long? startedAt;

    public WidgetCountdown(int minutes = 5) => SelectMinutes(minutes);
    public int Minutes { get; private set; }
    public bool IsRunning => startedAt.HasValue;
    public bool IsFinished => !IsRunning && remaining == 0;
    public bool IsPaused => !IsRunning && remaining > 0 && remaining < Minutes * 60_000L;

    public void SelectMinutes(int minutes)
    {
        if (minutes is < 1 or > 120) throw new ArgumentOutOfRangeException(nameof(minutes));
        Minutes = minutes;
        Reset();
    }

    public bool TrySetCustomMinutes(string input)
    {
        if (IsRunning || IsPaused || input.Length is < 1 or > 3 ||
            !int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes) ||
            minutes is < 1 or > 120) return false;
        SelectMinutes(minutes);
        return true;
    }

    public void Reset()
    {
        remaining = Minutes * 60_000L;
        startedAt = null;
    }

    public int SecondsRemaining(long now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(now);
        Tick(now);
        return (int)((Remaining(now) + 999) / 1000);
    }

    public void Toggle(long now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(now);
        Tick(now);
        if (IsRunning)
        {
            remaining = Remaining(now);
            startedAt = null;
        }
        else
        {
            if (IsFinished) Reset();
            startedAt = now;
        }
    }

    private long Remaining(long now) =>
        startedAt is long start && now > start ? Math.Max(0, remaining - (now - start)) : remaining;

    private void Tick(long now)
    {
        if (IsRunning && Remaining(now) == 0)
        {
            remaining = 0;
            startedAt = null;
        }
    }
}
