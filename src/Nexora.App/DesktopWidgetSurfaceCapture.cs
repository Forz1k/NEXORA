using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexora.App;

// A maximum of six app-surface frames, only with the isolated Runtime and its separate fixed
// capture marker. No screen/window capture API; the network label is omitted because an adapter
// can have a private name. Never include a note, the desktop bitmap or a neighboring HWND.
internal sealed class DesktopWidgetSurfaceCapture
{
    private readonly string root;
    private int frames, attempts;
    private long next;
    private bool blocked;
    private DesktopWidgetSurfaceCapture(string root) { this.root = root; }

    internal static DesktopWidgetSurfaceCapture? OptIn(string root)
    {
        try
        {
            if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return null;
            string marker = Path.Combine(root, "v19-capture-own-surface.scope");
            if (!File.Exists(marker) || (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0) return null;
            using var input = File.OpenRead(marker);
            ReadOnlySpan<byte> expected = "NEXORA-V19-SYNTHETIC-SURFACE"u8;
            if (input.Length != expected.Length) return null;
            Span<byte> actual = stackalloc byte[expected.Length]; input.ReadExactly(actual);
            return actual.SequenceEqual(expected) && input.ReadByte() == -1 ? new(root) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal void Sample(DesktopWidgetHost host)
    {
        if (blocked || frames >= 6 || attempts >= 12 || Environment.TickCount64 < next) return;
        attempts++;
        next = Environment.TickCount64 + 750;
        try
        {
            // Validate current opt-in and root at each write, and refuse collisions rather than
            // appending to a symlink, old run, or anything not created by this call.
            if (OptIn(root) == null) { blocked = true; return; }
            var (png, kinds) = host.ReadOwnSurfaces();
            if (png.Length == 0) return;
            string name = "widget-surface-" + frames.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
            using var p = Process.GetCurrentProcess();
            byte[] receipt = JsonSerializer.SerializeToUtf8Bytes(new {
                schema = "nexora.widget-own-surfaces.v19", kind = "OWN_VISUALS_NOT_FULL_DESKTOP",
                observedUtc = DateTime.UtcNow, pid = Environment.ProcessId, creationFileTime = p.StartTime.ToUniversalTime().ToFileTimeUtc(),
                count = kinds.Length, kinds, verifiedChildren = host.VerifiedChildren(), verifiedSecondaryAttachment = true,
                source = "app-owned child visuals only; no network adapter name", sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png))
            });
            using (var output = new FileStream(Path.Combine(root, name + ".png"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { output.Write(png); output.Flush(true); }
            using (var output = new FileStream(Path.Combine(root, name + ".json"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { output.Write(receipt); output.Flush(true); }
            frames++;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or COMException or NotSupportedException)
        { blocked = true; } // don't retry a failed evidence write or change product behavior
    }
}

internal sealed partial class DesktopWidgetHost
{
    internal (byte[] Encoded, string[] Kinds) ReadOwnSurfaces()
    {
        if (!onlySyntheticSecondary || disposed || !QaOnlySecondary(placements, expectedQaTarget) ||
            observeHost(parent) != HostVisibility.Visible || VerifiedChildren() != placements.Length) return ([], []);
        const int tw = 224, th = 108;
        var drawings = new List<(BitmapSource Tile, string Kind)>();
        for (int i = 0; i < placements.Length; i++)
        {
            string kind = placements[i].Kind;
            if (kind is not ("clock" or "cpu" or "ram" or "gpu" or "vram")) continue;
            var source = sources[i];
            if (source.RootVisual is not FrameworkElement card || !ReferenceEquals(PresentationSource.FromVisual(card), source) ||
                !IsWindowVisible(source.Handle) || card.ActualWidth <= 0 || card.ActualHeight <= 0)
                return ([], []);
            // Explicitly render the visual tree of our own tile. Desktop pixels are never read.
            var visual = new DrawingVisual();
            using (var ctx = visual.RenderOpen())
                ctx.DrawRectangle(new VisualBrush(card) { Stretch = Stretch.Uniform }, null, new Rect(0, 0, tw, th));
            var tile = new RenderTargetBitmap(tw, th, 96, 96, PixelFormats.Pbgra32);
            tile.Render(visual);
            var pixels = new byte[tw * th * 4]; tile.CopyPixels(pixels, tw * 4, 0);
            int visible = 0, min = 255, max = 0;
            for (int j = 0; j < pixels.Length; j += 4)
            {
                if (pixels[j + 3] < 128) continue;
                int value = (pixels[j] + pixels[j + 1] + pixels[j + 2]) / 3;
                min = Math.Min(min, value); max = Math.Max(max, value); visible++;
            }
            if (visible < 100 || max - min < 32) return ([], []); // don't export blank tiles
            drawings.Add((tile, kind));
        }
        if (drawings.Count is < 4 or > 5) return ([], []);
        int width = 2 * tw, height = (drawings.Count + 1) / 2 * th;
        var sheet = new DrawingVisual();
        using (var ctx = sheet.RenderOpen())
        {
            ctx.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, height));
            for (int i = 0; i < drawings.Count; i++)
                ctx.DrawImage(drawings[i].Tile, new Rect(i % 2 * tw, i / 2 * th, tw, th));
        }
        var composite = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        composite.Render(sheet);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(composite));
        using var buffer = new MemoryStream(); encoder.Save(buffer);
        if (!QaOnlySecondary(placements, expectedQaTarget) || observeHost(parent) != HostVisibility.Visible ||
            VerifiedChildren() != placements.Length || buffer.Length > 2 * 1024 * 1024) return ([], []);
        return (buffer.ToArray(), drawings.Select(x => x.Kind).ToArray());
    }
}
