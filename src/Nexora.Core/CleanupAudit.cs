namespace Nexora.Core;

public enum CleanupAuditMode { Deep, Gaming }
public enum CleanupAuditState { Available, Missing, Unavailable }
public sealed record CleanupAuditEntry(string Id, CleanupAuditState State, long LogicalBytes,
    int Files, int Skipped, bool Limited);

/// <summary>Fixed, bounded metadata-only reports; there is no delete path from these inputs.</summary>
public static class CleanupAudit
{
    internal sealed record Rule(string Id, string[] RelativePath);
    private static readonly Rule[] DeepRules = [new("windows-user-temp", ["Temp"]),
        new("windows-wer-archive", ["Microsoft", "Windows", "WER", "ReportArchive"]),
        new("crash-dumps", ["CrashDumps"]),
        new("chrome-cache", ["Google", "Chrome", "User Data", "Default", "Cache", "Cache_Data"]),
        new("edge-cache", ["Microsoft", "Edge", "User Data", "Default", "Cache", "Cache_Data"]),
        new("brave-cache", ["BraveSoftware", "Brave-Browser", "User Data", "Default", "Cache", "Cache_Data"]),
        new("yandex-cache", ["Yandex", "YandexBrowser", "User Data", "Default", "Cache", "Cache_Data"]),
        new("opera-cache", ["Opera Software", "Opera Stable", "Cache", "Cache_Data"]),
        new("opera-gx-cache", ["Opera Software", "Opera GX Stable", "Cache", "Cache_Data"]),
        new("epic-logs", ["EpicGamesLauncher", "Saved", "Logs"]),
        new("pip-http", ["pip", "Cache", "http-v2"]),
        new("nuget-http", ["NuGet", "v3-cache"])];
    private static readonly Rule[] GamingRules = [new("directx-user-shader-cache", ["D3DSCache"]),
        new("nvidia-user-dx-cache", ["NVIDIA", "DXCache"])];
    internal static IReadOnlyList<string> RuleIds => DeepRules.Concat(GamingRules).Select(x => x.Id).ToArray();

    public static CleanupAuditEntry[] Scan(CleanupAuditMode mode, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        return Scan(local, mode, token);
    }

    internal static CleanupAuditEntry[] Scan(string local, CleanupAuditMode mode, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(local)) throw new InvalidDataException("A profile directory is required.");
        string root = Path.GetFullPath(local);
        if (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(root)!).DriveType != DriveType.Fixed)
            throw new InvalidDataException("A fixed local drive is required.");
        var rules = mode switch
        {
            CleanupAuditMode.Deep => DeepRules,
            CleanupAuditMode.Gaming => GamingRules,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        var results = new List<CleanupAuditEntry>(rules.Length);
        foreach (var rule in rules)
        {
            token.ThrowIfCancellationRequested();
            string path = rule.RelativePath.Aggregate(root, Path.Combine);
            try
            {
                var report = DiskUsageScan.Scan(path, token, entryLimit: 4096);
                results.Add(new(rule.Id, CleanupAuditState.Available, report.Bytes, report.Files, report.Skipped, report.Limited));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                results.Add(new(rule.Id, CleanupAuditState.Missing, 0, 0, 0, false));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                results.Add(new(rule.Id, CleanupAuditState.Unavailable, 0, 0, 0, false));
            }
        }
        token.ThrowIfCancellationRequested();
        return results.ToArray();
    }
}
