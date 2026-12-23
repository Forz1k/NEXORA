using Nexora.Core;
using System.Security.Cryptography;

internal static class DesktopWorkerWallpaperChecks
{
    internal static void Verify(string root, Func<byte[]> makeMp4)
    {
        const string display = @"\\.\DISPLAY2";
        string target = DesktopWallpaperSelection.TokenFor(@"synthetic-monitor-B");
        var store = new DesktopWallpaperSelectionStore(root);
        if (store.Load() != null) throw new Exception("Worker must be off by default.");
        byte[] source = makeMp4();
        string id = Convert.ToHexString(SHA256.HashData(source));
        var selected = new DesktopWallpaperSelection(display, target, id, true, 30, Quality: WallpaperQuality.Ultra);
        void Reject(Action action)
        {
            try { action(); } catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException
                or OperationCanceledException) { return; }
            throw new Exception("Invalid wallpaper state was accepted.");
        }
        foreach (var bad in new[] { selected with { VideoHash="../outside" }, selected with { Display=@"\\.\DISPLAY0" },
            selected with { Fps=1000 }, selected with { TargetToken="another screen" }, selected with { Speed=double.NaN } })
            Reject(() => store.Save(bad));
        if (store.AllowsSyntheticSurfaceCapture()) throw new Exception("No implicit capture.");
        string consent = Path.Combine(root,"v19-capture-own-surface.scope");
        File.WriteAllText(consent,"no");
        if (store.AllowsSyntheticSurfaceCapture()) throw new Exception("Loose capture permission.");
        File.WriteAllBytes(consent,"NEXORA-V19-SYNTHETIC-SURFACE"u8.ToArray());
        if (!store.AllowsSyntheticSurfaceCapture()) throw new Exception("Explicit fixture capture missing.");
        store.SaveNew(selected);
        Reject(() => store.SaveNew(selected with { Fps=15 }));
        if (store.Load() != selected) throw new Exception("Worker selection did not round-trip.");
        Reject(() => store.OpenImportedAsync(selected, default).GetAwaiter().GetResult().Dispose());
        var path = Path.Combine(root, "qa-owned-video.mp4");
        File.WriteAllBytes(path, source);
        new WallpaperProjects(root).ImportVideo(path, default);
        using (var clip = store.OpenImportedAsync(selected, default).GetAwaiter().GetResult())
            if (clip.Length != source.Length || clip.Position != 0) throw new Exception("Wrong decoder input.");
        Reject(() => store.OpenImportedAsync(selected, new CancellationToken(true)).GetAwaiter().GetResult().Dispose());
        string media = Path.Combine(root,"video-library-v1",id,"video.mp4");
        var changed = (byte[])source.Clone();
        changed[^1] ^= 1;
        File.WriteAllBytes(media,changed);
        Reject(() => store.OpenImportedAsync(selected, default).GetAwaiter().GetResult().Dispose());
        if (!File.ReadAllBytes(path).SequenceEqual(source)) throw new Exception("Read-only verification modified source.");
        store.Save(null);
        if (store.Load() != null) throw new Exception("Disable did not persist.");
        File.WriteAllText(Path.Combine(root,DesktopWallpaperSelectionStore.FileName), """{"Schema":1,"Schema":1,"Selection":null}""");
        Reject(() => _ = store.Load());
    }
}
