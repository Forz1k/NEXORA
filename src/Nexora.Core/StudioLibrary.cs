using System.Security.Cryptography;
using System.Text.Json;

namespace Nexora.Core;

public sealed record StudioItem(string Key, string Title, string Kind, long Bytes,
    WallpaperEntry? Picture = null, ImportedVideo? Video = null, string? Animation = null)
{
    public string Author => Video?.Info.Author ?? "";
    public string Description => Video?.Info.Description ?? "";
    public bool Matches(string query) =>
        $"{Title} {Author} {Description} {Kind}".Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);
}

public sealed record StudioChoice(bool Favorite = false, int Fit = 0, double Speed = 1, bool Hidden = false,
    WallpaperQuality Quality = WallpaperQuality.Ultra, int CustomSize = 1080, int CustomRate = 30, string Collection = "");

public static class WallpaperCollections
{
    // One library-wide label per item. Never use a label as a path or a display-specific choice.
    public const int Limit = 32;
    public static bool TryNormalize(string? value, out string name)
    {
        name = (value ?? "").Trim();
        return name.Length <= Limit && name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_');
    }

    public static string[] Names(IEnumerable<StudioItem> items, IReadOnlyDictionary<string, StudioChoice> choices) =>
        items.Select(item => choices.TryGetValue(item.Key, out var c) && !c.Hidden ? c.Collection : "")
            .Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase).ToArray();

    public static Dictionary<string, StudioChoice>? Rename(IReadOnlyDictionary<string, StudioChoice> choices,
        string source, string requested, out string destination)
    {
        if (!TryNormalize(requested, out destination) || destination.Length == 0 || source.Length == 0) return null;
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        string name = destination;
        // A case-only correction is fine; merging two different collections must not be implicit.
        if (!Same(source, name) && choices.Values.Any(c => Same(c.Collection, name))) return null;
        var next = new Dictionary<string, StudioChoice>(choices);
        bool changed = false;
        foreach (var (key, value) in choices)
        {
            if (!Same(value.Collection, source) || value.Collection == name) continue;
            next[key] = value with { Collection = name };
            changed = true;
        }
        return changed ? next : null;
    }

    public static bool Includes(StudioItem item, StudioChoice choice, string? selected, string query) =>
        (string.IsNullOrEmpty(selected) || selected.Equals(choice.Collection, StringComparison.OrdinalIgnoreCase)) &&
        (item.Matches(query) || choice.Collection.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase));
}

public sealed class StudioLibrary(string profile)
{
    private string GifRoot => Path.Combine(profile, "gif-library-v1");
    private string Choices => Path.Combine(profile, "gallery-v1.json");

    public StudioItem[] List(IEnumerable<WallpaperEntry> pictures, IEnumerable<ImportedVideo> videos)
    {
        var items = pictures.Select(p => new StudioItem(p.FileName, p.Title, "PNG", p.Length, Picture: p)).ToList();
        foreach (var video in videos)
        {
            var file = new FileInfo(video.Path);
            if (file.Exists) items.Add(new(file.Directory!.Name, video.Info.Title, "MP4", file.Length, Video: video));
        }
        WallpaperLibrary.RequireLocal(GifRoot, false);
        if (Directory.Exists(GifRoot))
        {
            foreach (string path in Directory.EnumerateFiles(GifRoot, "gif-*.gif").Take(48))
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length is <= 0 or > 8388608 || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    file.Name.Length is < 75 or > 130 || file.Name[^70..^68] != "--" || !file.Name[^68..^4].All(char.IsAsciiHexDigit)) continue;
                items.Add(new(file.Name, file.Name[4..^70], "GIF", file.Length, Animation: path));
            }
        }
        return items.ToArray();
    }

    // Independent worker accepts exactly one import-name/content SHA in the
    // fixed local directory. Do not select a duplicate or enumerate unbounded
    // files. The caller pins the directory and verifies the actual file handle.
    internal string FindImportedGif(string hash)
    {
        if(hash is not {Length:64} || !hash.All(c=>char.IsAsciiDigit(c)||c is >= 'A' and <= 'F'))
            throw new InvalidDataException("Invalid GIF content identity.");
        WallpaperLibrary.RequireLocal(GifRoot);
        string suffix="--"+hash+".gif";
        string[] entries=Directory.EnumerateFileSystemEntries(GifRoot).Take(49).ToArray();
        if(entries.Length>48)throw new InvalidDataException("GIF library limit.");
        var matches=entries.Where(path=>
        {
            string name=Path.GetFileName(path);
            if(!name.StartsWith("gif-",StringComparison.Ordinal) || !name.EndsWith(suffix,StringComparison.Ordinal) ||
                name.Length is <75 or >130) return false;
            string title=name[4..^70];
            return title.Length is >0 and <=56 && title.All(c=>char.IsLetterOrDigit(c)||c==' ');
        }).ToArray();
        if(matches.Length!=1)throw new InvalidDataException("GIF selection missing or ambiguous.");
        WallpaperLibrary.RequireLocal(matches[0]);
        return matches[0];
    }

    public static GifPreviewSource ReadAnimation(string path)
    {
        var source = GifPreviewProbe.Read(path);
        if (!Path.GetFileName(path).EndsWith("--" + Convert.ToHexString(SHA256.HashData(source.Bytes)) + ".gif", StringComparison.Ordinal))
            throw new InvalidDataException("Animation changed.");
        return source;
    }

    public bool AddGif(string path, Action<GifPreviewSource>? validate = null)=>AddGif(path,validate,out _);
    internal bool AddGif(string path,Action<GifPreviewSource>? validate,out string? newKey)
    {
        newKey=null;
        var source = GifPreviewProbe.Read(path);
        validate?.Invoke(source);
        string suffix = "--" + Convert.ToHexString(SHA256.HashData(source.Bytes)) + ".gif";
        WallpaperLibrary.RequireLocal(GifRoot, false);
        Directory.CreateDirectory(GifRoot);
        WallpaperLibrary.RequireLocal(GifRoot);
        var existing = Directory.EnumerateFiles(GifRoot).Take(49).ToArray();
        if (existing.Any(x => x.EndsWith(suffix, StringComparison.Ordinal))) return false;
        if (existing.Length >= 48) throw new InvalidDataException("GIF limit.");
        string name = new(Path.GetFileNameWithoutExtension(path).Where(c => char.IsLetterOrDigit(c) || c == ' ').Take(56).ToArray());
        var temp = Path.Combine(GifRoot, Guid.NewGuid().ToString("N"));
        using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.Write(source.Bytes);
        string key="gif-" + (name.Length == 0 ? "GIF" : name) + suffix;
        File.Move(temp,Path.Combine(GifRoot,key));newKey=key;
        return true;
    }

    public Dictionary<string, StudioChoice> ReadChoices()
    {
        WallpaperLibrary.RequireLocal(Choices, false);
        if (!File.Exists(Choices)) return [];
        using var file = File.OpenRead(Choices);
        if (file.Length is <= 0 or > 262144) throw new InvalidDataException();
        var choices = JsonSerializer.Deserialize<Dictionary<string, StudioChoice>>(file,
            new JsonSerializerOptions { AllowDuplicateProperties = false }) ?? throw new InvalidDataException();
        ValidateChoices(choices);
        return choices;
    }

    private static void ValidateChoices(Dictionary<string, StudioChoice> choices)
    {
        if (choices.Any(x => x.Value == null || x.Key.Length > 300 || !WallpaperCollections.TryNormalize(x.Value.Collection, out string label) ||
            label != x.Value.Collection || x.Value.Fit is < 0 or > 2 ||
            !double.IsFinite(x.Value.Speed) || x.Value.Speed is < 0.5 or > 2 ||
            !Enum.IsDefined(x.Value.Quality) || !WallpaperPlaybackLimits.IsCustomSize(x.Value.CustomSize) ||
            !WallpaperPlaybackLimits.IsCustomRate(x.Value.CustomRate))) throw new InvalidDataException();
    }

    // Unconditional replacement is for import/test setup. Studio UI edits use compare-and-save.
    public void SaveChoices(Dictionary<string, StudioChoice> choices) => SaveChoicesCore(null, choices);

    public bool TrySaveChoices(IReadOnlyDictionary<string, StudioChoice> expected, Dictionary<string, StudioChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return SaveChoicesCore(expected, choices);
    }

    private bool SaveChoicesCore(IReadOnlyDictionary<string, StudioChoice>? expected, Dictionary<string, StudioChoice> choices)
    {
        ValidateChoices(choices);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(choices);
        if (bytes.Length > 262144) throw new InvalidDataException();
        string destination = Choices, guard = destination + ".lock";
        WallpaperLibrary.RequireLocal(destination, false);
        WallpaperLibrary.RequireLocal(guard, false);
        Directory.CreateDirectory(profile);
        // Keep this small guard file on disk: deleting/recreating it creates two lock identities.
        // Lock contention fails promptly instead of blocking Studio's UI thread.
        using var writer = File.Open(guard, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (expected is not null)
        {
            var current = ReadChoices();
            if (current.Count != expected.Count ||
                expected.Any(pair => !current.TryGetValue(pair.Key, out var saved) || saved != pair.Value)) return false;
        }
        string temp = destination + Guid.NewGuid().ToString("N");
        bool created = false;
        try
        {
            using (var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                file.Write(bytes);
            }
            File.Move(temp, destination, true);
            created = false;
            return true;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
