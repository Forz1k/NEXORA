using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nexora.Core;

public enum GameLauncher { Steam, Epic, Gog, Xbox, Riot, Ea, Ubisoft, Custom }
public sealed record LauncherGameHint(string Name, string? Folder, string? Executable);

/// <summary>Best-effort hints from an explicitly selected local manifest folder. Never executes manifests or launch arguments.</summary>
public static partial class LauncherGameHints
{
    private const int FileLimit = 256 * 1024;

    public static LauncherGameHint[] Scan(string root, GameLauncher launcher)
    {
        if (!Path.IsPathFullyQualified(root) || !Enum.IsDefined(launcher)) throw new InvalidDataException();
        WallpaperLibrary.RequireLocal(root);
        // These are opt-in per-install directories, never a scan of all disks/WindowsApps.
        if (launcher == GameLauncher.Riot) {
            var exe = Path.Combine(root,"ShooterGame","Binaries","Win64","VALORANT-Win64-Shipping.exe");
            WallpaperLibrary.RequireLocal(exe, false);
            return File.Exists(exe) ? [new("VALORANT",root,exe)] : [];
        }
        if (launcher is GameLauncher.Ea or GameLauncher.Ubisoft or GameLauncher.Custom) {
            // No qualified vendor launch manifest: do not infer publisher, game ID, protocol URL or
            // launch parameters. Present available file names only and still require explicit confirmation.
            return Directory.EnumerateFiles(root).Take(2048).Where(f=>SafeLeaf(Path.GetFileName(f)) &&
                f.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) && !GamingExecutableCatalog.IsInfrastructure(f))
                .Take(128).Where(f=>{try{WallpaperLibrary.RequireLocal(f);return true;}
                    catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException){return false;}})
                .Select(f=>new LauncherGameHint(Path.GetFileNameWithoutExtension(f),root,f))
                .OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        }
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
                    GameLauncher.Gog => ReadJson(bytes, root, epic: false),
                    GameLauncher.Xbox => Xbox(bytes,root),
                    _ => null
                };
                if (hint != null) hints.Add(hint);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                JsonException or XmlException or ArgumentException or RegexMatchTimeoutException) { }
        }
        return hints.Distinct().OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static bool Matches(string name, GameLauncher launcher) => launcher switch
    {
        GameLauncher.Steam => name.StartsWith("appmanifest_", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".acf", StringComparison.OrdinalIgnoreCase),
        GameLauncher.Epic => name.EndsWith(".item", StringComparison.OrdinalIgnoreCase),
        GameLauncher.Gog => name.StartsWith("goggame-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".info", StringComparison.OrdinalIgnoreCase),
        GameLauncher.Xbox => name.Equals("MicrosoftGame.config",StringComparison.OrdinalIgnoreCase),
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

    private static LauncherGameHint? Xbox(byte[] bytes,string root)
    {
        using var buffer = new MemoryStream(bytes, writable:false);
        using var reader = XmlReader.Create(buffer,new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,
            XmlResolver=null,MaxCharactersInDocument=FileLimit });
        var game=XDocument.Load(reader).Root;
        if(game?.Name!="Game")return null;
        var lists=game.Elements("ExecutableList").Take(2).ToArray();
        if(lists.Length!=1)return null;
        var exes=lists[0].Elements("Executable").Take(2).ToArray();
        string? path=exes.Length==1?SafeExecutable(root,(string?)exes[0].Attribute("Name")):null;
        if(path!=null&&GamingExecutableCatalog.IsInfrastructure(path))path=null;
        // A resource URI is not a localized display name; never resolve external strings.
        string? name=CleanName((string?)game.Element("ShellVisuals")?.Attribute("DefaultDisplayName"));
        if(name?.StartsWith("ms-resource:",StringComparison.OrdinalIgnoreCase)==true)name=null;
        name??=CleanName((string?)game.Element("Identity")?.Attribute("Name"));
        return name==null?null:new(name,root,path);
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
        !leaf.EndsWith(' ') && !leaf.EndsWith('.') && !DeviceName(leaf);
    private static bool DeviceName(string name){
        var stem=name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "AUX" or "PRN" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length==4 && (stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal)) &&
            "0123456789¹²³".Contains(stem[3]);
    }

    private static string? SafeExecutable(string? directory, string? relative)
    {
        if (directory == null || string.IsNullOrEmpty(relative) || relative.Length > 300 ||
            !relative.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = relative.Split(['/', '\\']);
        return parts.All(SafeLeaf) && !GamingExecutableCatalog.IsInfrastructure(parts[^1]) ? Path.Combine(directory, Path.Combine(parts)) : null;
    }
}
