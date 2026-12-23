using System.Text.Json;

namespace Nexora.Core;

public sealed record WallpaperAssignment(string DisplayId, string FileName);

/// <summary>Draft assignments only. No desktop API is used and no source path is stored.</summary>
public sealed class WallpaperAssignmentStore(string directory)
{
    public sealed record Document(int Schema, WallpaperAssignment[] Assignments);
    private readonly string root = Path.GetFullPath(directory);
    private string PlanPath => Path.Combine(root, "wallpaper-plan.json");

    public WallpaperAssignment[] Load()
    {
        WallpaperLibrary.RequireLocal(PlanPath, requireLeaf: false);
        if (!File.Exists(PlanPath)) return [];
        using var stream = new FileStream(PlanPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 2 or > 32768) throw new InvalidDataException("Wallpaper plan size is invalid.");
        var doc = JsonSerializer.Deserialize<Document>(stream);
        if (doc is not { Schema: 1, Assignments.Length: <= 32 } || doc.Assignments.Any(a => a is null || !Valid(a)) ||
            doc.Assignments.Select(a => a.DisplayId).Distinct(StringComparer.Ordinal).Count() != doc.Assignments.Length)
            throw new InvalidDataException("Invalid or unsupported wallpaper plan.");
        return doc.Assignments;
    }

    public void Set(string displayId, string? fileName)
    {
        var existing = Load();
        if (!ValidId(displayId)) throw new InvalidDataException("Invalid display identity.");
        var entries = existing.Where(a => a.DisplayId != displayId).ToList();
        if (fileName is not null)
        {
            var assignment = new WallpaperAssignment(displayId, fileName);
            if (!Valid(assignment) || entries.Count >= 32) throw new InvalidDataException("Invalid or full wallpaper plan.");
            entries.Add(assignment);
        }
        if (fileName is null && entries.Count == existing.Length) return;
        Save(entries);
    }

    public void RemoveDetached(IReadOnlyCollection<string> active)
    {
        if (active.Count == 0 || active.Any(id => !ValidId(id)))
            throw new InvalidDataException("Cannot clear detached plans without a known display inventory.");
        var existing = Load();
        var keep = existing.Where(a => active.Contains(a.DisplayId, StringComparer.Ordinal)).ToArray();
        if (keep.Length != existing.Length) Save(keep);
    }

    private void Save(IEnumerable<WallpaperAssignment> entries)
    {
        Directory.CreateDirectory(root);
        WallpaperLibrary.RequireLocal(root);
        string temporary = Path.Combine(root, ".plan-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new Document(1, entries.OrderBy(a => a.DisplayId, StringComparer.Ordinal).ToArray()));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, PlanPath, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static bool ValidId(string? id) => id is { Length: > 0 and <= 512 } && !id.StartsWith('@') && !id.Any(char.IsControl);
    private static bool Valid(WallpaperAssignment a) =>
        ValidId(a.DisplayId) && a.FileName is { Length: > 0 } && WallpaperLibrary.IsManagedName(a.FileName);
}
