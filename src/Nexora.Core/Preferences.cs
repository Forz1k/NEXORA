using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Preferences
{
    [JsonRequired] public int Schema { get; init; } = 1;
    public string Theme { get; init; } = "System";
    public string Accent { get; init; } = "#9D87FF";
    public bool ReduceMotion { get; init; }

    public static bool IsValid(Preferences? p) => p is not null && p.Schema == 1
        && p.Theme is "System" or "Dark" or "Light"
        && p.Accent is { Length: 7 } accent && accent[0] == '#'
        && accent.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF".AsSpan()) < 0;
}

public enum SettingsStatus { Default, Loaded, RestoredBackup, Invalid, NewerVersion, Unavailable }
public sealed record SettingsRead(Preferences Value, SettingsStatus Status);

public sealed class SettingsStore(string directory)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public string DirectoryPath { get; } = Path.GetFullPath(directory);
    public string FilePath => Path.Combine(DirectoryPath, "settings.json");
    private string BackupPath => FilePath + ".bak";

    public SettingsRead Load()
    {
        try
        {
            var current = Read(FilePath);
            if (current.Status is SettingsStatus.Loaded or SettingsStatus.NewerVersion) return current;
            var backup = Read(BackupPath);
            if (backup.Status == SettingsStatus.Loaded) return backup with { Status = SettingsStatus.RestoredBackup };
            return backup.Status == SettingsStatus.NewerVersion ? backup : current;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(new(), SettingsStatus.Unavailable);
        }
    }

    private static SettingsRead Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > 16384) return new(new(), SettingsStatus.Invalid);
            using var json = JsonDocument.Parse(stream, new() { MaxDepth = 8 });
            if (json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("schema", out var schema) &&
                schema.ValueKind == JsonValueKind.Number && schema.TryGetInt32(out int version) && version > 1)
                return new(new(), SettingsStatus.NewerVersion);
            var result = json.RootElement.Deserialize<Preferences>(Options);
            return Preferences.IsValid(result)
                ? new(result!, SettingsStatus.Loaded)
                : new(new(), SettingsStatus.Invalid);
        }
        catch (FileNotFoundException) { return new(new(), SettingsStatus.Default); }
        catch (DirectoryNotFoundException) { return new(new(), SettingsStatus.Default); }
        catch (JsonException) { return new(new(), SettingsStatus.Invalid); }
    }

    public void Save(Preferences value) => SaveCore(value, expected: null);

    public bool SaveIfUnchanged(Preferences expected, Preferences value) => SaveCore(value, expected);

    private bool SaveCore(Preferences value, Preferences? expected)
    {
        if (!Preferences.IsValid(value)) throw new ArgumentException("Invalid preferences.", nameof(value));
        Directory.CreateDirectory(DirectoryPath);
        var existing = Read(FilePath);
        var backup = Read(BackupPath);
        if (expected is not null && !CanSaveOver(existing, backup, expected)) return false;
        if (existing.Status == SettingsStatus.NewerVersion || backup.Status == SettingsStatus.NewerVersion)
            throw new InvalidOperationException("Settings from a newer NEXORA version cannot be overwritten.");
        string pending = Path.Combine(DirectoryPath, $".settings-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, Options);
                stream.Flush(flushToDisk: true);
            }
            if (expected is not null && (Read(FilePath) != existing || Read(BackupPath) != backup)) return false;
            if (existing.Status == SettingsStatus.Loaded) File.Replace(pending, FilePath, BackupPath);
            else if (existing.Status == SettingsStatus.Invalid)
                File.Replace(pending, FilePath, FilePath + ".damaged");
            else File.Move(pending, FilePath);
            return true;
        }
        finally { File.Delete(pending); }
    }

    private static bool CanSaveOver(SettingsRead existing, SettingsRead backup, Preferences expected) =>
        backup.Status != SettingsStatus.NewerVersion &&
        (existing.Status == SettingsStatus.Loaded && existing.Value == expected ||
         existing.Status == SettingsStatus.Default && backup.Status == SettingsStatus.Default && expected == new Preferences());
}

public sealed class LocalLog(string directory)
{
    private readonly object gate = new();
    public void Write(string eventName)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "nexora.log");
                if (File.Exists(path) && new FileInfo(path).Length >= 128 * 1024)
                    File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {eventName}\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
