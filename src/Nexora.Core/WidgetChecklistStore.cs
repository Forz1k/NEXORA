using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

public sealed record WidgetChecklistItem([property: JsonRequired] Guid Id,
    [property: JsonRequired] string Title, [property: JsonRequired] bool Done);

/// <summary>Local-only checklist, independent of geometry, notes and presets.</summary>
public sealed class WidgetChecklistStore(string directory)
{
    public const int Limit = 16;
    public const int TitleLimit = 96;
    private const int ByteLimit = 16 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonSerializerOptions Options = new()
    {
        MaxDepth = 5, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private sealed record Document([property: JsonRequired] int Schema,
        [property: JsonRequired] WidgetChecklistItem[] Items);
    private readonly string root = Path.GetFullPath(directory);
    private string ChecklistPath => Path.Combine(root, "checklist-v1.json");

    public WidgetChecklistItem[] Load()
    {
        WidgetBoardStore.RequireUnredirected(root);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(ChecklistPath); }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("Invalid checklist file.");
        using var stream = File.Open(ChecklistPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        long length = stream.Length;
        if (length is < 2 or > ByteLimit) throw new InvalidDataException("Checklist size is invalid.");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Checklist changed during the read.");
        var document = JsonSerializer.Deserialize<Document>(bytes, Options);
        if (document is not { Schema: 1 }) throw new InvalidDataException("Unsupported checklist schema.");
        Validate(document.Items);
        return document.Items;
    }

    public bool TrySave(WidgetChecklistItem[] expected, WidgetChecklistItem[] next)
    {
        Validate(next);
        if (!Load().SequenceEqual(expected)) return false;
        Directory.CreateDirectory(root);
        WidgetBoardStore.RequireUnredirected(root);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, next), Options);
        if (bytes.Length > ByteLimit) throw new InvalidDataException("Checklist exceeds storage limits.");
        string staging = Path.Combine(root, ".checklist-" + Guid.NewGuid().ToString("N"));
        bool stagingCreated = false;
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stagingCreated = true;
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(staging, ChecklistPath, overwrite: true);
        }
        finally { if (stagingCreated) File.Delete(staging); }
        return true;
    }

    public static bool IsValidTitle(string? title)
    {
        if (title is null || title.Length is 0 or > TitleLimit || title.Trim() != title || title.Any(char.IsControl))
            return false;
        try { _ = StrictUtf8.GetByteCount(title); return true; }
        catch (EncoderFallbackException) { return false; }
    }

    private static void Validate(WidgetChecklistItem[]? items)
    {
        if (items is not { Length: <= Limit }) throw new InvalidDataException("Invalid checklist count.");
        var ids = new HashSet<Guid>();
        foreach (var item in items)
            if (item is null || item.Id == Guid.Empty || !ids.Add(item.Id) || !IsValidTitle(item.Title))
                throw new InvalidDataException("Invalid checklist item.");
    }
}
