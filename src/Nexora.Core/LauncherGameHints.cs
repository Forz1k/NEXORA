using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nexora.Core;

public enum GameLauncher { Steam, Epic, Gog }
public sealed record LauncherGameHint(string Name, string? Folder, string? Executable);

/// <summary>Best-effort hints from an explicitly selected local manifest folder. Never executes manifests or launch arguments.</summary>
public static partial class LauncherGameHints
{
    private const int FileLimit = 256 * 1024;

    public static LauncherGameHint[] Scan(string root, GameLauncher launcher)
    {
        if (!Path.IsPathFullyQualified(root) || !Enum.IsDefined(launcher)) throw new InvalidDataException();
        WallpaperLibrary.RequireLocal(root);
        var hints = new List<LauncherGameHint>();
        foreach (var path in Directory.EnumerateFiles(root).Take(2048).Where(p => Matches(Path.GetFileName(p), launcher)).Take(128))
        {
            try
            {
                WallpaperLibrary.RequireLocal(path);
                using var input = File.OpenRead(path);
                if (input.Length is <= 0 or > FileLimit) continue;
                var bytes = new byte[(int)input.Length];
                input.ReadExactly(bytes);
                LauncherGameHint? hint = launcher switch
                {
                    GameLauncher.Steam => Steam(Encoding.UTF8.GetString(bytes), root),
                    GameLauncher.Epic => ReadJson(bytes, root, epic: true),
                    _ => ReadJson(bytes, root, epic: false)
                };
                if (hint != null) hints.Add(hint);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                JsonException or ArgumentException or RegexMatchTimeoutException) { }
        }
        return hints.Distinct().OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static bool Matches(string name, GameLauncher launcher) => launcher switch
    {
        GameLauncher.Steam => name.StartsWith("appmanifest_", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".acf", StringComparison.OrdinalIgnoreCase),
        GameLauncher.Epic => name.EndsWith(".item", StringComparison.OrdinalIgnoreCase),
        GameLauncher.Gog => name.StartsWith("goggame-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".info", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    [GeneratedRegex(@"(?im)^\s*""(name|installdir)""[ \t]+""([^""\r\n]{1,180})""[ \t]*\r?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex SteamFields();

    private static LauncherGameHint? Steam(string document, string root)
    {
        var fields = SteamFields().Matches(document).GroupBy(x => x.Groups[1].Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count() == 1 ? g.First().Groups[2].Value : null, StringComparer.OrdinalIgnoreCase);
        var name = CleanName(fields.GetValueOrDefault("name"));
        string? install = fields.GetValueOrDefault("installdir");
        if (name == null || !SafeLeaf(install)) return null;
        return new(name, Path.Combine(root, "common", install!), null);
    }

    private static LauncherGameHint? ReadJson(byte[] bytes, string root, bool epic)
    {
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        var item = doc.RootElement;
        string? name = CleanName(Text(item, epic ? "DisplayName" : "name"));
        if (name == null) return null;
        if (epic)
        {
            string? hint = Text(item, "InstallLocation");
            string? folder = hint != null && Path.IsPathFullyQualified(hint) ? Path.GetFullPath(hint) : null;
            return new(name, folder, SafeExecutable(folder, Text(item, "LaunchExecutable")));
        }
        string? executable = null;
        if (Field(item, "playTasks") is { ValueKind: JsonValueKind.Array } tasks)
        {
            var primary = tasks.EnumerateArray().Where(task => Field(task, "isPrimary") is { ValueKind: JsonValueKind.True } &&
                string.Equals(Text(task, "type"), "File", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (primary.Length == 1) executable = SafeExecutable(root, Text(primary[0], "path"));
        }
        return new(name, root, executable);
    }

    private static JsonElement? Field(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        var matches = element.EnumerateObject().Where(p => p.NameEquals(name)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].Value : null;
    }

    private static string? Text(JsonElement element, string name) =>
        Field(element, name) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    private static string? CleanName(string? name)
    {
        if (name == null) return null;
        name = name.Trim();
        return name.Length is > 0 and <= 120 && !name.Any(char.IsControl) ? name : null;
    }

    private static bool SafeLeaf(string? leaf) =>
        !string.IsNullOrWhiteSpace(leaf) && leaf is not ("." or "..") && leaf.Length <= 180 &&
        leaf.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) < 0 && !leaf.Any(char.IsControl) &&
        !leaf.EndsWith(' ') && !leaf.EndsWith('.');

    private static string? SafeExecutable(string? directory, string? relative)
    {
        if (directory == null || string.IsNullOrEmpty(relative) || relative.Length > 300 ||
            !relative.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = relative.Split(['/', '\\']);
        return parts.All(SafeLeaf) ? Path.Combine(directory, Path.Combine(parts)) : null;
    }
}
