using System.Buffers.Binary;

namespace Nexora.Core;

public sealed record GifPreviewSource(byte[] Bytes, int Width, int Height, int[] FrameMilliseconds);

/// <summary>Offline GIF preflight, before a native decoder sees the byte stream.</summary>
public static class GifPreviewProbe
{
    internal const int MaximumEncodedBytes = 8 * 1024 * 1024;
    private const int MaxFrames = 120;
    private const long MaxDecodedPixels = 24_000_000;

    public static GifPreviewSource Read(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A local GIF is required.");
        WallpaperLibrary.RequireLocal(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long length = stream.Length;
        if (length is < 26 or > MaximumEncodedBytes) throw new InvalidDataException("GIF size is outside the preview limit.");
        var bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("GIF changed while it was read.");
        return Parse(bytes);
    }

    public static GifPreviewSource Parse(byte[] bytes)
    {
        if (bytes.Length is < 26 or > MaximumEncodedBytes ||
            (!bytes.AsSpan(0, 6).SequenceEqual("GIF87a"u8) && !bytes.AsSpan(0, 6).SequenceEqual("GIF89a"u8)))
            throw new InvalidDataException("Invalid GIF header or length.");

        int width = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(6, 2));
        int height = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8, 2));
        if (width is < 1 or > 1920 || height is < 1 or > 1920 || (long)width * height > 2_073_600)
            throw new InvalidDataException("GIF canvas exceeds the preview limit.");
        int offset = 13;
        bool globalPalette = (bytes[10] & 128) != 0;
        if (globalPalette) Skip(3 << ((bytes[10] & 7) + 1));
        var durations = new List<int>();
        int delay = 100;
        bool controlPending = false;
        int blocks = 0;
        while (offset < bytes.Length && ++blocks <= 4096)
        {
            switch (Take())
            {
                case 0x3b:
                    if (durations.Count == 0 || controlPending || offset != bytes.Length)
                        throw new InvalidDataException("GIF has no complete frame sequence.");
                    return new(bytes, width, height, durations.ToArray());
                case 0x21:
                    switch (Take())
                    {
                        case 0xf9:
                            if (controlPending || Take() != 4) throw new InvalidDataException("Invalid GIF frame control.");
                            int flags = Take();
                            if ((flags & 0xe2) != 0 || ((flags >> 2) & 7) > 3)
                                throw new InvalidDataException("Unsupported GIF frame control.");
                            int hundredths = Take() | (Take() << 8);
                            delay = hundredths == 0 ? 34 : Math.Min(hundredths * 10, 5000);
                            Skip(1);
                            if (Take() != 0) throw new InvalidDataException("Unterminated GIF frame control.");
                            controlPending = true;
                            break;
                        case 0xff:
                            if (Take() != 11 || bytes.Length - offset < 11 ||
                                (!bytes.AsSpan(offset, 11).SequenceEqual("NETSCAPE2.0"u8) &&
                                 !bytes.AsSpan(offset, 11).SequenceEqual("ANIMEXTS1.0"u8)))
                                throw new InvalidDataException("Unsupported GIF application extension.");
                            Skip(11);
                            if (Take() != 3 || Take() != 1) throw new InvalidDataException("Invalid GIF loop data.");
                            Skip(2);
                            if (Take() != 0) throw new InvalidDataException("Unterminated GIF loop data.");
                            break;
                        case 0xfe:
                            _ = SubBlocks();
                            break;
                        default:
                            throw new InvalidDataException("Unsupported GIF extension.");
                    }
                    break;
                case 0x2c:
                    int x = Take() | (Take() << 8), y = Take() | (Take() << 8);
                    int w = Take() | (Take() << 8), h = Take() | (Take() << 8);
                    if (w == 0 || h == 0 || x + w > width || y + h > height)
                        throw new InvalidDataException("GIF frame lies outside its canvas.");
                    int descriptor = Take();
                    bool localPalette = (descriptor & 128) != 0;
                    if (localPalette) Skip(3 << ((descriptor & 7) + 1));
                    if ((!localPalette && !globalPalette) || Take() is < 2 or > 8 || SubBlocks() == 0)
                        throw new InvalidDataException("GIF frame data is invalid.");
                    durations.Add(delay);
                    if (durations.Count > MaxFrames || (long)durations.Count * width * height > MaxDecodedPixels)
                        throw new InvalidDataException("GIF decoded frame budget exceeded.");
                    delay = 100;
                    controlPending = false;
                    break;
                default:
                    throw new InvalidDataException("Unexpected GIF block.");
            }
        }
        throw new InvalidDataException("GIF trailer is missing or its block limit was exceeded.");

        int Take()
        {
            if (offset >= bytes.Length) throw new InvalidDataException("Truncated GIF.");
            return bytes[offset++];
        }

        void Skip(int length)
        {
            if (bytes.Length - offset < length) throw new InvalidDataException("Truncated GIF block.");
            offset += length;
        }

        int SubBlocks()
        {
            int total = 0;
            for (int length; (length = Take()) != 0;)
            {
                total += length;
                Skip(length);
            }
            return total;
        }
    }
}
