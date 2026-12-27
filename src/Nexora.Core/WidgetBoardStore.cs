using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

public sealed record WidgetTile(Guid Id, string Kind, int Column, int Row, int Width, int Height, string? Note = null,
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WidgetChecklist? Checklist = null);
public sealed record WidgetBoard(int Schema, WidgetTile[] Tiles);

/// <summary>Local-only widget schema. This store has no provider, account, renderer or logging.</summary>
public sealed class WidgetBoardStore(string directory)
{
    public const int Columns = 12;
    public const int Rows = 64;
    public const int MaxTiles = 16;
    public const int MaxNoteLength = 2048;
    private const int MaxFileBytes = 256 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        MaxDepth = 12,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private readonly string root = Path.GetFullPath(directory);
    private string BoardPath => Path.Combine(root, "widget-board.json");

    public WidgetBoard Load()
    {
        RequireUnredirected(root);
        if (!File.Exists(BoardPath))
        {
            if (Directory.Exists(BoardPath)) throw new InvalidDataException("A board directory is not a board file.");
            return new(1, []);
        }
        if ((File.GetAttributes(BoardPath) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Redirected widget board files are not supported.");
        using var stream = new FileStream(BoardPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        long length = stream.Length;
        if (length is < 2 or > MaxFileBytes) throw new InvalidDataException("Widget board document size is invalid.");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Widget board changed during the read.");
        var board = JsonSerializer.Deserialize<WidgetBoard>(bytes, JsonOptions);
        Validate(board);
        return board!;
    }

    public void Save(WidgetBoard board)
    {
        Validate(board);
        // Refuse to overwrite a malformed or newer document. Recovery/import will be a separate explicit action.
        _ = Load();
        Directory.CreateDirectory(root);
        RequireUnredirected(root);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(board, JsonOptions);
        if (bytes.Length > MaxFileBytes) throw new InvalidDataException("Widget board exceeds local storage limits.");
        string staging = Path.Combine(root, ".widgets-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(staging, BoardPath, overwrite: true);
        }
        finally { File.Delete(staging); }
    }

    private static void Validate(WidgetBoard? board)
    {
        if (board is not { Schema: 1, Tiles.Length: <= MaxTiles })
            throw new InvalidDataException("Unsupported widget board schema.");
        var ids = new HashSet<Guid>();
        var occupied = new bool[Columns, Rows];
        foreach (var tile in board.Tiles)
        {
            if (tile is null || tile.Id == Guid.Empty || !ids.Add(tile.Id) ||
                tile.Kind is not ("clock" or "note" or "calendar" or "memory" or "timer" or "checklist") || tile.Width is < 2 or > Columns ||
                tile.Height is < 1 or > Rows || tile.Column < 0 || tile.Row < 0 ||
                tile.Column > Columns - tile.Width || tile.Row > Rows - tile.Height ||
                (tile.Kind != "note" && tile.Note is not null) ||
                (tile.Kind == "note" && !ValidNote(tile.Note)) ||
                (tile.Kind == "checklist") != (tile.Checklist is not null))
                throw new InvalidDataException("Invalid widget tile.");
            for (int x = tile.Column; x < tile.Column + tile.Width; x++)
            for (int y = tile.Row; y < tile.Row + tile.Height; y++)
            {
                if (occupied[x, y]) throw new InvalidDataException("Widget tiles overlap.");
                occupied[x, y] = true;
            }
        }
    }

    private static bool ValidNote(string? text)
    {
        if (text is null || text.Length > MaxNoteLength || text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
            return false;
        try { _ = StrictUtf8.GetByteCount(text); return true; }
        catch (EncoderFallbackException) { return false; }
    }

    internal static void RequireUnredirected(string directory)
    {
        if (OperatingSystem.IsWindows() && (directory.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(directory)!).DriveType != DriveType.Fixed))
            throw new InvalidDataException("Widget storage requires a fixed local drive.");
        for (DirectoryInfo? part = new(directory); part is not null; part = part.Parent)
            if (part.Exists && (part.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Redirected widget storage directories are not supported.");
    }
}
