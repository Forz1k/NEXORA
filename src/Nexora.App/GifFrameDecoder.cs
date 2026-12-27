using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexora.Core;
using Drawing = System.Drawing;
using Gdi = System.Drawing.Imaging;

namespace Nexora.App;

internal sealed record GifClip(BitmapSource[] Frames,GifTimeline Timeline);

// Shared actual preview and independent worker decoder. No new codec.
internal static class GifFrameDecoder
{
    internal static GifClip Decode(GifPreviewSource source, CancellationToken cancellation = default, bool nativeSize = false)
    {
        cancellation.ThrowIfCancellationRequested();
        if(source.Width<=0 || source.Height<=0 || source.Width>1920 || source.Height>1920 ||
            (long)source.Width*source.Height>2_073_600 || source.FrameMilliseconds.Length is <1 or >120 ||
            (long)source.Width*source.Height*source.FrameMilliseconds.Length>24_000_000 ||
            source.Bytes.Length>GifPreviewProbe.MaximumEncodedBytes)
            throw new InvalidDataException("GIF decoded pixel budget exceeded.");
        using var bytes = new MemoryStream(source.Bytes, writable: false);
        using var decoder = Drawing.Image.FromStream(bytes, useEmbeddedColorManagement: false, validateImageData: true);
        int frameCount = decoder.GetFrameCount(Gdi.FrameDimension.Time);
        if (frameCount == 1 && source.FrameMilliseconds.Length > 1)
            return DecodeCompleteGifFrames(source, cancellation);
        if (frameCount != source.FrameMilliseconds.Length || decoder.Width != source.Width || decoder.Height != source.Height)
            throw new InvalidDataException("GIF metadata and decoder disagree.");
        // Preview keeps its historical bounded raster; independent desktop
        // uses the source canvas, already bounded by the same strict preflight.
        var size = WallpaperPreviewLayout.FitFrame(source.Width, source.Height, 720, 480);
        int width = nativeSize ? source.Width : Math.Max(1, (int)Math.Min(source.Width, size.Width));
        int height = nativeSize ? source.Height : Math.Max(1, (int)Math.Min(source.Height, size.Height));
        var frames = new BitmapSource[frameCount];
        for (int i = 0; i < frames.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            decoder.SelectActiveFrame(Gdi.FrameDimension.Time, i);
            using var raster = new Drawing.Bitmap(width, height, Gdi.PixelFormat.Format32bppPArgb);
            using (var graphics = Drawing.Graphics.FromImage(raster))
            {
                graphics.CompositingMode = Drawing.Drawing2D.CompositingMode.SourceCopy;
                graphics.DrawImage(decoder, new Drawing.Rectangle(0, 0, width, height));
            }
            frames[i] = CopyGifRaster(raster);
        }
        cancellation.ThrowIfCancellationRequested();
        return new(frames, new GifTimeline(source.FrameMilliseconds));
    }

    // Some GIF encoders omit the loop extension. GDI+ may then expose only
    // the first frame. WIC may safely substitute only independent opaque frames.
    private static GifClip DecodeCompleteGifFrames(GifPreviewSource source, CancellationToken token)
    {
        using var stream = new MemoryStream(source.Bytes, writable: false);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count != source.FrameMilliseconds.Length)
            throw new InvalidDataException("Inconsistent GIF frame count.");
        var frames = new BitmapSource[decoder.Frames.Count];
        for (int i = 0; i < frames.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var frame = decoder.Frames[i];
            if (frame.PixelWidth != source.Width || frame.PixelHeight != source.Height)
                throw new InvalidDataException("GIF requires delta composition.");
            var pixels = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var buffer = new byte[checked(source.Width * source.Height * 4)];
            pixels.CopyPixels(buffer, source.Width * 4, 0);
            for (int a = 3; a < buffer.Length; a += 4)
                if (buffer[a] != 255) throw new InvalidDataException("GIF requires alpha composition.");
            var copy = BitmapSource.Create(source.Width, source.Height, 96, 96, PixelFormats.Bgra32,
                null, buffer, source.Width * 4);
            copy.Freeze();
            frames[i] = copy;
        }
        return new(frames, new GifTimeline(source.FrameMilliseconds));
    }

    internal static BitmapSource CopyGifRaster(Drawing.Bitmap raster)
    {
        int width = raster.Width, height = raster.Height;
        int lineBytes = checked(width * 4);
        var bounds = new Drawing.Rectangle(0, 0, width, height);
        var bits = raster.LockBits(bounds, Gdi.ImageLockMode.ReadOnly, Gdi.PixelFormat.Format32bppPArgb);
        try
        {
            if (bits.Scan0 == IntPtr.Zero || Math.Abs((long)bits.Stride) < lineBytes)
                throw new InvalidDataException("GIF raster does not have a complete scanline.");
            var frame = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
            var target = new Int32Rect(0, 0, width, height);
            // WritePixels synchronously copies the GDI raster into the WPF frame before we unlock it.
            if (bits.Stride > 0)
                frame.WritePixels(target, bits.Scan0, checked((height - 1) * bits.Stride + lineBytes), bits.Stride);
            else
            {
                var rows = new byte[checked(lineBytes * height)];
                for (int y = 0; y < height; y++)
                    Marshal.Copy(IntPtr.Add(bits.Scan0, checked(y * bits.Stride)), rows, y * lineBytes, lineBytes);
                frame.WritePixels(target, rows, lineBytes, 0);
            }
            frame.Freeze();
            return frame;
        }
        finally { raster.UnlockBits(bits); }
    }

}
