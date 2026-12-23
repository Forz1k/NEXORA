using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexora.Core;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class App
{
    private static readonly Drawing.Color[] MarkerColors =
    [
        Drawing.Color.FromArgb(240, 32, 75), Drawing.Color.FromArgb(18, 220, 186),
        Drawing.Color.FromArgb(43, 74, 232), Drawing.Color.FromArgb(245, 199, 31)
    ];

    private void RunV18StaticWallpaperSecondary(string supplied)
    {
        if (Environment.OSVersion.Version is not { Major: 10, Build: 19045 } ||
            !Environment.Is64BitProcess || Forms.SystemInformation.TerminalServerSession ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" || !Environment.UserInteractive)
        { Stop(2); return; }
        string? root = null;
        int code = 2;
        string apply = "NOT_RUN", rollback = "NOT_RUN", sample = "NOT_RUN", error = "none";
        bool primaryUnchanged = false, secondaryOriginal = false, journalClosed = false;
        int beforeWidth = 0, beforeHeight = 0;
        try
        {
            if (!Path.IsPathFullyQualified(supplied)) return;
            var target = Path.GetFullPath(supplied);
            var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            string name = Path.GetFileName(target);
            const string prefix = "NEXORA-v18-static-secondary-";
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[prefix.Length..], "N", out _) ||
                !string.Equals(Path.GetDirectoryName(target), temp, StringComparison.OrdinalIgnoreCase) ||
                new DriveInfo(Path.GetPathRoot(temp)!).DriveType != DriveType.Fixed ||
                File.Exists(target) || Directory.Exists(target)) return;
            for (DirectoryInfo? part = new(temp); part is not null; part = part.Parent)
                if ((part.Attributes & FileAttributes.ReparsePoint) != 0) return;

            mutex = new Mutex(initiallyOwned: true, @"Local\NEXORA.Foundation.v1", out ownsMutex);
            if (!ownsMutex) return; // Normal Studio must already be closed; don't stop anything else.
            var screens = Forms.Screen.AllScreens;
            if (screens.Length != 2 || screens.Count(s => s.Primary) != 1) return;
            var second = screens.Single(s => !s.Primary).Bounds;
            var first = screens.Single(s => s.Primary).Bounds;
            if (second.Width < 680 || second.Height < 400 || second.IntersectsWith(first)) return;
            var topology = WallpaperTargetReader.Active();
            bool Fits(Drawing.Rectangle screen, WallpaperTarget t) =>
                t.X == screen.X && t.Y == screen.Y && t.Width == screen.Width && t.Height == screen.Height;
            var b = topology.SingleOrDefault(t => Fits(second, t));
            var a = topology.SingleOrDefault(t => Fits(first, t));
            if (topology.Length != 2 || b is null || a is null || a.Id == b.Id) return;
            var desktop = new WallpaperTargetReader(allowMultiple: true, exactTopology: topology, requireFixedStatic: true);
            if (desktop.Read(b.Id) is not { IsRestorable: true, Position: not (null or 1) } original ||
                desktop.Read(a.Id) is not { IsRestorable: true } control) return; // Tile is excluded from marker test only.

            var info = Directory.CreateDirectory(target);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.EnumerateFileSystemInfos().Any()) return;
            root = target;
            beforeWidth = second.Width; beforeHeight = second.Height;
            string marker = Path.Combine(root, "synthetic-v18-marker.png");
            WriteMarker(marker);
            var library = new WallpaperLibrary(Path.Combine(root, "library"));
            var entry = library.Add(marker, WallpaperLibrary.ReadPng(marker));
            var undo = new WallpaperUndoStore(Path.Combine(root, "private-recovery-do-not-export"));
            var movement = new WallpaperTransaction(desktop, undo);
            code = 1;
            IReadOnlyList<MarkerFrame>? frames = null;
            try
            {
                if (!WallpaperTransaction.SameState(control, desktop.Read(a.Id))) return;
                using var image = library.PinVerified(entry);
                var outcome = movement.Apply(original, image.Name);
                apply = outcome.ToString();
                if (outcome != WallpaperOperation.Applied) return;
                Thread.Sleep(1900); // Keep the entire tiny no-window fixture on the original COM STA.
                if (!WallpaperTransaction.SameState(control, desktop.Read(a.Id))) return;
                if (!WallpaperTransaction.SameState(original with { Path = image.Name }, desktop.Read(b.Id))) return;
                frames = ReadMarkerFrames(second,
                    () => WallpaperTransaction.SameState(control, desktop.Read(a.Id)) &&
                          WallpaperTransaction.SameState(original with { Path = image.Name }, desktop.Read(b.Id)));
                sample = frames is null ? "NOT_CAPTURED_NO_PARTIAL_FRAMES" : "FRAMES_VERIFIED_NOT_YET_SAVED";
            }
            finally
            {
                if (undo.Read() is not null) rollback = movement.Restore().ToString();
                primaryUnchanged = WallpaperTransaction.SameState(control, desktop.Read(a.Id));
                secondaryOriginal = WallpaperTransaction.SameState(original, desktop.Read(b.Id));
                journalClosed = undo.Read() is null;
            }
            if (apply == "Applied" && rollback == "Restored" && primaryUnchanged && secondaryOriginal && journalClosed)
            {
                if (frames is not null)
                {
                    if (frames.Count != 6) throw new InvalidDataException("A short crop sequence is incomplete.");
                    WriteVerifiedFrames(root, frames);
                    sample = "VERIFIED_STATIC_CROP_FRAMES";
                }
                code = 0;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            InvalidDataException or ArgumentException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
        { error = ex.GetType().Name; code = root is null ? 2 : 1; }
        finally
        {
            if (root is not null)
            {
                // Receipt excludes original media, paths, EDID and identifiers.
                try
                {
                    using var receipt = new FileStream(Path.Combine(root, "static-secondary-receipt.json"), FileMode.CreateNew,
                        FileAccess.Write, FileShare.None);
                    JsonSerializer.Serialize(receipt, new
                    {
                        schema = "nexora.physical.static-wallpaper.v18",
                        disposition = code == 0 ? "VERIFIED_ASSIGNMENT_AND_RESTORE" : "INCOMPLETE",
                        displayCount = 2, secondaryWidth = beforeWidth, secondaryHeight = beforeHeight,
                        apply, rollback, primaryUnchanged, secondaryOriginal, journalClosed, sample, error,
                        exportedCropFrames = sample == "VERIFIED_STATIC_CROP_FRAMES" ? 6 : 0,
                        desktopApp = "the same WallpaperTargetReader and WallpaperTransaction as Wallpaper Studio"
                    });
                    receipt.Flush(flushToDisk: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { code = 1; }
            }
            Stop(code);
        }
    }

    private static Drawing.Color ExpectedMarkerAt(int x, int y, int width, int height) =>
        MarkerColors[(x < width / 2 ? 0 : 1) + (y < height / 2 ? 0 : 2)];

    private static void WriteMarker(string path)
    {
        const int width = 768, height = 432, stride = width * 4;
        byte[] bytes = new byte[height * stride];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var c = ExpectedMarkerAt(x, y, width, height);
                int offset = y * stride + x * 4;
                bytes[offset] = c.B;
                bytes[offset + 1] = c.G;
                bytes[offset + 2] = c.R;
                bytes[offset + 3] = 255;
            }
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bytes, stride)));
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        png.Save(output);
        output.Flush(flushToDisk: true);
    }

    private sealed record MarkerFrame(long ObservedMilliseconds, byte[] Png);
    private static IReadOnlyList<MarkerFrame>? ReadMarkerFrames(Drawing.Rectangle expected, Func<bool> sameAssignment)
    {
        const int frameCount = 6;
        var result = new List<MarkerFrame>(frameCount);
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < frameCount; i++)
        {
            if (i > 0) Thread.Sleep(150);
            if (watch.ElapsedMilliseconds > 2600 || !sameAssignment()) return null;
            var observed = watch.ElapsedMilliseconds;
            var png = ReadSecondaryMarkerCrop(expected);
            if (png is null || png.Length > 8192 || !sameAssignment()) return null;
            result.Add(new(observed, png));
        }
        return watch.ElapsedMilliseconds <= 2600 ? result : null;
    }

    // Only the center 64x64 of the explicitly authorized non-primary monitor,
    // after confirming assignment. Absolutely no display-sized sampling.
    private static byte[]? ReadSecondaryMarkerCrop(Drawing.Rectangle expected)
    {
        bool SameScreen()
        {
            var screens = Forms.Screen.AllScreens;
            return screens.Length == 2 && screens.Count(s => !s.Primary && s.Bounds == expected) == 1 &&
                !screens.Any(s => s.Primary && s.Bounds.IntersectsWith(expected));
        }
        if (!SameScreen()) return null;
        const int side = 64;
        var crop = new Drawing.Rectangle(expected.Left + (expected.Width - side) / 2,
            expected.Top + (expected.Height - side) / 2, side, side);
        if (!expected.Contains(crop)) return null;
        using var bmp = new Drawing.Bitmap(side, side, Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var graphics = Drawing.Graphics.FromImage(bmp))
            graphics.CopyFromScreen(crop.Location, Drawing.Point.Empty, crop.Size, Drawing.CopyPixelOperation.SourceCopy);
        if (!SameScreen()) return null;
        Drawing.Color[] observedColors =
        [
            bmp.GetPixel(0, 0), bmp.GetPixel(side - 1, 0),
            bmp.GetPixel(0, side - 1), bmp.GetPixel(side - 1, side - 1)
        ];
        for (int i = 0; i < observedColors.Length; i++)
        {
            var c = MarkerColors[i];
            var actual = observedColors[i];
            if (Math.Abs(c.R - actual.R) > 18 || Math.Abs(c.G - actual.G) > 18 ||
                Math.Abs(c.B - actual.B) > 18) return null;
        }
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                // In addition to expected colour classes, every raw pixel must
                // match its quadrant's exact RGB. No image texture, cursor,
                // antialiased seam, notification, or mismatch can persist.
                int quadrant = (x < side / 2 ? 0 : 1) + (y < side / 2 ? 0 : 2);
                if (bmp.GetPixel(x, y).ToArgb() != observedColors[quadrant].ToArgb()) return null;
            }
        using var output = new MemoryStream(2048);
        bmp.Save(output, Drawing.Imaging.ImageFormat.Png);
        return output.ToArray();
    }

    // All-six-or-none evidence, only after the original is independently read
    // back. Copy raw RGBA samples from memory, never the owner's archive/folder.
    private static void WriteVerifiedFrames(string root, IReadOnlyList<MarkerFrame> frames)
    {
        string draft = Path.Combine(root, ".static-frames-" + Guid.NewGuid().ToString("N"));
        string final = Path.Combine(root, "verified-static-marker-frames.v18.zip");
        try
        {
            using (var output = new FileStream(draft, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var records = new List<object>(frames.Count);
                    for (int i = 0; i < frames.Count; i++)
                    {
                        var frame = frames[i];
                        string name = "frames/" + i.ToString("D2", CultureInfo.InvariantCulture) + ".png";
                        using var member = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                        member.Write(frame.Png);
                        records.Add(new
                        {
                            sequence = i, observedMilliseconds = frame.ObservedMilliseconds,
                            file = name, sha256 = Convert.ToHexString(SHA256.HashData(frame.Png)).ToLowerInvariant()
                        });
                    }
                    using var meta = zip.CreateEntry("capture.json").Open();
                    JsonSerializer.Serialize(meta, new
                    {
                        schema = "nexora.physical.wallpaper.crop-sequence.v18",
                        scope = "secondary display, verified static marker only, sampled crop not a video-wallpaper benchmark",
                        width = 64, height = 64, frames = records
                    });
                }
                output.Flush(flushToDisk: true);
            }
            File.Move(draft, final);
        }
        finally { File.Delete(draft); }
    }
}
