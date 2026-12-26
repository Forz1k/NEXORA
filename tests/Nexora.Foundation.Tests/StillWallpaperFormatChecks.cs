using System.Buffers.Binary;
using Nexora.Core;

internal static class StillWallpaperFormatChecks
{
    // Generated synthetic 4x2 images only; actual decode is checked by separate hosted WPF QA.
    private const string Lossless = "UklGRjwAAABXRUJQVlA4TDAAAAAvA0AAAD8gEEhxTOMsEEgGC38wgmyba9T+dtOY/6gnhNwYYyAQIGMLWjxoEdH/wAM=";
    private const string Lossy = "UklGRlgAAABXRUJQVlA4IEwAAAAwAwCdASoEAAIAAMASJZgCdHIA+wCuAP4BlAH6AAt2svCwAP7tL1C/eqtL99vJEr8NSgUOnqsSGNKd/LLHzKf/8gz9NUujI/W4AAAA";
    private const string Alpha = "UklGRnwAAABXRUJQVlA4WAoAAAAQAAAAAwAAAQAAQUxQSAkAAAAAMmmg1zJpoNcAVlA4IEwAAACwAgCdASoEAAIAAMASJaACdHIAqgDJAP0ABbtZeFgA/u0vUL96q0v328kSsUupQne6w39KE3R//Br9GBTvx//84D/VD0YFO/H/GMAA";
    private static void Check(bool value, string what) { if (!value) throw new InvalidOperationException(what); }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidOperationException("Invalid input accepted: expected " + typeof(T).Name);
    }
    private static void Write(string path, byte[] bytes) => File.WriteAllBytes(path, bytes);
    private static byte[] Webp(string encoded) => Convert.FromBase64String(encoded);
    private static void U32(byte[] data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset, 4), value);
    private static void I32(byte[] data, int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset, 4), value);
    private static void U16(byte[] data, int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset, 2), value);
    private static byte[] Bmp(bool topDown = false)
    {
        const int stride = 12; // 3 pixels x 3 bytes rounded to DWORD alignment
        var b = new byte[54 + 2 * stride];
        b[0] = (byte)'B'; b[1] = (byte)'M'; U32(b, 2, (uint)b.Length); U32(b, 10, 54); U32(b, 14, 40);
        I32(b, 18, 3); I32(b, 22, topDown ? -2 : 2); U16(b, 26, 1); U16(b, 28, 24);
        U32(b, 34, 24);
        for (int i = 54; i < b.Length; i++) b[i] = (byte)(i * 3);
        return b;
    }

    internal static void ValidWebp(string dir)
    {
        string path = Path.Combine(dir, "still.webp");
        foreach (var fixture in new[] { Lossless, Lossy, Alpha })
        {
            var bytes = Webp(fixture); Write(path, bytes);
            var decoded = StillWallpaperSource.Read(path);
            Check(decoded.Kind == StillWallpaperKind.WebP && decoded.Width == 4 && decoded.Height == 2,
                "Valid WebP header/canvas failed.");
            Check(decoded.Bytes.SequenceEqual(bytes) && File.ReadAllBytes(path).SequenceEqual(bytes), "Read snapshot/source changed.");
        }
    }
    internal static void InvalidWebp(string dir)
    {
        string path = Path.Combine(dir, "bad.webp");
        var b = Webp(Lossless); U32(b, 4, 1); Write(path, b);
        Reject<InvalidDataException>(() => StillWallpaperSource.Read(path));
        b = Webp(Lossless); U32(b, 16, uint.MaxValue); Write(path, b);
        Reject<InvalidDataException>(() => StillWallpaperSource.Read(path));
        Write(path, [.. Webp(Lossless), 0]); Reject<InvalidDataException>(() => StillWallpaperSource.Read(path));
        b = Webp(Alpha); b[47] = 9; Write(path, b); // nonzero ALPH padding
        Reject<InvalidDataException>(() => StillWallpaperSource.Read(path));
        b = Webp(Alpha); b[24] = 4; Write(path, b); // canvas width 5, VP8 width 4
        Reject<InvalidDataException>(() => StillWallpaperSource.Read(path));
        b = Webp(Lossless); U32(b, 21, 8192); Write(path, b); // width 8193
        Reject<InvalidDataException>(() => StillWallpaperSource.Read(path));
        b = Webp(Lossy); b[23] ^= 0x80; Write(path, b); // invalid VP8 start code
        Reject<InvalidDataException>(() => StillWallpaperSource.Read(path));
    }
    internal static void UnsupportedWebp(string dir)
    {
        string path = Path.Combine(dir, "unsupported.webp");
        var b = Webp(Alpha); b[20] |= 2; Write(path, b);
        Reject<UnsupportedStillWallpaperException>(() => StillWallpaperSource.Read(path));
        b = Webp(Alpha); b[20] |= 0x08; Write(path, b);
        Reject<UnsupportedStillWallpaperException>(() => StillWallpaperSource.Read(path));
        b = Webp(Lossless); "XMP "u8.CopyTo(b.AsSpan(12, 4)); Write(path, b);
        Reject<UnsupportedStillWallpaperException>(() => StillWallpaperSource.Read(path));
        b = Webp(Lossless); b[24] |= 0xe0; Write(path, b); // unsupported VP8L version
        Reject<UnsupportedStillWallpaperException>(() => StillWallpaperSource.Read(path));
    }
    internal static void ValidBmp(string dir)
    {
        string path = Path.Combine(dir, "still.bmp");
        foreach (bool topDown in new[] { true, false })
        {
            var bytes = Bmp(topDown); Write(path, bytes);
            var decoded = StillWallpaperSource.Read(path);
            Check(decoded.Kind == StillWallpaperKind.Bmp && decoded.Width == 3 && decoded.Height == 2 &&
                decoded.Bytes.SequenceEqual(bytes) && File.ReadAllBytes(path).SequenceEqual(bytes), "Valid padded BMP rejected or source changed.");
        }
    }
    internal static void InvalidBmp(string dir)
    {
        string path = Path.Combine(dir, "bad.bmp");
        var b = Bmp(); U32(b, 2, 0); Write(path, b);
        Reject<InvalidDataException>(() => StillWallpaperSource.Read(path));
        b = Bmp(); U32(b, 34, 3); Write(path, b);
        Reject<InvalidDataException>(() => StillWallpaperSource.Read(path));
        b = Bmp(); I32(b, 22, int.MinValue); Write(path, b);
        Reject<InvalidDataException>(() => StillWallpaperSource.Read(path));
        b = Bmp(); I32(b, 18, 8193); Write(path, b);
        Reject<InvalidDataException>(() => StillWallpaperSource.Read(path));
        b = Bmp(); U32(b, 30, 1); Write(path, b);
        Reject<UnsupportedStillWallpaperException>(() => StillWallpaperSource.Read(path));
        b = Bmp(); U16(b, 28, 32); Write(path, b);
        Reject<UnsupportedStillWallpaperException>(() => StillWallpaperSource.Read(path));
        b = Bmp(); U32(b, 10, 56); Write(path, b);
        Reject<UnsupportedStillWallpaperException>(() => StillWallpaperSource.Read(path));
    }
    internal static void LocalAndLimits(string dir)
    {
        string path = Path.Combine(dir, "big.webp");
        using (var stream = File.Create(path)) stream.SetLength(WallpaperLibrary.MaxFileBytes + 1L);
        Reject<InvalidDataException>(() => StillWallpaperSource.Read(path));
        Write(path, Webp(Lossless));
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Reject<OperationCanceledException>(() => StillWallpaperSource.Read(path, cancel.Token));
        Reject<InvalidDataException>(() => StillWallpaperSource.Read("relative.webp"));
        string mismatch = Path.Combine(dir, "wrong.bmp"); Write(mismatch, Webp(Lossless));
        Reject<InvalidDataException>(() => StillWallpaperSource.Read(mismatch));
        if (OperatingSystem.IsWindows()) Reject<InvalidDataException>(() => StillWallpaperSource.Read(path + ":hidden.webp"));
        if (OperatingSystem.IsLinux())
        {
            string link = Path.Combine(dir, "alias.webp"); File.CreateSymbolicLink(link, path);
            Reject<InvalidDataException>(() => StillWallpaperSource.Read(link));
        }
    }
}
