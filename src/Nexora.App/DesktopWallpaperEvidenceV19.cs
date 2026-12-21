using System;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nexora.App;

// QA only: the caller has bound a fresh, marked & handle-pinned profile, the secondary
// monitor, and the digest of a known generated video. Never use a desktop capture API.
// DrawImage receives only the decoder's own ImageSource, not its HWND, parent, or siblings.
internal sealed class DesktopWallpaperEvidenceV19(string profileRoot, string videoHash)
{
    internal static bool Allowed(string hash) => hash is
        "2EDA72FD62A3D7E2718037964024286EAF1207792665FC74DE9D65A7F36FBB52" or
        "9FF82C912B22F7C610061ED32C5FA0DE33E993EB30DA6654A8FD13675348148F";
    private readonly string run = Guid.NewGuid().ToString("N");
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly System.Diagnostics.Stopwatch capture = new();
    private readonly long[] ticks = new long[12], frames = new long[12];
    private readonly long[] elapsed = new long[12];
    private int attempts, count, events;
    private object? currentAttachment;
    private bool ownedPlacementVerified;
    internal void SetAttachment(DesktopWallpaperLayer.Observation layer, bool placementVerified = false)
    {
        currentAttachment = layer.Evidence;
        ownedPlacementVerified = placementVerified;
    }
    private long nextSample, lastFrame;
    internal bool Done => count >= 12 || attempts >= 36 || capture.ElapsedMilliseconds >= 18000;
    private long sequence;
    private bool checkpointWritten;
    private static readonly long processGeneration = ReadProcessGeneration();
    private static long ReadProcessGeneration()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return process.StartTime.ToUniversalTime().ToFileTimeUtc();
    }

    internal void Record(string state, bool attached, long commits, long loops, string presentation,
        object? details = null, bool archive = true)
    {
        try
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(new { schema=1, scope="owned_video_surface_secondary_only",
                state, attached, ownedPlacementVerified, layer = currentAttachment, commits, loops, presentation,
                elapsedMs=clock.ElapsedMilliseconds, observedUtc=DateTime.UtcNow, sequence=++sequence,
                processId=Environment.ProcessId, creationFileTime=processGeneration, videoSha256=videoHash, framesWritten=count,
                frameNumbers=frames[..count], captureUtcTicks=ticks[..count], captureElapsedMs=elapsed[..count],
                hardwareDecodeVerified=false, fullDesktopCaptured=false, details });
            try
            {
                if (archive && events < 24)
                {
                    using var f = Create($"{run}-{events++:00}-state.json");
                    f.Write(data);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            WriteCheckpoint(data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }

    private void WriteCheckpoint(byte[] data)
    {
        // Only this disposable pinned QA run gets a live checkpoint. One bounded
        // path per renderer generation; a failed write cannot replace another run.
        string live = Path.Combine(profileRoot, $"v21-wallpaper-{run}-latest.json");
        string pending = live + ".next";
        bool ownTemporary = false;
        try
        {
            using (var f = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { ownTemporary = true; f.Write(data); }
            if (checkpointWritten && (File.GetAttributes(live) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return;
            File.Move(pending, live, overwrite: checkpointWritten);
            ownTemporary = false;
            checkpointWritten = true;
        }
        finally
        {
            if (ownTemporary)
                try { File.Delete(pending); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private FileStream Create(string name) => new(Path.Combine(profileRoot,"v19-wallpaper-"+name),
        FileMode.CreateNew, FileAccess.Write, FileShare.Read);

    internal void Sample(ImageSource? source, long committedFrame, Func<bool> stillAttached)
    {
        if (Done || !Allowed(videoHash) || !stillAttached() || committedFrame <= 0 ||
            committedFrame == lastFrame || source is not (WriteableBitmap or D3DImage)) return;
        if (!capture.IsRunning) capture.Start();
        if (capture.ElapsedMilliseconds < nextSample) return;
        attempts++;
        nextSample = capture.ElapsedMilliseconds + 1250;
        lastFrame = committedFrame;
        try
        {
            const int w=320,h=180;
            var own = new DrawingVisual();
            using (var d = own.RenderOpen()) d.DrawImage(source, new Rect(0,0,w,h));
            var bmp = new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
            bmp.Render(own);
            var pixels = new byte[w*h*4];
            bmp.CopyPixels(pixels,w*4,0);
            int chromatic=0, dark=0, bright=0;
            for (int i=0;i<pixels.Length;i+=4)
            {
                if (pixels[i+3] != 255) return;
                int max=Math.Max(pixels[i],Math.Max(pixels[i+1],pixels[i+2]));
                int min=Math.Min(pixels[i],Math.Min(pixels[i+1],pixels[i+2]));
                if (max-min>25) chromatic++;
                if (max<120) dark++;
                if (max>160) bright++;
            }
            if (chromatic < w*h/10 || dark < 40 || bright < 40 || !stillAttached()) return;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var encoded = new MemoryStream();
            enc.Save(encoded);
            if (encoded.Length is < 128 or > 400000 || !stillAttached()) return;
            using (var file = Create($"{run}-frame-{count:00}.png"))
            {
                encoded.Position=0; encoded.CopyTo(file); file.Flush(true);
            }
            ticks[count]=DateTime.UtcNow.Ticks; elapsed[count]=clock.ElapsedMilliseconds;
            frames[count++]=committedFrame;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or System.Runtime.InteropServices.ExternalException or NotSupportedException)
        { /* Black/unavailable shared surfaces are not replaced with desktop screenshots. */ }
    }
}
