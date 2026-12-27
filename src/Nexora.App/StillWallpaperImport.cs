using System;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexora.Core;

namespace Nexora.App;

internal sealed class StillWallpaperCodecUnavailableException(string message) : NotSupportedException(message);

internal static class StillWallpaperImport
{
    // Microsoft WIC GUID_ContainerFormatWebp; no external decoder registration or installation.
    private static readonly Guid WebpContainer = new("e094b0e2-67f2-45b3-b0ea-115337ca7cf3");
    // Synthetic 4x2 lossless still generated from deterministic RGB values. Only used
    // to qualify the installed decoder, not as a substitute for any user image.
    internal const string WebpProbeBase64 = "UklGRjwAAABXRUJQVlA4TDAAAAAvA0AAAD8gEEhxTOMsEEgGC38wgmyba9T+dtOY/6gnhNwYYyAQIGMLWjxoEdH/wAM=";
    private static readonly Lazy<bool> WebpAvailable = new(ProbeWebp);

    internal static WallpaperPng Normalize(string path, CancellationToken token)
    {
        var source = StillWallpaperSource.Read(path, token);
        if (source.Kind == StillWallpaperKind.WebP && !WebpAvailable.Value)
            throw new StillWallpaperCodecUnavailableException("The installed WIC WebP decoder did not qualify.");
        var pixels = DecodePixels(source, token);
        return EncodeCleanPixels(pixels,source.Width,source.Height,WallpaperLibrary.MaxFileBytes,token);
    }

    // Shared clean PNG encoder for static imports and the bounded desktop photo.
    internal static WallpaperPng EncodeCleanBitmap(BitmapSource source,int maxBytes,CancellationToken token)
    {
        if(source.PixelWidth is <1 or >512||source.PixelHeight is <1 or >512)
            throw new InvalidDataException("Photo normalization bounds.");
        var converted=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
        int stride=checked(source.PixelWidth*4);
        var pixels=new byte[checked(stride*source.PixelHeight)];
        token.ThrowIfCancellationRequested();converted.CopyPixels(pixels,stride,0);
        return EncodeCleanPixels(pixels,source.PixelWidth,source.PixelHeight,maxBytes,token);
    }

    private static WallpaperPng EncodeCleanPixels(byte[] pixels,int width,int height,int maxBytes,CancellationToken token)
    {
        // Construct a clean frame from bounded BGRA pixels at fixed DPI. The output
        // cannot carry original ICC/EXIF/XMP, thumbnail, filename or other metadata.
        int stride = checked(width * 4);
        var normalized = BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(normalized,null,null,null));
        using var output=new BoundedPngStream(maxBytes);
        token.ThrowIfCancellationRequested();encoder.Save(output);token.ThrowIfCancellationRequested();
        return new(output.ToArray(),width,height);
    }

    private static bool ProbeWebp()
    {
        try
        {
            var fixture = new StillWallpaperSource(StillWallpaperKind.WebP, Convert.FromBase64String(WebpProbeBase64), 4, 2);
            var pixels = DecodePixels(fixture, CancellationToken.None);
            // Actual decode and expected synthetic lossless BGRA values, not just file metadata.
            return pixels.Length == 32 && pixels[0] == 160 && pixels[1] == 50 && pixels[2] == 0 && pixels[3] == 255 &&
                pixels[28] == 85 && pixels[29] == 140 && pixels[30] == 180 && pixels[31] == 255;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or InvalidDataException or InvalidOperationException or ArgumentException or
            FormatException or System.Runtime.InteropServices.ExternalException)
        {
            return false;
        }
    }

    private static byte[] DecodePixels(StillWallpaperSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Single immutable read snapshot; no path reopen by the decoder. Preflight bounded
        // dimensions, file length, container, chunk count and metadata BEFORE native WIC.
        using var input = new MemoryStream(source.Bytes, writable: false);
        BitmapDecoder decoder;
        if (source.Kind == StillWallpaperKind.Bmp)
            decoder = new BmpBitmapDecoder(input, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        else
        {
            decoder = BitmapDecoder.Create(input, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            if (decoder.CodecInfo?.ContainerFormat != WebpContainer)
                throw new StillWallpaperCodecUnavailableException("An installed WIC decoder did not identify WebP.");
        }
        if (decoder.Frames.Count != 1) throw new UnsupportedStillWallpaperException("Only one still frame is supported.");
        var frame = decoder.Frames[0];
        if (frame.PixelWidth != source.Width || frame.PixelHeight != source.Height)
            throw new InvalidDataException("Native image dimensions disagree with preflight.");
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int stride = checked(source.Width * 4);
        var pixels = new byte[checked(stride * source.Height)];
        token.ThrowIfCancellationRequested();
        converted.CopyPixels(pixels, stride, 0);
        token.ThrowIfCancellationRequested();
        return pixels;
    }

    // WPF's codec writes through IStream. Bound every synchronous stream growth or
    // seek, instead of allocating arbitrary encoder output and checking only afterwards.
    private sealed class BoundedPngStream(int maximum) : MemoryStream
    {
        private void Bound(long value)
        {
            if (value < 0 || value > maximum)
                throw new InvalidDataException("Normalized PNG exceeds the wallpaper file limit.");
        }
        public override long Position
        {
            get => base.Position;
            set { Bound(value); base.Position = value; }
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            long basis = origin switch { SeekOrigin.Begin => 0, SeekOrigin.Current => Position, SeekOrigin.End => Length, _ => throw new ArgumentException(nameof(origin)) };
            if (offset < -basis || offset > maximum - basis)
                throw new InvalidDataException("Normalized PNG exceeds the wallpaper file limit.");
            return base.Seek(offset, origin);
        }
        public override void SetLength(long value) { Bound(value); base.SetLength(value); }
        public override void Write(byte[] buffer, int offset, int count) { Bound(checked(Position + count)); base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Bound(checked(Position + buffer.Length)); base.Write(buffer); }
        public override void WriteByte(byte value) { Bound(checked(Position + 1)); base.WriteByte(value); }
    }
}
