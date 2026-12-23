using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

// A reference to an imported local video, never a path or a shell command.
// The display token prevents DISPLAY2 from silently targeting its replacement.
public sealed record DesktopWallpaperSelection(string Display, string TargetToken, string VideoHash,
    bool Accelerated = true, int Fps = 30, int Fit = 0, double Speed = 1,
    WallpaperQuality Quality = WallpaperQuality.Balanced, int CustomSize = 1080, int CustomRate = 30)
{
    public static string TokenFor(string monitorDeviceId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(monitorDeviceId)));

    [JsonIgnore] public bool Valid =>
        Display is { Length: >= 12 and <= 14 } && Display.StartsWith(@"\\.\DISPLAY", StringComparison.Ordinal) &&
        Display.AsSpan(11).Length > 0 && Display[11] is >= '1' and <= '9' && Display[11..].All(char.IsAsciiDigit) &&
        IsHash(TargetToken) && IsHash(VideoHash) && WallpaperPlaybackLimits.IsCustomRate(Fps) &&
        Fit is >= 0 and <= 2 && double.IsFinite(Speed) && Speed is >= .5 and <= 2 &&
        Enum.IsDefined(Quality) && WallpaperPlaybackLimits.IsCustomSize(CustomSize) && WallpaperPlaybackLimits.IsCustomRate(CustomRate);

    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F');
}

public sealed class DesktopWallpaperSelectionStore(string profileRoot)
{
    public const string FileName = "desktop-worker-wallpaper-v19.json";
    private sealed record Document(int Schema, DesktopWallpaperSelection? Selection);
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false, MaxDepth = 4,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private string Root => Path.IsPathFullyQualified(profileRoot) ? profileRoot :
        throw new InvalidDataException("A verified profile root is required.");

    public DesktopWallpaperSelection? Load()
    {
        var path = Path.Combine(Root, FileName);
        WallpaperLibrary.RequireLocal(path, false);
        FileStream input;
        try { input = File.OpenRead(path); }
        catch (FileNotFoundException) { return null; }
        using (input)
        {
            WindowsLocalReadPath.Check(input, path);
            if (input.Length is < 2 or > 4096) throw new InvalidDataException("Invalid worker selection size.");
            var doc = JsonSerializer.Deserialize<Document>(input, Options);
            if (doc is not { Schema: 1 } || doc.Selection is { Valid: false })
                throw new InvalidDataException("Invalid worker selection.");
            return doc.Selection;
        }
    }

    public bool AllowsSyntheticSurfaceCapture()
    {
        try
        {
            string marker = Path.Combine(Root, "v19-capture-own-surface.scope");
            WallpaperLibrary.RequireLocal(marker);
            using var f=File.OpenRead(marker);
            WindowsLocalReadPath.Check(f, marker);
            ReadOnlySpan<byte> expected="NEXORA-V19-SYNTHETIC-SURFACE"u8;
            Span<byte> actual=stackalloc byte[expected.Length];
            if (f.Length!=expected.Length) return false;
            f.ReadExactly(actual);
            return actual.SequenceEqual(expected);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    public void Save(DesktopWallpaperSelection? selection) => Save(selection, overwrite:true);
    public void SaveNew(DesktopWallpaperSelection selection) => Save(selection, overwrite:false);
    private void Save(DesktopWallpaperSelection? selection, bool overwrite)
    {
        if (selection is { Valid: false }) throw new InvalidDataException("Invalid worker selection.");
        var path = Path.Combine(Root, FileName);
        WallpaperLibrary.RequireLocal(Root);
        WallpaperLibrary.RequireLocal(path, false);
        // Only a private fixed filename in the established profile can be replaced.
        var temp = Path.Combine(Root, $".worker-wallpaper-{Guid.NewGuid():N}.tmp");
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            try { JsonSerializer.Serialize(stream, new Document(1, selection), Options); stream.Flush(true); }
            catch { stream.Dispose(); File.Delete(temp); throw; }
        }
        try { File.Move(temp, path, overwrite); }
        finally { File.Delete(temp); }
    }

    public async Task<FileStream> OpenImportedAsync(DesktopWallpaperSelection selection, CancellationToken token)
    {
        if (!selection.Valid) throw new InvalidDataException("Invalid worker selection.");
        token.ThrowIfCancellationRequested();
        // Never open a caller-provided location or a Workshop project. Reuse Studio's bounded
        // directory inventory, signature, geometry/rate policy and actual copied-file identity.
        var video = new WallpaperProjects(Root).List().SingleOrDefault(v =>
            string.Equals(Path.GetFileName(Path.GetDirectoryName(v.Path)), selection.VideoHash, StringComparison.Ordinal))
            ?? throw new InvalidDataException("The selected video is not in this Studio library.");
        var stream = Mp4PreviewProbe.OpenVerified(video.Path, requireFinalPath: true);
        try
        {
            if (!WallpaperPlaybackLimits.For(selection.Quality, selection.CustomSize, selection.CustomRate)
                .AllowsVideo(Mp4PreviewProbe.Inspect(stream)))
                throw new InvalidDataException("Source exceeds the selected quality profile.");
            if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)),
                selection.VideoHash, StringComparison.Ordinal)) throw new InvalidDataException("The imported video changed.");
            stream.Position = 0;
            return stream; // deny writes and delete for the entire session
        }
        catch { stream.Dispose(); throw; }
    }
}
