using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    // Synthetic images were generated from a 4x2 deterministic RGB/RGBA gradient.
    private const string WebpLossyFixture = "UklGRlgAAABXRUJQVlA4IEwAAAAwAwCdASoEAAIAAMASJZgCdHIA+wCuAP4BlAH6AAt2svCwAP7tL1C/eqtL99vJEr8NSgUOnqsSGNKd/LLHzKf/8gz9NUujI/W4AAAA";
    private const string WebpAlphaFixture = "UklGRnwAAABXRUJQVlA4WAoAAAAQAAAAAwAAAQAAQUxQSAkAAAAAMmmg1zJpoNcAVlA4IEwAAACwAgCdASoEAAIAAMASJaACdHIAqgDJAP0ABbtZeFgA/u0vUL96q0v328kSsUupQne6w39KE3R//Br9GBTvx//84D/VD0YFO/H/GMAA";

    internal async Task VerifyStaticWallpaperImportsAsync(string dir)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows" || desktopAllowed || desktopWidgetsReady ||
            WallLibrary.List().Length != 0 || !string.Equals(store.DirectoryPath, dir, StringComparison.Ordinal))
            throw new InvalidOperationException("Static QA requires new isolated hosted Studio.");
        string input = Path.Combine(dir, "synthetic-static-input");
        Directory.CreateDirectory(input);
        void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        string Save(string name, byte[] bytes) { string path = Path.Combine(input, name); File.WriteAllBytes(path, bytes); return path; }
        var bmp = MakeStaticBmp();
        string validBmp = Save("Static BMP fixture.bmp", bmp);
        string lossless = Save("Static WebP lossless.webp", Convert.FromBase64String(StillWallpaperImport.WebpProbeBase64));
        string lossy = Save("Static WebP lossy.webp", Convert.FromBase64String(WebpLossyFixture));
        string alpha = Save("Static WebP alpha.webp", Convert.FromBase64String(WebpAlphaFixture));
        var brokenBmp = (byte[])bmp.Clone(); BinaryPrimitives.WriteUInt32LittleEndian(brokenBmp.AsSpan(34, 4), 3);
        string badBmp = Save("Bad BMP rows.bmp", brokenBmp);
        var animated = Convert.FromBase64String(WebpAlphaFixture); animated[20] |= 2;
        string badAnimation = Save("Unsupported animation.webp", animated);
        var truncated = Convert.FromBase64String(StillWallpaperImport.WebpProbeBase64)[..^1];
        string badWebp = Save("Truncated WebP.webp", truncated);
        string large = Path.Combine(input, "Too large.bmp");
        using (var stream = File.Create(large)) stream.SetLength(WallpaperLibrary.MaxFileBytes + 1L);
        string[] unique = [validBmp, lossless, lossy, alpha, badBmp, badAnimation, badWebp, large];
        string Digest(string path) { using var f = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(f)); }
        var before = unique.Select(Digest).ToArray();

        WallpaperNav.IsChecked = true; UpdateLayout();
        var receipt = await ImportGalleryFilesAsync([validBmp, validBmp, lossless, lossless, lossy, alpha, badBmp, badAnimation, badWebp, large]);
        Need(receipt is not null && !receipt.Cancelled && receipt.Unsupported == 1, "Exact gallery import failed or lost unsupported variant discrimination.");
        bool codecAbsent = receipt!.WebpUnavailable == 4;
        bool webpPass = receipt.WebpUnavailable == 0;
        Need(codecAbsent || webpPass, "WebP codec availability changed or was misclassified during one batch.");
        Need(codecAbsent ? receipt is { Added: 1, Duplicates: 1, Failed: 8 } : receipt is { Added: 4, Duplicates: 2, Failed: 4 },
            "Mixed batch lost valid images, invalid acceptance, or incorrect duplicate counts.");
        if (codecAbsent) Need(ProjectReport.Text.Contains(TranslateStudio("WebP: кодек WIC недоступен"), StringComparison.Ordinal), "Missing codec not communicated in the real gallery.");
        var entries = WallLibrary.List();
        Need(entries.Length == receipt.Added && entries.All(e => e.FileName.EndsWith(".png", StringComparison.Ordinal) && e.Length <= WallpaperLibrary.MaxFileBytes), "New formats did not normalize into existing PNG library.");
        WallpaperEntry Find(string title) => entries.Single(e => e.Title == title);
        byte[] Pixels(string title, int width, int height)
        {
            var saved = WallLibrary.Read(Find(title));
            Need(saved.Width == width && saved.Height == height, "Stored dimensions do not match preflight.");
            var preview = DecodeWallpaper(saved);
            var converted = new FormatConvertedBitmap(preview, PixelFormats.Bgra32, null, 0);
            var bytes = new byte[width * height * 4]; converted.CopyPixels(bytes, width * 4, 0);
            return bytes;
        }
        var bmpPixels = Pixels("Static BMP fixture", 3, 2);
        Need(bmpPixels.AsSpan(0, 4).SequenceEqual(new byte[] { 160, 50, 0, 255 }) &&
            bmpPixels.AsSpan(12, 4).SequenceEqual(new byte[] { 3, 2, 1, 255 }), "Real BMP WIC decode/PNG cache did not preserve row order or pixels.");
        if (webpPass)
        {
            var decoded = Pixels("Static WebP lossless", 4, 2);
            Need(decoded.AsSpan(0, 4).SequenceEqual(new byte[] { 160, 50, 0, 255 }) &&
                decoded.AsSpan(28, 4).SequenceEqual(new byte[] { 85, 140, 180, 255 }), "WebP lossless pixels were altered.");
            _ = Pixels("Static WebP lossy", 4, 2);
            var transparent = Pixels("Static WebP alpha", 4, 2);
            Need(transparent[3] == 50 && transparent[7] == 105 && transparent[11] == 160 && transparent[15] == 215, "WebP alpha channel was not preserved.");
        }
        else Need(entries.All(e => !e.Title.Contains("WebP", StringComparison.Ordinal)), "Unavailable WebP produced a fake cache entry.");

        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel(); bool rejected = false;
            try { _ = StillWallpaperImport.Normalize(validBmp, cancelled.Token); }
            catch (OperationCanceledException) { rejected = true; }
            Need(rejected, "Cancelled conversion was not fenced before decode.");
        }
        Need(unique.Select(Digest).SequenceEqual(before) && !Directory.EnumerateFiles(Path.Combine(dir, "wallpapers"), "*.tmp").Any(), "Import changed source bytes or left staged files.");
        GalleryTab(AllMedia, new RoutedEventArgs()); UpdateLayout();
        Need(MediaGrid.Items.Count == entries.Length, "Gallery did not expose normalized local PNG entries.");
        var selected = MediaGrid.Items.OfType<GalleryCard>().Single(card => card.Item.Picture?.FileName == Find("Static BMP fixture").FileName);
        MediaGrid.SelectedItem = selected;
        var watch = Stopwatch.StartNew();
        while (MediaStill.Source is not BitmapSource { PixelWidth: 3, PixelHeight: 2 } && watch.ElapsedMilliseconds < 8000) await Task.Delay(30);
        Need(MediaStill.Source is BitmapSource { PixelWidth: 3, PixelHeight: 2 } && !ApplyMedia.IsEnabled && !desktopAllowed,
            "Real gallery inspector did not preview normalized BMP, or desktop action was enabled in isolated QA.");
        File.WriteAllText(Path.Combine(dir, "static-import-result.json"), JsonSerializer.Serialize(new
        {
            physical = false, buildCommit = Environment.GetEnvironmentVariable("GITHUB_SHA"),
            bmp = "PASS_REAL_WIC_GALLERY_IMPORT_PREVIEW", webp = webpPass ? "PASS_REAL_WIC_LOSSLESS_LOSSY_ALPHA" : "NOT_RUN_WIC_CODEC_UNAVAILABLE",
            receipt.Added, receipt.Duplicates, receipt.Failed, receipt.Unsupported, receipt.WebpUnavailable,
            galleryItems = MediaGrid.Items.Count, pngCacheEntries = entries.Length,
            sourceHashesUnchanged = true, cancellationBeforeDecode = true, desktopActionDisabled = true,
            actualGalleryImport = true, bmpPreview = new { width = 3, height = 2 }
        }));
    }

    private static byte[] MakeStaticBmp()
    {
        // 3x2 bottom-up 24-bit BMP with 12-byte padded rows.
        var b = new byte[78]; b[0] = (byte)'B'; b[1] = (byte)'M';
        void U32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(offset, 4), value);
        void U16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(offset, 2), value);
        U32(2, 78); U32(10, 54); U32(14, 40); U32(18, 3); U32(22, 2); U16(26, 1); U16(28, 24); U32(34, 24);
        byte[] bottom = [3, 2, 1, 30, 20, 10, 90, 80, 70]; bottom.CopyTo(b, 54);
        byte[] top = [160, 50, 0, 135, 50, 60, 110, 50, 120]; top.CopyTo(b, 66);
        return b;
    }
}
