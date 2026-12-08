using System.Text.Json;

namespace Nexora.Core;

/// <summary>Independent local schedule; does not alter Foundation preferences or start playback.</summary>
public sealed class PlaybackWindowStore(string directory)
{
    private readonly string root = Path.GetFullPath(directory);
    private string RulePath => Path.Combine(root, "preview-hours.json");
    public sealed record Rule(int Schema, bool Enabled, int StartMinute, int EndMinute);

    public PlaybackWindow? Load()
    {
        WallpaperLibrary.RequireLocal(RulePath, requireLeaf: false);
        if (!File.Exists(RulePath)) return null;
        using var stream = new FileStream(RulePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 2 or > 2048) throw new InvalidDataException("Invalid playback schedule size.");
        var rule = JsonSerializer.Deserialize<Rule>(stream);
        if (rule is not { Schema: 1 } ||
            rule.StartMinute is < 0 or >= 1440 || rule.EndMinute is < 0 or >= 1440 ||
            (rule.Enabled && rule.StartMinute == rule.EndMinute))
            throw new InvalidDataException("Unknown playback schedule.");
        return rule.Enabled
            ? new(TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(rule.StartMinute)), TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(rule.EndMinute)))
            : null;
    }

    public void Save(PlaybackWindow? value)
    {
        // Refuse to overwrite unknown or broken data, including anything from a future build.
        _ = Load();
        if (value is not null && (value.Start == value.End ||
            value.Start.Ticks % TimeSpan.TicksPerMinute != 0 || value.End.Ticks % TimeSpan.TicksPerMinute != 0))
            throw new InvalidDataException("Schedule requires two distinct minute values.");
        var data = value is null ? new Rule(1, false, 0, 0) : new Rule(1, true,
            value.Start.Hour * 60 + value.Start.Minute, value.End.Hour * 60 + value.End.Minute);
        Directory.CreateDirectory(root);
        WallpaperLibrary.RequireLocal(root);
        string temporary = Path.Combine(root, ".hours-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, data);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, RulePath, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
