using System.Security.Cryptography;
using System.Text.Json;

namespace Nexora.Core;

public sealed record ProjectInfo(string Title, string Author, string Description);
public sealed record ImportedVideo(ProjectInfo Info, string Path)
{
    public override string ToString() => Info.Author.Length == 0 ? Info.Title : $"{Info.Title} · {Info.Author}";
}

public sealed class WallpaperProjects(string profile)
{
    private readonly string root = Path.Combine(profile, "video-library-v1");
    private const int Capacity = 48;
    private static readonly JsonDocumentOptions Options = new() { AllowDuplicateProperties = false, MaxDepth = 32 };

    private static JsonDocument Read(string path)
    {
        WallpaperLibrary.RequireLocal(path);
        using var stream = File.OpenRead(path);
        WindowsLocalReadPath.Check(stream, path);
        if (stream.Length is < 2 or > 262144) throw new InvalidDataException();
        byte[] data = new byte[stream.Length];
        stream.ReadExactly(data);
        return JsonDocument.Parse(data, Options);
    }

    private static string Field(JsonElement obj, string name, int limit = 128)
    {
        if (!obj.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String) return "";
        string text = item.GetString()!;
        if (name == "type") return text.Length <= limit ? text : "";
        return new string(text.Take(limit).Where(c => !char.IsControl(c) && c is not (>= '\u202a' and <= '\u202e')).ToArray());
    }

    private static ProjectInfo Info(JsonElement obj) =>
        new(Field(obj, "title") is { Length: > 0 } title ? title : "MP4", Field(obj, "author"), Field(obj, "description", 1024));

    private static bool Rejected(Exception e) => e is IOException or UnauthorizedAccessException or
        InvalidDataException or JsonException or InvalidOperationException or ArgumentException or NotSupportedException;

    public static FileStream OpenLocalVideo(string path)
    {
        WallpaperLibrary.RequireLocal(path);
        return File.OpenRead(path);
    }

    public ImportedVideo[] List()
    {
        WallpaperLibrary.RequireLocal(root, false);
        if (!Directory.Exists(root)) return [];
        List<ImportedVideo> videos = [];
        foreach (var dir in Directory.EnumerateDirectories(root).Take(Capacity + 8))
        {
            if (Path.GetFileName(dir) is not { Length: 64 } id || !id.All(char.IsAsciiHexDigit)) continue;
            try
            {
                WallpaperLibrary.RequireLocal(dir);
                using var meta = Read(Path.Combine(dir, "info.json"));
                string path = Path.Combine(dir, "video.mp4");
                WallpaperLibrary.RequireLocal(path);
                videos.Add(new(Info(meta.RootElement), path));
            }
            catch (Exception e) when (Rejected(e)) { }
        }
        return videos.OrderBy(v => v.Info.Title).ToArray();
    }

    public string[] Import(string folder, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(folder)) throw new InvalidDataException();
        WallpaperLibrary.RequireLocal(folder);
        List<string> report = [];
        var dirs = File.Exists(Path.Combine(folder, "project.json")) ? new[] { folder } :
            Directory.EnumerateDirectories(folder).Take(129).ToArray();
        foreach (string dir in dirs.Take(128))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileName(dir);
            try
            {
                WallpaperLibrary.RequireLocal(dir);
                using var doc = Read(Path.Combine(dir, "project.json"));
                var obj = doc.RootElement;
                var info = Info(obj);
                string type = Field(obj, "type").ToLowerInvariant();
                string status = type switch
                {
                    "video" => CopyVideo(dir, obj, info, token),
                    "web" or "scene" => $"{type} пока не поддерживается",
                    _ => "тип заблокирован"
                };
                report.Add($"{info.Title} — {status}");
            }
            catch (Exception e) when (Rejected(e))
            {
                report.Add($"{name} — пропущено, проверь JSON, путь, формат MP4 и права доступа");
            }
        }
        if (dirs.Length > 128) report.Add("Проверены только первые 128 папок.");
        return report.ToArray();
    }

    public string ImportVideo(string path,CancellationToken token)=>ImportVideo(path,token,out _);
    internal string ImportVideo(string path, CancellationToken token,out string? newKey)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException();
        using var file = Mp4PreviewProbe.OpenVerified(path);
        return Publish(file, new ProjectInfo(Path.GetFileNameWithoutExtension(path), "", ""), token,out newKey);
    }

    private string CopyVideo(string dir, JsonElement obj, ProjectInfo info, CancellationToken token)
    {
        string file = obj.TryGetProperty("file", out var media) ? media.GetString() ?? "" : "";
        if (file.Length is 0 or > 240 || !file.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            return "путь или формат заблокирован";
        // Workshop projects may keep the video in a local media/ subdirectory.
        // Each component is accepted separately; no traversal, device paths, streams, or links.
        string[] parts = file.Replace('\\','/').Split('/');
        if (parts.Length > 4 || parts.Any(part => !AllowedComponent(part))) return "путь или формат заблокирован";
        string full = parts.Aggregate(dir, Path.Combine);
        using var clip = Mp4PreviewProbe.OpenVerified(full, requireFinalPath: true);
        return Publish(clip, info, token,out _);
    }

    private static bool AllowedComponent(string part)
    {
        if (part.Length is < 1 or > 120 || part.EndsWith('.') || part.EndsWith(' ') ||
            part.Any(c => char.IsControl(c) || "<>:\"|?*".Contains(c))) return false;
        string stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "" or "CON" or "NUL" or "AUX" or "PRN" or "CONIN$" or "CONOUT$") return false;
        return !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
            stem.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(stem[3]));
    }

    private string Publish(FileStream clip, ProjectInfo info, CancellationToken token,out string? newKey)
    {
        newKey=null;
        string id = Convert.ToHexString(SHA256.HashData(clip));
        clip.Position = 0;
        WallpaperLibrary.RequireLocal(root, false);
        Directory.CreateDirectory(root);
        WallpaperLibrary.RequireLocal(root);
        string target = Path.Combine(root, id);
        if (Directory.Exists(target)) return "дубликат";
        if (Directory.EnumerateDirectories(root).Take(Capacity).Count() >= Capacity) return "библиотека заполнена";
        token.ThrowIfCancellationRequested();
        Mp4PreviewProbe.RequireSpace(root, clip.Length);
        string stage = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        WallpaperLibrary.RequireLocal(stage);
        using (var output = File.Open(Path.Combine(stage, "video.mp4"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            clip.CopyTo(output, 65536);
        using (var meta = File.Open(Path.Combine(stage, "info.json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(meta, info, JsonSerializerOptions.Web);
        Directory.Move(stage, target);
        newKey=id;
        return "добавлено для предпросмотра";
    }
}
