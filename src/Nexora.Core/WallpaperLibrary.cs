using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Nexora.Core;

public sealed record WallpaperPng(byte[] Bytes, int Width, int Height);
public sealed record WallpaperEntry(string FileName, string Title, long Length);
public sealed record WallpaperImportOutcome(WallpaperEntry Entry, bool Added);

/// <summary>Local copies only. Never applies Windows wallpaper or changes the source file.</summary>
public sealed class WallpaperLibrary(string directory)
{
    public const int MaxFileBytes = 12 * 1024 * 1024;
    public const int MaxEntries = 128;
    public const long MaxLibraryBytes = 120L * 1024 * 1024;
    internal const int MaxSide = 8192;
    internal const long MaxPixels = 16_777_216;
    private static readonly uint[] CrcTable = BuildCrcTable();
    private readonly string root = Path.GetFullPath(directory);

    public static WallpaperPng ReadPng(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A local PNG file is required.");
        RequireLocal(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ReadPngData(stream);
    }

    private static WallpaperPng ReadPngData(FileStream stream)
    {
        if (stream.Length is < 57 or > MaxFileBytes) throw new InvalidDataException("PNG size is outside the limit.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("PNG changed during import.");
        return Parse(bytes);
    }

    private static WallpaperPng Parse(byte[] bytes)
    {
        ReadOnlySpan<byte> data = bytes;
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (bytes.Length is < 57 or > MaxFileBytes || !data[..8].SequenceEqual(signature))
            throw new InvalidDataException("Invalid PNG signature or size.");

        int offset = 8, width = 0, height = 0, chunks = 0, idat = 0;
        bool afterData = false;
        while (offset <= data.Length - 12 && ++chunks <= 8192)
        {
            uint payloadLength = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));
            if (payloadLength > (uint)(data.Length - offset - 12))
                throw new InvalidDataException("Truncated PNG chunk.");
            int length = (int)payloadLength;
            var kind = data.Slice(offset + 4, 4);
            var payload = data.Slice(offset + 8, length);
            var expectedCrc = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset + 8 + length, 4));
            if (Crc(data.Slice(offset + 4, length + 4)) != expectedCrc)
                throw new InvalidDataException("Invalid PNG checksum.");
            offset += 12 + length;

            if (chunks == 1)
            {
                if (!kind.SequenceEqual("IHDR"u8) || length != 13)
                    throw new InvalidDataException("PNG must start with IHDR.");
                uint rawWidth = BinaryPrimitives.ReadUInt32BigEndian(payload[..4]);
                uint rawHeight = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4, 4));
                if (rawWidth is 0 or > MaxSide || rawHeight is 0 or > MaxSide ||
                    (long)rawWidth * rawHeight > MaxPixels || payload[10] != 0 || payload[11] != 0 || payload[12] > 1)
                    throw new InvalidDataException("PNG dimensions or coding are unsupported.");
                width = (int)rawWidth;
                height = (int)rawHeight;
                continue;
            }

            if (kind.SequenceEqual("IHDR"u8) || kind.SequenceEqual("acTL"u8) ||
                kind.SequenceEqual("fcTL"u8) || kind.SequenceEqual("fdAT"u8))
                throw new InvalidDataException("Animated PNG and duplicate headers are not supported.");
            if (kind.SequenceEqual("IDAT"u8))
            {
                if (afterData) throw new InvalidDataException("PNG image data is not contiguous.");
                idat += length;
            }
            else if (kind.SequenceEqual("IEND"u8))
            {
                if (length == 0 && idat > 0 && offset == data.Length) return new(bytes, width, height);
                throw new InvalidDataException("Invalid end of PNG.");
            }
            else if (idat > 0) afterData = true;
        }
        throw new InvalidDataException("PNG chunks are incomplete or exceed the limit.");
    }

    public WallpaperEntry[] List()
    {
        RequireLocal(root, requireLeaf: false);
        if (!Directory.Exists(root)) return [];
        var files = Directory.EnumerateFiles(root, "*.png", SearchOption.TopDirectoryOnly).Take(193).ToArray();
        if (files.Length > 192) throw new InvalidDataException("Too many files in the local library.");
        return files.Select(static file => new FileInfo(file))
            .Where(info => TryName(info.Name, out _) &&
                (info.Attributes & FileAttributes.ReparsePoint) == 0 && info.Length is > 0 and <= MaxFileBytes)
            .Select(info => new WallpaperEntry(info.Name, GetTitle(info.Name), info.Length))
            .OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.FileName, StringComparer.Ordinal).ToArray();
    }

    public static WallpaperEntry[] FilterTitles(IEnumerable<WallpaperEntry> entries, string text)
    {
        string query = text.Trim();
        return entries.Where(entry => entry.Title.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    // Browse the visible result set without touching files or Windows wallpaper state.
    public static WallpaperEntry? StepPreview(WallpaperEntry[] visible, WallpaperEntry? current, bool forward)
    {
        if (visible.Length == 0) return null;
        int index = current is null ? -1 : Array.FindIndex(visible, e => e.FileName == current.FileName);
        if (index < 0) return forward ? visible[0] : visible[^1];
        if (visible.Length == 1) return null;
        int next = (index + (forward ? 1 : visible.Length - 1)) % visible.Length;
        return visible[next];
    }

    public WallpaperEntry Add(string sourceName, WallpaperPng image) => Import(sourceName, image).Entry;

    public WallpaperImportOutcome Import(string sourceName, WallpaperPng image)
    {
        var checkedImage = Parse(image.Bytes);
        if (image.Width != checkedImage.Width || image.Height != checkedImage.Height)
            throw new InvalidDataException("PNG metadata does not match.");
        string digest = Convert.ToHexString(SHA256.HashData(image.Bytes)).ToLowerInvariant();
        WallpaperEntry[] current = List();
        var existing = current.FirstOrDefault(e => e.FileName.EndsWith("--" + digest + ".png", StringComparison.Ordinal));
        if (existing is not null)
        {
            _ = Read(existing);
            return new(existing, Added: false);
        }
        if (current.Length >= MaxEntries || current.Sum(e => e.Length) + image.Bytes.Length > MaxLibraryBytes)
            throw new InvalidDataException("The wallpaper library is full.");
        string title = new string(Path.GetFileNameWithoutExtension(sourceName)
            .Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').Take(56).ToArray()).Trim(' ', '-', '_');
        if (title.Length == 0) title = "Изображение";
        // Prefixing ensures even a Windows reserved display name cannot be a reserved filename.
        string name = "wall-" + title + "--" + digest + ".png";
        Directory.CreateDirectory(root);
        RequireLocal(root);
        string temporary = Path.Combine(root, ".import-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(image.Bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, Path.Combine(root, name));
        }
        finally { File.Delete(temporary); }
        return new(new(name, title, checkedImage.Bytes.Length), Added: true);
    }

    public WallpaperPng Read(WallpaperEntry entry)
    {
        if (!TryName(entry.FileName, out string expected)) throw new InvalidDataException("Unknown wallpaper entry.");
        var png = ReadPng(Path.Combine(root, entry.FileName));
        if (!Convert.ToHexString(SHA256.HashData(png.Bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The local copy changed on disk.");
        return png;
    }

    // Keep write/delete sharing denied through the native consumer's read of the
    // verified managed file. No untrusted source path is passed to the desktop.
    public FileStream PinVerified(WallpaperEntry entry)
    {
        if (!TryName(entry.FileName, out string expected)) throw new InvalidDataException("Unknown wallpaper entry.");
        string path = Path.Combine(root, entry.FileName);
        RequireLocal(path);
        if (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
            throw new InvalidDataException("Applied wallpaper must reside on a fixed drive.");
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var png = ReadPngData(stream);
            if (!Convert.ToHexString(SHA256.HashData(png.Bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The local copy changed on disk.");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public void Remove(WallpaperEntry entry)
    {
        if (!TryName(entry.FileName, out _)) throw new InvalidDataException("Unknown wallpaper entry.");
        string path = Path.Combine(root, entry.FileName);
        RequireLocal(path);
        File.Delete(path);
    }

    private static string GetTitle(string name) => name.Substring(5, name.Length - 75);

    internal static bool IsManagedName(string name) => TryName(name, out _);

    private static bool TryName(string name, out string digest)
    {
        digest = "";
        if (name.Length is < 76 or > 131 || !name.StartsWith("wall-", StringComparison.Ordinal) ||
            !name.EndsWith(".png", StringComparison.Ordinal) || name.AsSpan(name.Length - 70, 2).SequenceEqual("--") == false)
            return false;
        string title = GetTitle(name);
        if (title.Any(c => !char.IsLetterOrDigit(c) && c is not (' ' or '-' or '_'))) return false;
        digest = name.Substring(name.Length - 68, 64);
        return digest.AsSpan().IndexOfAnyExcept("0123456789abcdef".AsSpan()) < 0;
    }

    internal static void RequireLocal(string path, bool requireLeaf = true)
    {
        string full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            string drive = Path.GetPathRoot(full) ?? "";
            if (drive.Length != 3 || drive[1] != ':' ||
                new DriveInfo(drive).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom))
                throw new InvalidDataException("Only local storage is accepted.");
        }
        bool leaf = true;
        for (string? part = full; part is not null; part = Path.GetDirectoryName(part), leaf = false)
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Links and hydrated placeholder paths are not accepted.");
            }
            catch (FileNotFoundException) when (!leaf || !requireLeaf) { }
            catch (DirectoryNotFoundException) when (!leaf || !requireLeaf) { }
        }
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in data) crc = CrcTable[(int)((crc ^ value) & 255)] ^ (crc >> 8);
        return ~crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (int i = 0; i < table.Length; i++)
        {
            uint crc = (uint)i;
            for (int bit = 0; bit < 8; bit++) crc = (crc & 1) == 0 ? crc >> 1 : 0xedb88320u ^ (crc >> 1);
            table[i] = crc;
        }
        return table;
    }
}
