using System.Buffers;
using System.Buffers.Binary;
using Kind = Nexora.Core.CareRegistry.Kind;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Nexora.Core;

internal sealed class CareScanBudget
{
    internal int RemainingFiles=4096, RemainingCandidates=512;
    internal bool Exhausted => RemainingFiles==0 || RemainingCandidates==0 || remaining==0;

    private long remaining=128L*1024*1024;
    internal bool TrySpend(long bytes) {
        if(bytes<0 || bytes>remaining){remaining=0;return false;}
        remaining-=bytes;return true;
    }
}
public sealed class PreviewCleanup
{
    internal sealed record Candidate(string Name, long Size, long Modified, ulong Id, uint Volume, DirectoryIdentity Root, string? Receipt = null);
    internal readonly record struct DirectoryIdentity(uint Volume, ulong Id);
    public sealed record PreviewItem(string Id, long LogicalBytes);
    public sealed record Result(int Removed, int Skipped, long LogicalBytes, bool Cancelled = false);

    // Contains exactly the file identities seen before confirmation. It has no public
    // path-taking apply API, cannot be edited or replayed, and never sweeps fresh files.
    public sealed class PreparedPlan
    {
        private readonly PreviewCleanup owner;
        private Candidate[]? items;
        public int Count { get; }
        public IReadOnlyList<PreviewItem> Files { get; }
        public long LogicalBytes { get; }
        public int Scanned { get; }
        public bool Truncated { get; }

        internal string? VolumeRoot => Path.GetPathRoot(owner.root);
        internal PreparedPlan(PreviewCleanup owner, Candidate[] items, int scanned, bool truncated)
        {
            this.owner = owner;
            this.items = items;
            Count = items.Length;
            Files = Array.AsReadOnly(items.Select(item => new PreviewItem(item.Name, item.Size)).ToArray());
            LogicalBytes = items.Sum(item => item.Size);
            Scanned = scanned;
            Truncated = truncated;
        }

        public Result Apply(CancellationToken token, IReadOnlySet<string>? excludedNames = null)
        {
            var approved = Interlocked.Exchange(ref items, null) ??
                throw new InvalidOperationException("The cleanup plan has already been used.");
            var selected = excludedNames is null ? approved : approved.Where(item => !excludedNames.Contains(item.Name)).ToArray();
            return owner.Execute(selected, token, reportCancellation: true);
        }
    }
    private readonly string root;
    private readonly Kind kind;
    private readonly CareScanBudget? budget;
    private readonly string? process;
    public PreviewCleanup(string profile) : this(profile, Kind.Video, null) { }
    internal PreviewCleanup(string profile, bool npm) : this(profile, npm ? Kind.Npm : Kind.Video, null) { }
    internal PreviewCleanup(string profile, Kind rule, string? image, string? store = null, CareScanBudget? budget=null)
    {
        if (!Path.IsPathFullyQualified(profile) && rule != Kind.Video) throw new InvalidDataException();
        this.budget=budget;
        kind = rule;
        process = image;
        string folder = rule switch
        {
            Kind.ChromiumHttp when store == @"Cache\Cache_Data" => store,
            Kind.FirefoxHttp when store == @"cache2\entries" => store,
            Kind.Vsix when store == @"Code\CachedExtensionVSIXs" => store,
            Kind.GoBuild when store != null && Regex.IsMatch(store, @"\Ago-build\\[0-9a-f]{2}\z") => store,
            Kind.MsbuildFailure when store != null && Regex.IsMatch(store,@"\ATemp\\MSBuildTemp[\p{L}\p{Nd}_. -]{0,80}\z") => store,
            Kind.JavaFatal when store=="Temp" => store,
            Kind.FirefoxThumb when store=="thumbnails" => store,
            Kind.NexoraLogArchive when string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(profile)),
                "NEXORA",StringComparison.OrdinalIgnoreCase) => "",
            Kind.NpmTarball when store != null && Regex.IsMatch(store,@"\Anpm-cache\\_cacache\\content-v2\\sha512(\\[a-f0-9]{2}){2}\z") => store,
            Kind.NuGet when store == CareRegistry.NuGetFeed => store,
            Kind.Pip when store != null && Regex.IsMatch(store, @"\Apip\\Cache\\http-v2(\\[a-f0-9]){5}\z") => store,
            Kind.Code when store != null && Regex.IsMatch(store, @"\ACode\\logs\\20\d{6}T\d{6}\z") => store,
            Kind.Video => "mp4-preview-cache",
            Kind.Npm => @"npm-cache\_logs",
            Kind.Msi => "Temp",
            Kind.Dump => "CrashDumps",
            Kind.Level when store != null && CareRegistry.Stores.Contains(store) => store,
            _ => throw new InvalidDataException()
        };
        root = Path.Combine(Path.GetFullPath(profile), folder);
    }

    public static PreviewCleanup NpmLogs() =>
        new(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), true);

    private bool Eligible(string name) => kind switch
    {
        Kind.ChromiumHttp => Regex.IsMatch(name, @"\A[0-9a-f]{16}_0\z"),
        Kind.FirefoxHttp => Regex.IsMatch(name, @"\A[0-9A-F]{40}\z"),
        Kind.MsbuildFailure => CareFormatsV9.DiagnosticPid(name,true)!=null,
        Kind.JavaFatal => CareFormatsV9.DiagnosticPid(name,false)!=null,
        Kind.NpmTarball => Regex.IsMatch(name, @"\A[a-f0-9]{124}\z"),
        Kind.FirefoxThumb or Kind.NexoraLogArchive => IsNormalizedLeaf(kind,name),
        Kind.Vsix => CareFormatsV9.VsixName(name),
        Kind.GoBuild => Regex.IsMatch(name, @"\A[0-9a-f]{64}-d\z") && Path.GetFileName(root)==name[..2],
        Kind.NuGet => Regex.IsMatch(name, @"\A(service_index|repository_signatures_5\.0\.0|(?:list|nupkg)_[a-z0-9._-]{1,160})\.dat\z"),
        Kind.Pip => Regex.IsMatch(name, @"\A[0-9a-f]{56}\.body\z") &&
            root.EndsWith(string.Join("\\",name.Take(5)), StringComparison.Ordinal),
        Kind.Code => name is "main.log" or "sharedprocess.log" or "telemetry.log" or "ptyhost.log",
        Kind.Video or Kind.Msi or Kind.Dump => IsNormalizedLeaf(kind,name),
        Kind.Level => name == "LOG.old",
        Kind.Npm => name.Length == 36 && name.EndsWith("-debug-0.log", StringComparison.Ordinal) &&
            DateTime.TryParseExact(name[..24], "yyyy-MM-dd'T'HH_mm_ss_fff'Z'",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var stamp) &&
            stamp < DateTime.UtcNow.AddDays(-30),
        _ => false
    };

    private string? LogReceipt(string name, Stream input, CancellationToken token, CareFormatComparison? comparison = null)
    {
        bool recognized = comparison?.Observe(kind, name, input, token) ?? CareFormatComparison.Recognized(kind, name, input);
        if(!recognized)return null;
        if(kind == Kind.NpmTarball) {
            string key=Path.GetFileName(Path.GetDirectoryName(root))+Path.GetFileName(root)+name;
            if(!key.Equals(Digest(input,token,HashAlgorithmName.SHA512),StringComparison.OrdinalIgnoreCase))return null;
            input.Position=0;
        }
        string digest=Digest(input,token);
        return CareFormatsV9.MatchesDigest(kind,name,digest)?digest:null;
    }

    private bool Standalone(string name)
    {
        if(kind!=Kind.ChromiumHttp)return true;
        // Don't detach a side stream or sparse ranges. Refuse on access errors, not File.Exists(false).
        foreach(string suffix in new[]{"_1","_s"}) {
            try { File.GetAttributes(Path.Combine(root,name[..16]+suffix)); return false; }
            catch(FileNotFoundException) {}
        }
        return true;
    }

    private bool IsInactive() => process == null || CareRegistry.Closed(process) && (kind switch
    {
        Kind.Dump => CareRegistry.Closed("WerFaultSecure"),
        Kind.NuGet => CareRegistry.Closed("nuget") && CareRegistry.Closed("devenv") && CareRegistry.Closed("MSBuild"),
        Kind.MsbuildFailure => CareRegistry.Closed("dotnet") && CareRegistry.Closed("devenv"),
        Kind.JavaFatal => CareRegistry.Closed("javaw"),
        Kind.GoBuild => CareRegistry.Closed("compile") && CareRegistry.Closed("link"),
        Kind.Pip => CareRegistry.Closed("pip") && CareRegistry.Closed("pythonw"),
        _ => true
    });

    private FileStream? RequireInactive()
    {
        if (!IsInactive()) throw new IOException("Application running or unavailable");
        if (kind != Kind.Level) return null;
        string path = Path.Combine(root, "LOCK");
        WallpaperLibrary.RequireLocal(path);
        if (!File.Exists(Path.Combine(root,"CURRENT"))) throw new InvalidDataException("Unknown store");
        var handle = CreateFileW(NativePath(path), 0x80000000u, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid || !MatchesPath(handle, path) || !GetFileInformationByHandle(handle, out var info) ||
                info.Links != 1 || (info.Attributes & ~(FileAttributes.Archive | FileAttributes.Normal)) != 0)
                throw new IOException("Busy or unsafe store");
            return new FileStream(handle, FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }

    private static bool ValidName(string name) =>
        name.Length == 109 && name.StartsWith("preview-", StringComparison.Ordinal) &&
        name.EndsWith(".mp4", StringComparison.Ordinal) && name[40] == '-' &&
        Guid.TryParseExact(name.AsSpan(8, 32), "N", out _) && name[41..105].All(char.IsAsciiHexDigit);

    internal static bool IsNormalizedLeaf(Kind kind,string name) => kind switch {
        Kind.Video => ValidName(name),
        Kind.MsbuildFailure => CareFormatsV9.DiagnosticPid(name,true) != null,
        Kind.JavaFatal => CareFormatsV9.DiagnosticPid(name,false) != null,
        Kind.Msi => name.All(char.IsAscii) && Regex.IsMatch(name, @"\AMSI[0-9a-f]{4,8}\.log\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
        Kind.Dump => Regex.IsMatch(name, @"\A[A-Za-z0-9_.-]{1,90}\.exe\.[1-9][0-9]{0,9}\.dmp\z"),
        Kind.FirefoxHttp => name.Length==40 && name.All(c=>char.IsAsciiDigit(c) || c is >= 'A' and <= 'F'),
        Kind.ChromiumHttp => name.Length==18 && name.EndsWith("_0",StringComparison.Ordinal) && name[..16].All(c=>char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'),
        Kind.FirefoxThumb => CareFormatsV9.IsThumbnailName(name),
        Kind.NexoraLogArchive => name == CareArchiveObservation.Leaf,
        _ => false
    };
    internal static bool IsManaged(string name) => ValidName(name);

    public PreparedPlan Prepare(CancellationToken token) => Prepare(token, comparison: null);

    internal PreparedPlan Prepare(CancellationToken token, CareFormatComparison? comparison)
    {
        if(kind==Kind.NexoraLogArchive)throw new InvalidOperationException("Archive observer has no cleanup receipt.");
        var (items, scanned, truncated) = Scan(token, comparison);
        return new PreparedPlan(this, items, scanned, truncated);
    }

    private sealed class PreviewAudit(long cutoff)
    {
        internal readonly long Cutoff = cutoff;
        internal long Blocked, Excluded;
        internal long ThumbnailBytesLeft = 64 * 1024 * 1024;
    }

    internal PreviewPlanView ObservePreviewPlan(long cutoff, CancellationToken token)
    {
        var items = new List<PreviewPlanFact>();
        var report = ObservePlanPages(cutoff, token, items.AddRange);
        return new(items, report.State == PreviewScanState.Complete, report.Blocked, report.Excluded);
    }

    // Streaming read-only path. Production Prepare/Apply and its confirmation budgets are unchanged.
    internal PreviewScanReport ObservePlanPages(long cutoff, CancellationToken token,
        Action<IReadOnlyList<PreviewPlanFact>> emit, Action<int>? progress = null, int limit = PreviewScanReport.MaxEntries)
    {
        if (kind is not (Kind.Video or Kind.Msi or Kind.Dump or Kind.MsbuildFailure or Kind.JavaFatal or Kind.ChromiumHttp or Kind.FirefoxHttp or Kind.FirefoxThumb or Kind.NexoraLogArchive) || cutoff <= 0 ||
            limit is < 1 or > PreviewScanReport.MaxEntries ||
            CareRegistry.BrowserPlan(kind) && limit > CareRegistry.FirefoxThumbnailEntryLimit ||
            kind == Kind.NexoraLogArchive && limit > CareArchiveObservation.EntryLimit)
            throw new InvalidOperationException("Unsupported normalized rule.");
        var audit = new PreviewAudit(cutoff);
        var page = new List<PreviewPlanFact>(64);
        int visited = 0, selected = 0;
        var state = PreviewScanState.Complete;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!OperatingSystem.IsWindows()) return new(PreviewScanState.Partial, 0, 0, 1, 0);
            WallpaperLibrary.RequireLocal(root, false);
            using var scope = PinDirectories();
            // Count all immediate entries, including directories; no recursion or implicit
            // inaccessible-entry skipping. Same namespace denominator as native NTFS cursor.
            foreach (var path in Directory.EnumerateFileSystemEntries(root))
            {
                token.ThrowIfCancellationRequested();
                if (visited == limit) { state = PreviewScanState.Partial; break; }
                ++visited;
                var name = Path.GetFileName(path);
                if (Eligible(name))
                {
                    try
                    {
                        using var guard = RequireInactive();
                        if ((File.GetAttributes(path) & FileAttributes.Directory) != 0) audit.Excluded++;
                        else
                        {
                            using var handle = Open(name, false);
                            if (Inspect(handle, name, scope.Identity, audit) is { } item)
                            {
                                bool ok = true;
                                if ((kind is Kind.ChromiumHttp or Kind.FirefoxHttp) && (item.Size > CareFormatsV9.MaxFile || !Standalone(name)) ||
                                    kind == Kind.FirefoxThumb && item.Size > 2 * 1024 * 1024 ||
                                    kind == Kind.NexoraLogArchive && item.Size is < CareArchiveObservation.MinBytes or > CareArchiveObservation.MaxBytes)
                                {
                                    audit.Excluded++; ok = false;
                                }
                                else if (CareRegistry.BrowserPlan(kind) && item.Size > audit.ThumbnailBytesLeft)
                                {
                                    audit.Blocked++; ok = false;
                                }
                                else if (kind != Kind.Video)
                                {
                                    if (CareRegistry.BrowserPlan(kind)) audit.ThumbnailBytesLeft -= item.Size;
                                    using var input = new FileStream(handle, FileAccess.Read);
                                    ok = kind is Kind.FirefoxHttp or Kind.ChromiumHttp ? CareFormatsV9.IsNormalizedHttp(kind, name, input) :
                                        kind == Kind.NexoraLogArchive ? CareArchiveObservation.Complete(input) :
                                        CareFormatComparison.Recognized(kind, name, input);
                                    if (!ok) audit.Excluded++;
                                }
                                if (ok)
                                {
                                    page.Add(new(item.Name, item.Volume, item.Id, item.Modified, item.Size));
                                    selected++;
                                }
                            }
                        }
                    }
                    catch (Exception ex) when (Unavailable(ex)) { audit.Blocked++; }
                }
                else audit.Excluded++;
                if (visited % 64 == 0) { Flush(); progress?.Invoke(visited); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { state = PreviewScanState.Cancelled; }
        catch (Exception ex) when (Unavailable(ex)) { audit.Blocked++; state = PreviewScanState.Partial; }
        Flush();
        if (token.IsCancellationRequested) state = PreviewScanState.Cancelled;
        else if (audit.Blocked > 0) state = PreviewScanState.Partial;
        progress?.Invoke(visited);
        return new(state, visited, selected, audit.Blocked, audit.Excluded);
        void Flush()
        {
            if (page.Count == 0) return;
            var rows = page.ToArray();
            page.Clear();
            emit(rows);
        }
    }

    internal Candidate[] Plan(CancellationToken token) => kind == Kind.NexoraLogArchive
        ? throw new InvalidOperationException("Archive observer has no cleanup receipt.") : Scan(token).Items;

    private (Candidate[] Items, int Scanned, bool Truncated) Scan(CancellationToken token, CareFormatComparison? comparison = null, PreviewAudit? audit = null)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return ([], 0, false);
        WallpaperLibrary.RequireLocal(root, false);
        if (!Directory.Exists(root))
        {
            if (audit is null) return ([], 0, false);
            audit.Blocked++;
            return ([], 0, true);
        }
        using var scope = PinDirectories();
        var candidates = new List<Candidate>();
        int scanned = 0;
        foreach (var path in Directory.EnumerateFiles(root))
        {
            token.ThrowIfCancellationRequested();
            if (scanned == 512 || budget?.Exhausted == true) return (candidates.ToArray(), scanned, true);
            scanned++;
            if(budget != null)budget.RemainingFiles--;
            string name = Path.GetFileName(path);
            bool eligible = Eligible(name);
            bool observeOnly = !eligible && comparison is not null && kind == Kind.Dump &&
                CareFormatComparison.IsObservationOnlyDumpLeaf(name);
            if (!eligible && !observeOnly)
            {
                if (audit is not null) audit.Excluded++;
                continue;
            }
            bool beganFormat = false;
            try
            {
                using var guard = RequireInactive();
                using var handle = Open(name, false, observeOnly);
                if (Inspect(handle, name, scope.Identity, audit) is not { } item)
                {
                    comparison?.NoteInaccessible(kind, observeOnly, precheck: true);
                    continue;
                }
                if (observeOnly)
                {
                    using var read = new FileStream(handle, FileAccess.Read);
                    beganFormat = true;
                    _ = comparison!.Observe(kind, name, read, token, observationOnly: true);
                    continue; // Never issue a receipt or add to the C# approved list.
                }
                if (kind != Kind.Video)
                {
                    if (budget!=null && !budget.TrySpend(item.Size)) return (candidates.ToArray(),scanned,true);
                    using var stream = new FileStream(handle, FileAccess.Read);
                    if (!Standalone(name)) continue;
                    beganFormat = comparison is not null && CareFormatComparison.Supports(kind);
                    if (LogReceipt(name, stream, token, comparison) is not string hash) continue;
                    item = item with { Receipt = hash };
                }
                candidates.Add(item);
                if(budget!=null)budget.RemainingCandidates--;
            }
            catch (Exception ex) when (Unavailable(ex))
            {
                if (!beganFormat) comparison?.NoteInaccessible(kind, observeOnly);
                if (audit is not null) audit.Blocked++;
            }
        }
        return (candidates.ToArray(), scanned, false);
    }

    private static bool Unavailable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException;

    private SafeFileHandle Open(string name, bool remove, bool observeOnly = false)
    {
        if (!Eligible(name) &&
            (remove || !observeOnly || kind != Kind.Dump || !CareFormatComparison.IsObservationOnlyDumpLeaf(name)))
            throw new InvalidDataException();
        var path = Path.Combine(root, name);
        WallpaperLibrary.RequireLocal(path);
        // OPEN_EXISTING, no sharing, FILE_FLAG_OPEN_REPARSE_POINT, optional DELETE access.
        var h = CreateFileW(NativePath(path), remove ? 0x80010000u : 0x80000000u, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (h.IsInvalid) { h.Dispose(); throw new IOException(); }
        return h;
    }

    // Hold each directory without FILE_SHARE_DELETE, root to leaf, until the
    // exclusive file handle is closed. Refuse aliases/reparse points rather than
    // trying to normalize them into an approved deletion scope.
    private DirectoryScope PinDirectories() => PinDirectories(root, observation: false)!;

    internal static IDisposable? PinForObservation(string path) => PinDirectories(Path.GetFullPath(path), observation: true);

    internal static bool HasOrdinaryProfileMarker(string profileDirectory, bool chromium=false)
    {
        using var parent = PinForObservation(profileDirectory);
        if (parent is null) return false;
        string path = Path.Combine(profileDirectory, chromium ? "Preferences" : "prefs.js");
        using var handle=CreateFileW(NativePath(path),0x80,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        if (handle.IsInvalid) return false;
        return MatchesPath(handle,path) && GetFileInformationByHandle(handle,out var item) &&
            (item.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0 &&
            item.Links == 1;
    }

    private static DirectoryScope? PinDirectories(string root, bool observation)
    {
        string drive = Path.GetPathRoot(root) ?? "";
        if (drive.Length != 3 || new DriveInfo(drive).DriveType != DriveType.Fixed ||
            observation && !new DriveInfo(drive).DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A fixed local drive is required.");
        var chain = new Stack<string>();
        for (string? part = root; part is not null && part != drive; part = Path.GetDirectoryName(part))
            chain.Push(part);
        var scope = new DirectoryScope();
        try
        {
            foreach (var path in chain)
            {
                var h = CreateFileW(NativePath(path), 0x80, observation ? 1u : 3u, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                int error=Marshal.GetLastPInvokeError();
                scope.Handles.Add(h);
                if(observation && h.IsInvalid && error is 2 or 3) { scope.Dispose(); return null; }
                if (h.IsInvalid || !MatchesPath(h, path) || !GetFileInformationByHandle(h, out var item) ||
                    (item.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) != FileAttributes.Directory)
                    throw new InvalidDataException("Cleanup directory changed or is not accessible.");
                scope.Identity = new(item.Volume, (ulong)item.IdHigh << 32 | item.IdLow);
            }
            return scope;
        }
        catch { scope.Dispose(); throw; }
    }

    private sealed class DirectoryScope : IDisposable
    {
        internal readonly List<SafeFileHandle> Handles = [];
        internal DirectoryIdentity Identity;
        public void Dispose()
        {
            for (int i = Handles.Count - 1; i >= 0; i--) Handles[i].Dispose();
        }
    }

    // The managed checks above already restricted these canonical paths to a local drive.
    // Use the extended DOS form for Win32 I/O as well as comparison: content-addressed
    // cache entries can exceed MAX_PATH without containing any overlong component.
    private static string NativePath(string localPath) => @"\\?\" + localPath;

    private static bool MatchesPath(SafeFileHandle h, string path)
    {
        // Exact equality requires the same UTF-16 length. Windows returns a required
        // size including NUL when the buffer is too short; that cannot be a match.
        // Never allocate 32K characters per leaf on ordinary short paths.
        string expected = NativePath(path);
        if (expected.Length >= 32768) return false;
        int capacity = expected.Length + 1;
        var actual = new StringBuilder(capacity);
        uint length = GetFinalPathNameByHandleW(h, actual, (uint)capacity, 0);
        return length == expected.Length && length > 0 &&
            string.Equals(actual.ToString(), expected, StringComparison.OrdinalIgnoreCase);
    }

    private Candidate? Inspect(SafeFileHandle h, string name, DirectoryIdentity directory, PreviewAudit? audit = null)
    {
        if (!MatchesPath(h, Path.Combine(root, name)) || !GetFileInformationByHandle(h, out var info) ||
            info.Volume != directory.Volume)
        {
            if (audit is not null) audit.Blocked++;
            return null;
        }
        if (info.Links != 1 || (info.Attributes & ~(FileAttributes.Archive | FileAttributes.Normal)) != 0 ||
            info.SizeHigh != 0 || info.SizeLow is < 64 or > Mp4PreviewProbe.MaxBytes)
        {
            if (audit is not null) audit.Excluded++;
            return null;
        }
        if ((audit is not null || kind is Kind.Msi or Kind.Dump || CareFormatsV9.IsNew(kind)) &&
            !HasOnlyUnnamedStream(h, info.SizeLow))
        {
            if (audit is not null) audit.Blocked++;
            return null;
        }
        long modified = (long)info.WriteHigh << 32 | info.WriteLow;
        long cutoff = audit?.Cutoff ?? DateTime.UtcNow.AddDays(kind != Kind.Video ? -30 : -7).ToFileTimeUtc();
        if (modified <= 0 || modified >= cutoff)
        {
            if (audit is not null) audit.Excluded++;
            return null;
        }
        return new(name, info.SizeLow, modified, ((ulong)info.IdHigh << 32) | info.IdLow, info.Volume, directory);
    }

    private static bool HasOnlyUnnamedStream(SafeFileHandle h, long expectedSize)
    {
        const int fileStreamInfo = 7, headerSize = 24;
        var data = new byte[128];
        if (!GetFileInformationByHandleEx(h, fileStreamInfo, data, (uint)data.Length) ||
            BinaryPrimitives.ReadUInt32LittleEndian(data) != 0 ||
            BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(8)) != expectedSize) return false;
        uint nameLength = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        return nameLength == 0 || nameLength == 14 &&
            data.AsSpan(headerSize, (int)nameLength).SequenceEqual(":\0:\0$\0D\0A\0T\0A\0"u8);
    }

    internal Result Execute(IEnumerable<Candidate> plan, CancellationToken token, bool reportCancellation = false)
    {
        if(kind==Kind.NexoraLogArchive)throw new InvalidOperationException("Archive observer cannot delete.");
        int removed = 0, skipped = 0;
        long bytes = 0;
        foreach (var item in plan)
        {
            if (reportCancellation && token.IsCancellationRequested) return new(removed, skipped, bytes, true);
            token.ThrowIfCancellationRequested();
            try
            {
                using var scope = PinDirectories();
                if (scope.Identity != item.Root) { skipped++; continue; }
                using var guard = RequireInactive();
                using var handle = Open(item.Name, true);
                if (Inspect(handle, item.Name, scope.Identity) != (item with { Receipt = null })) { skipped++; continue; }
                using var input = new FileStream(handle, FileAccess.Read);
                if (kind == Kind.Video) Mp4PreviewProbe.Inspect(input);
                var digest = kind != Kind.Video ? LogReceipt(item.Name, input, token) : Digest(input, token);
                if (reportCancellation && token.IsCancellationRequested) return new(removed, skipped, bytes, true);
                token.ThrowIfCancellationRequested();
                int delete = 1;
                if (!IsInactive() || !Standalone(item.Name) || digest == null || digest != (kind != Kind.Video ? item.Receipt : item.Name[41..105]) || Inspect(handle, item.Name, scope.Identity) != (item with { Receipt = null }) ||
                    !SetFileInformationByHandle(handle, 4, ref delete, sizeof(int))) { skipped++; continue; }
                removed++;
                bytes += item.Size;
            }
            catch (OperationCanceledException) when (reportCancellation && token.IsCancellationRequested)
            { return new(removed, skipped, bytes, true); }
            catch (Exception ex) when (Unavailable(ex)) { skipped++; }
        }
        return new(removed, skipped, bytes);
    }

    private static string Digest(Stream input, CancellationToken token, HashAlgorithmName? algorithm=null)
    {
        using var hash = IncrementalHash.CreateHash(algorithm??HashAlgorithmName.SHA256);
        byte[] chunk = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                int read = input.Read(chunk, 0, 65536);
                if (read == 0) return Convert.ToHexString(hash.GetHashAndReset());
                hash.AppendData(chunk.AsSpan(0, read));
            }
        }
        finally { ArrayPool<byte>.Shared.Return(chunk, clearArray: true); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoNative
    {
        public FileAttributes Attributes;
        public uint CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IdHigh, IdLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder buffer, uint size, uint flags);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoNative info);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, [Out] byte[] buffer, uint size);
    [DllImport("kernel32.dll")]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref int value, int size);
}
