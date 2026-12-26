using System.Buffers.Binary;

namespace Nexora.Core;

public enum StillWallpaperKind { WebP, Bmp }
public sealed class UnsupportedStillWallpaperException(string message) : NotSupportedException(message);

/// <summary>Strict, bounded preflight for new static formats. No native codec or filesystem writes.</summary>
public sealed record StillWallpaperSource(StillWallpaperKind Kind, byte[] Bytes, int Width, int Height)
{
    public static StillWallpaperSource Read(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("A fully qualified local image is required.");
        string full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows() && full.AsSpan((Path.GetPathRoot(full) ?? "").Length).Contains(':'))
            throw new InvalidDataException("Alternate streams are not accepted.");
        string extension = Path.GetExtension(full);
        StillWallpaperKind kind = extension.Equals(".webp", StringComparison.OrdinalIgnoreCase) ? StillWallpaperKind.WebP :
            extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase) ? StillWallpaperKind.Bmp :
            throw new UnsupportedStillWallpaperException("Only still WebP or BMP is supported here.");
        WallpaperLibrary.RequireLocal(full);
        using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
        WindowsLocalReadPath.Check(stream, full);
        if (stream.Length is < 20 or > WallpaperLibrary.MaxFileBytes)
            throw new InvalidDataException("Original image size is outside the limit.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Image changed during import.");
        token.ThrowIfCancellationRequested();
        var (width, height) = kind == StillWallpaperKind.WebP ? Webp(bytes) : Bmp(bytes);
        return new(kind, bytes, width, height);
    }

    private static void Dimensions(int width, int height)
    {
        if (width is <= 0 or > WallpaperLibrary.MaxSide || height is <= 0 or > WallpaperLibrary.MaxSide ||
            (long)width * height > WallpaperLibrary.MaxPixels)
            throw new InvalidDataException("Image dimensions exceed the wallpaper limits.");
    }

    private static int Int24(ReadOnlySpan<byte> b) => b[0] | b[1] << 8 | b[2] << 16;

    private static (int Width, int Height) Webp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 20 || !data[..4].SequenceEqual("RIFF"u8) ||
            !data.Slice(8, 4).SequenceEqual("WEBP"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4)) != data.Length - 8)
            throw new InvalidDataException("Invalid WebP container or length.");
        int offset = 12, canvasWidth = 0, canvasHeight = 0, width = 0, height = 0, chunks = 0;
        bool extended = false, alphaFlag = false, alphaChunk = false, image = false;
        while (offset < data.Length)
        {
            if (++chunks > 3 || data.Length - offset < 8) throw new InvalidDataException("WebP chunks exceed the still-image bounds.");
            ReadOnlySpan<byte> tag = data.Slice(offset, 4);
            uint rawLength = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
            offset += 8;
            if (rawLength > data.Length - offset) throw new InvalidDataException("Truncated WebP chunk.");
            int length = (int)rawLength;
            ReadOnlySpan<byte> payload = data.Slice(offset, length);
            offset += length;
            if ((length & 1) != 0)
            {
                if (offset >= data.Length || data[offset++] != 0) throw new InvalidDataException("Invalid WebP padding.");
            }
            if (tag.SequenceEqual("ANIM"u8) || tag.SequenceEqual("ANMF"u8))
                throw new UnsupportedStillWallpaperException("Animated WebP is not supported.");
            if (tag.SequenceEqual("ICCP"u8) || tag.SequenceEqual("EXIF"u8) || tag.SequenceEqual("XMP "u8))
                throw new UnsupportedStillWallpaperException("Metadata-bearing WebP is not in the supported still subset.");
            if (tag.SequenceEqual("VP8X"u8))
            {
                if (chunks != 1 || length != 10) throw new InvalidDataException("Invalid extended WebP header.");
                byte flags = payload[0];
                if ((flags & 2) != 0) throw new UnsupportedStillWallpaperException("Animated WebP is not supported.");
                if ((flags & 0x2c) != 0) throw new UnsupportedStillWallpaperException("Metadata-bearing WebP is not supported.");
                if ((flags & ~0x10) != 0 || payload[1] != 0 || payload[2] != 0 || payload[3] != 0)
                    throw new InvalidDataException("Reserved WebP bits are set.");
                extended = true; alphaFlag = (flags & 0x10) != 0;
                canvasWidth = Int24(payload.Slice(4, 3)) + 1; canvasHeight = Int24(payload.Slice(7, 3)) + 1;
                Dimensions(canvasWidth, canvasHeight);
            }
            else if (tag.SequenceEqual("ALPH"u8))
            {
                if (!extended || !alphaFlag || alphaChunk || image || length < 2)
                    throw new InvalidDataException("Invalid WebP alpha chunk order.");
                int compression = payload[0] & 3, preprocessing = (payload[0] >> 4) & 3;
                if (compression > 1 || preprocessing > 1 || (payload[0] & 0xc0) != 0 ||
                    (compression == 0 && length != 1L + (long)canvasWidth * canvasHeight))
                    throw new InvalidDataException("Invalid WebP alpha chunk.");
                alphaChunk = true;
            }
            else if (tag.SequenceEqual("VP8 "u8))
            {
                if (image || length < 11 || !payload.Slice(3, 3).SequenceEqual(new byte[] { 0x9d, 0x01, 0x2a }))
                    throw new InvalidDataException("Invalid WebP key frame.");
                int frameTag = Int24(payload);
                if ((frameTag & 1) != 0 || ((frameTag >> 1) & 7) > 3 || (frameTag & 16) == 0 ||
                    (frameTag >> 5) <= 0 || (frameTag >> 5) > length - 10)
                    throw new InvalidDataException("Invalid VP8 frame partition.");
                int packedWidth = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2));
                int packedHeight = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2));
                if ((packedWidth & 0xc000) != 0 || (packedHeight & 0xc000) != 0)
                    throw new UnsupportedStillWallpaperException("Scaled VP8 headers are not supported.");
                width = packedWidth & 0x3fff; height = packedHeight & 0x3fff;
                if (alphaFlag != alphaChunk) throw new InvalidDataException("WebP alpha flag and chunk disagree.");
                image = true;
            }
            else if (tag.SequenceEqual("VP8L"u8))
            {
                if (image || alphaChunk || length < 6 || payload[0] != 0x2f)
                    throw new InvalidDataException("Invalid lossless WebP header.");
                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(1, 4));
                if ((bits >> 29) != 0) throw new UnsupportedStillWallpaperException("Unsupported VP8L version.");
                if (extended && !alphaFlag && (bits & (1u << 28)) != 0)
                    throw new InvalidDataException("WebP alpha hint disagrees with the extended header.");
                width = (int)(bits & 0x3fff) + 1; height = (int)((bits >> 14) & 0x3fff) + 1;
                image = true;
            }
            else throw new UnsupportedStillWallpaperException("Unsupported WebP chunk.");
            if (image)
            {
                Dimensions(width, height);
                if ((extended && (width != canvasWidth || height != canvasHeight)) || offset != data.Length)
                    throw new InvalidDataException("WebP canvas or trailing chunks disagree.");
            }
        }
        if (!image) throw new InvalidDataException("No complete WebP image.");
        return (width, height);
    }

    // Deliberately narrow uncompressed 24-bit BITMAPINFOHEADER. No palette, metadata,
    // RLE, color-profile extensions, bitfields, nested JPEG/PNG or trailing bytes.
    private static (int Width, int Height) Bmp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 54 || !data[..2].SequenceEqual("BM"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(2, 4)) != data.Length ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(6, 4)) != 0)
            throw new InvalidDataException("Invalid BMP header or length.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(10, 4)) != 54 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(14, 4)) != 40 ||
            BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(26, 2)) != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(28, 2)) != 24 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(30, 4)) != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(46, 4)) != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(50, 4)) != 0)
            throw new UnsupportedStillWallpaperException("Only plain uncompressed 24-bit BMP is supported.");
        int width = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(18, 4));
        int signedHeight = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(22, 4));
        if (signedHeight == int.MinValue) throw new InvalidDataException("Invalid BMP height.");
        int height = Math.Abs(signedHeight);
        Dimensions(width, height);
        long row = ((long)width * 3 + 3) & ~3L;
        long pixelBytes = row * height;
        uint declared = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(34, 4));
        if (pixelBytes + 54 != data.Length || (declared != 0 && declared != pixelBytes))
            throw new InvalidDataException("BMP pixel data does not match padded rows.");
        return (width, height);
    }
}
