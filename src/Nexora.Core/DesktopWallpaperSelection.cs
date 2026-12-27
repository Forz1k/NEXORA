using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

// A reference to one imported local media item, never a path or shell command.
// VideoHash is the historical content-SHA member; schema1 MP4 stays byte-compatible.
public enum DesktopWallpaperSource { Mp4, Gif }
// The display token prevents DISPLAY2 from silently targeting its replacement.
public sealed record DesktopWallpaperSelection(string Display, string TargetToken, string VideoHash,
    bool Accelerated = true, int Fps = 30, int Fit = 0, double Speed = 1,
    WallpaperQuality Quality = WallpaperQuality.Balanced, int CustomSize = 1080, int CustomRate = 30,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] DesktopWallpaperSource SourceKind = DesktopWallpaperSource.Mp4)
{
    public static string TokenFor(string monitorDeviceId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(monitorDeviceId)));

    [JsonIgnore] public bool Valid =>
        Display is { Length: >= 12 and <= 14 } && Display.StartsWith(@"\\.\DISPLAY", StringComparison.Ordinal) &&
        Display.AsSpan(11).Length > 0 && Display[11] is >= '1' and <= '9' && Display[11..].All(char.IsAsciiDigit) &&
        IsHash(TargetToken) && IsHash(VideoHash) && WallpaperPlaybackLimits.IsCustomRate(Fps) &&
        Fit is >= 0 and <= 2 && double.IsFinite(Speed) && Speed is >= .5 and <= 2 &&
        Enum.IsDefined(Quality) && Enum.IsDefined(SourceKind) &&
        (SourceKind != DesktopWallpaperSource.Gif || !Accelerated) && WallpaperPlaybackLimits.IsCustomSize(CustomSize) && WallpaperPlaybackLimits.IsCustomRate(CustomRate);

    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F');
}

// A saved, explicit, immutable copy of one local playlist. Names, paths and
// arbitrary executable/project references never cross into the worker.
public sealed record DesktopWallpaperPlaylist(string ListId, string SnapshotId, int Seconds, bool Shuffle,
    ImmutableArray<DesktopWallpaperSelection> Entries)
{
    public const int MaxEntries = 16;
    [JsonIgnore] public bool Valid => Guid.TryParseExact(ListId,"N",out _) && Guid.TryParseExact(SnapshotId,"N",out _) &&
        Seconds is >= WallpaperPlaylistStore.MinSeconds and <= WallpaperPlaylistStore.MaxSeconds &&
        !Entries.IsDefault && Entries.Length is >= 2 and <= MaxEntries &&
        Entries.All(x=>x is {Valid:true}) &&
        Entries.All(x=>x.Display==Entries[0].Display && x.TargetToken==Entries[0].TargetToken) &&
        Entries.Select(x=>(x.SourceKind,x.VideoHash)).Distinct().Count()==Entries.Length;
}

// Exactly two explicitly saved targets. One bounded MP4 or two GIFs;
// no cloned display, implicit primary fallback, or multi-playlist fan-out.
public sealed record DesktopWallpaperPair(string SnapshotId, ImmutableArray<DesktopWallpaperSelection> Entries)
{
    internal const long GifBytesPerTarget=48_000_000;
    [JsonIgnore] public bool Valid => Guid.TryParseExact(SnapshotId,"N",out _) && !Entries.IsDefault &&
        Entries.Length==2 && Entries.All(x=>x is {Valid:true}) &&
        Entries[0].Display!=Entries[1].Display && Entries[0].TargetToken!=Entries[1].TargetToken &&
        Entries.Count(x=>x.SourceKind==DesktopWallpaperSource.Mp4)<=1 &&
        Entries.All(x=>x.Fps<=30);
    internal static bool AllowsGif(GifPreviewSource source)=>source.Width is >0 and <=1920&&source.Height is >0 and <=1920&&
        source.FrameMilliseconds.Length is >=1 and <=120&&
        (long)source.Width*source.Height*source.FrameMilliseconds.Length*4<=GifBytesPerTarget;
    internal static bool AllowsVideo(Mp4PreviewProbe.Metadata media)=>
        WallpaperPlaybackLimits.For(WallpaperQuality.Balanced).AllowsVideo(media);
    internal bool Matches(DesktopWallpaperConfiguration loaded,string identity)=>
        Valid && loaded.Identity==identity && loaded.Pair is {} pair && pair.Valid &&
        pair.SnapshotId==SnapshotId && pair.Entries.SequenceEqual(Entries);
    internal bool MatchesTarget(DesktopWallpaperSelection choice,string? currentToken)=>
        Entries.Contains(choice) && choice.TargetToken==currentToken;
}

internal sealed record DesktopWallpaperConfiguration(DesktopWallpaperSelection? Selection, DesktopWallpaperPlaylist? Playlist, string Identity,
    DesktopWallpaperPair? Pair=null);

internal sealed class DesktopWallpaperSelectionConflictException(string message):IOException(message) { }

public sealed class DesktopWallpaperSelectionStore(string profileRoot)
{
    public const string FileName = "desktop-worker-wallpaper-v19.json";
    private sealed record Document(int Schema, DesktopWallpaperSelection? Selection,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] DesktopWallpaperPlaylist? Playlist = null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] DesktopWallpaperPair? Pair = null);
    private const int PlaylistMaximumBytes = 16 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false, MaxDepth = 6,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private string Root => Path.IsPathFullyQualified(profileRoot) ? profileRoot :
        throw new InvalidDataException("A verified profile root is required.");

    public DesktopWallpaperSelection? Load()
    {
        var configured=LoadConfiguration();
        // Legacy/V19 callers must never mistake an approved rotation for one
        // selected video. Only the worker's explicit plan reader admits it.
        if(configured.Playlist!=null||configured.Pair!=null)throw new InvalidDataException("Multiple entries are not a single selection.");
        return configured.Selection;
    }

    internal DesktopWallpaperConfiguration LoadConfiguration()
    {
        var path = Path.Combine(Root, FileName);
        WallpaperLibrary.RequireLocal(path, false);
        FileStream input;
        try { input = File.OpenRead(path); }
        catch (FileNotFoundException) { return new(null,null,""); }
        using (input)
        {
            _=WindowsCatalogFile.ReadIdentity(input,path);
            if (input.Length is < 2 or > PlaylistMaximumBytes) throw new InvalidDataException("Invalid worker selection size.");
            byte[] bytes=new byte[(int)input.Length];input.ReadExactly(bytes);
            if(input.ReadByte()!=-1)throw new InvalidDataException("Worker selection length changed.");
            var doc = JsonSerializer.Deserialize<Document>(bytes, Options);
            if (doc is null || doc.Selection is { Valid: false } ||
                !((doc.Schema == 1 && bytes.Length<=4096 && doc.Playlist is null && doc.Pair is null && (doc.Selection is null || doc.Selection.SourceKind == DesktopWallpaperSource.Mp4)) ||
                  (doc.Schema == 2 && bytes.Length<=4096 && doc.Playlist is null && doc.Pair is null && doc.Selection is { SourceKind: DesktopWallpaperSource.Gif }) ||
                  (doc.Schema == 3 && doc.Selection is null && doc.Pair is null && doc.Playlist is {Valid:true}) ||
                  (doc.Schema == 4 && bytes.Length<=4096 && doc.Selection is null && doc.Playlist is null && doc.Pair is {Valid:true})))
                throw new InvalidDataException("Invalid worker selection.");
            // Old schemas do not silently admit the new member, even null.
            // Schema3 is an app-written canonical snapshot, not an import
            // format with optional/missing fields or permissive reordering.
            if(doc.Schema is 3 or 4)
            {
                if(!bytes.AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(doc,Options)))
                    throw new InvalidDataException("Noncanonical multi-entry snapshot.");
            }
            else
            {
                using var legacy=JsonDocument.Parse(bytes);
                if(legacy.RootElement.TryGetProperty("Playlist",out _)||legacy.RootElement.TryGetProperty("Pair",out _))
                    throw new InvalidDataException("Multiple entries member in legacy selection.");
            }
            // Exact document bytes identify this explicitly saved snapshot;
            // this is a change fence, not a publisher signature or OS CAS.
            return new(doc.Selection,doc.Playlist,Convert.ToHexString(SHA256.HashData(bytes)),doc.Pair);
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
    public void SavePlaylist(DesktopWallpaperPlaylist playlist)
    {
        if(playlist is not {Valid:true})throw new InvalidDataException("Invalid worker playlist.");
        SaveDocument(new(3,null,playlist),overwrite:true);
    }
    internal void SavePair(DesktopWallpaperPair pair,DesktopWallpaperConfiguration expected)
    {
        if(pair is not {Valid:true}||expected.Selection is not {} first||first!=pair.Entries[0]||
            expected.Playlist!=null||expected.Pair!=null||expected.Identity.Length!=64)
            throw new InvalidDataException("A verified saved first selection is required.");
        SaveDocument(new(4,null,null,pair),overwrite:true,expected:expected);
    }
    private void Save(DesktopWallpaperSelection? selection, bool overwrite)
    {
        if (selection is { Valid: false }) throw new InvalidDataException("Invalid worker selection.");
        SaveDocument(new(selection?.SourceKind == DesktopWallpaperSource.Gif ? 2 : 1, selection),overwrite);
    }
    // Closed purpose and canonical fixed selection path, same lease for
    // every current Studio/V19/playlist/pair writer in the user session.
    internal static string WriterMutexName(string profileRoot)
    {
        string path=Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileRoot)),FileName);
        if(OperatingSystem.IsWindows())path=path.ToUpperInvariant();
        return "NEXORA.WorkerWallpaperSelection.v1."+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
    }
    private void SaveDocument(Document document,bool overwrite,DesktopWallpaperConfiguration? expected=null)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(document,Options);
        if(bytes.Length>(document.Schema==3?PlaylistMaximumBytes:4096))throw new InvalidDataException("Worker selection size limit.");
        var path = Path.Combine(Root, FileName);
        using var writer=new Mutex(false,WriterMutexName(Root));
        try
        {
            if(!writer.WaitOne(0))throw new DesktopWallpaperSelectionConflictException("Worker wallpaper selection is busy.");
        }
        catch(AbandonedMutexException)
        {writer.ReleaseMutex();throw new DesktopWallpaperSelectionConflictException("Worker wallpaper selection lease was abandoned.");}
        try
        {
            WallpaperLibrary.RequireLocal(Root);
            WallpaperLibrary.RequireLocal(path,false);
            VerifyExpected();
            // The same old fixed-file publication format and CreateNew GUID
            // stage, now serialized across all cooperating writers.
            var temp=Path.Combine(Root,$".worker-wallpaper-{Guid.NewGuid():N}.tmp");
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                try{stream.Write(bytes);stream.Flush(true);}
                catch{stream.Dispose();File.Delete(temp);throw;}
            }
            try
            {
                WallpaperLibrary.RequireLocal(path,false);
                VerifyExpected(); // after staging, before publication under lease
                File.Move(temp,path,overwrite);
            }
            finally{File.Delete(temp);}
        }
        finally{writer.ReleaseMutex();}
        // Exact old raw bytes AND first target must still be current. This
        // is the application's cooperating-writer fence, not an OS CAS
        // against a different/version-old or hostile process.
        void VerifyExpected()
        {
            if(expected is null)return;
            var current=LoadConfiguration();
            if(current.Identity!=expected.Identity||current.Selection!=expected.Selection||
                current.Playlist!=null||current.Pair!=null)
                throw new DesktopWallpaperSelectionConflictException("The saved first wallpaper selection changed.");
        }
    }

    internal string ImportedVideoPath(DesktopWallpaperSelection selection)
    {
        if(!selection.Valid||selection.SourceKind!=DesktopWallpaperSource.Mp4)throw new InvalidDataException("Invalid video selection.");
        return Path.Combine(Root,"video-library-v1",selection.VideoHash,"video.mp4");
    }

    public async Task<FileStream> OpenImportedAsync(DesktopWallpaperSelection selection, CancellationToken token, bool strictPlaylistIdentity=false, bool pairBudget=false)
    {
        if (!selection.Valid || selection.SourceKind != DesktopWallpaperSource.Mp4) throw new InvalidDataException("Invalid worker video selection.");
        token.ThrowIfCancellationRequested();
        // Never open a caller-provided location or a Workshop project. Reuse Studio's bounded
        // directory inventory, signature, geometry/rate policy and actual copied-file identity.
        var video = new WallpaperProjects(Root).List().SingleOrDefault(v =>
            string.Equals(Path.GetFileName(Path.GetDirectoryName(v.Path)), selection.VideoHash, StringComparison.Ordinal))
            ?? throw new InvalidDataException("The selected video is not in this Studio library.");
        if(strictPlaylistIdentity&&!string.Equals(video.Path,ImportedVideoPath(selection),StringComparison.Ordinal))
            throw new InvalidDataException("Playlist source path changed.");
        FileStream stream = strictPlaylistIdentity && OperatingSystem.IsWindows()
            ? NativeRuntimePackagePin.PinPackageFile(video.Path) : Mp4PreviewProbe.OpenVerified(video.Path, requireFinalPath: true);
        try
        {
            if(strictPlaylistIdentity)_=WindowsCatalogFile.ReadIdentity(stream,video.Path);
            var media=Mp4PreviewProbe.Inspect(stream);
            if (!WallpaperPlaybackLimits.For(selection.Quality, selection.CustomSize, selection.CustomRate)
                .AllowsVideo(media) || pairBudget&&!DesktopWallpaperPair.AllowsVideo(media))
                throw new InvalidDataException("Source exceeds the selected quality profile.");
            if (!string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)),
                selection.VideoHash, StringComparison.Ordinal)) throw new InvalidDataException("The imported video changed.");
            stream.Position = 0;
            return stream; // deny writes and delete for the entire session
        }
        catch { stream.Dispose(); throw; }
    }

    // Called with the fixed GIF library directory chain pinned by the desktop
    // worker. The exact same read handle remains owned until session retirement.
    internal async Task<(FileStream File,GifPreviewSource Source)> OpenImportedGifAsync(
        DesktopWallpaperSelection selection,CancellationToken token)
    {
        if (!selection.Valid || selection.SourceKind != DesktopWallpaperSource.Gif)
            throw new InvalidDataException("Invalid worker GIF selection.");
        token.ThrowIfCancellationRequested();
        string path = new StudioLibrary(Root).FindImportedGif(selection.VideoHash);
        FileStream input = OperatingSystem.IsWindows() ? NativeRuntimePackagePin.PinPackageFile(path) :
            new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            _=WindowsCatalogFile.ReadIdentity(input,path);
            if(input.Length is <26 or >GifPreviewProbe.MaximumEncodedBytes)
                throw new InvalidDataException("GIF size is outside the preview limit.");
            var bytes=new byte[(int)input.Length];
            await input.ReadExactlyAsync(bytes,token).ConfigureAwait(false);
            if(input.ReadByte()!=-1)throw new InvalidDataException("GIF length changed.");
            token.ThrowIfCancellationRequested();
            if(!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)),selection.VideoHash,StringComparison.Ordinal))
                throw new InvalidDataException("Imported animation changed.");
            var source=GifPreviewProbe.Parse(bytes);
            if(!WallpaperPlaybackLimits.For(selection.Quality,selection.CustomSize,selection.CustomRate)
                .AllowsGeometry(source.Width,source.Height))
                throw new InvalidDataException("GIF exceeds the selected quality profile.");
            token.ThrowIfCancellationRequested();
            input.Position=0;
            return (input,source);
        }
        catch{input.Dispose();throw;}
    }

}
