using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Nexora.Core;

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
    private readonly bool npm;
    public PreviewCleanup(string profile) : this(profile, false) { }
    internal PreviewCleanup(string profile, bool npm)
    {
        if (!Path.IsPathFullyQualified(profile) && npm) throw new InvalidDataException();
        this.npm = npm;
        root = Path.Combine(Path.GetFullPath(profile), npm ? @"npm-cache\_logs" : "mp4-preview-cache");
    }

    public static PreviewCleanup NpmLogs() =>
        new(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), true);

    private bool Eligible(string name) => !npm ? ValidName(name) :
        name.Length == 36 && name.EndsWith("-debug-0.log", StringComparison.Ordinal) &&
        DateTime.TryParseExact(name[..24], "yyyy-MM-dd'T'HH_mm_ss_fff'Z'",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var stamp) &&
        stamp < DateTime.UtcNow.AddDays(-30);

    private static string? LogReceipt(Stream input, CancellationToken token)
    {
        if (input.Length > 2097152) return null;
        Span<byte> header = stackalloc byte[14];
        input.ReadExactly(header);
        if (!header.SequenceEqual("0 verbose cli "u8)) return null;
        input.Position = 0;
        return Digest(input, token);
    }

    private static bool ValidName(string name) =>
        name.Length == 109 && name.StartsWith("preview-", StringComparison.Ordinal) &&
        name.EndsWith(".mp4", StringComparison.Ordinal) && name[40] == '-' &&
        Guid.TryParseExact(name.AsSpan(8, 32), "N", out _) && name[41..105].All(char.IsAsciiHexDigit);

    internal static bool IsManaged(string name) => ValidName(name);

    public PreparedPlan Prepare(CancellationToken token)
    {
        var (items, scanned, truncated) = Scan(token);
        return new PreparedPlan(this, items, scanned, truncated);
    }

    internal Candidate[] Plan(CancellationToken token) => Scan(token).Items;

    private (Candidate[] Items, int Scanned, bool Truncated) Scan(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return ([], 0, false);
        WallpaperLibrary.RequireLocal(root, false);
        if (!Directory.Exists(root)) return ([], 0, false);
        using var scope = PinDirectories();
        var candidates = new List<Candidate>();
        int scanned = 0;
        foreach (var path in Directory.EnumerateFiles(root))
        {
            token.ThrowIfCancellationRequested();
            if (scanned == 512) return (candidates.ToArray(), scanned, true);
            scanned++;
            string name = Path.GetFileName(path);
            if (!Eligible(name)) continue;
            try
            {
                using var handle = Open(name, false);
                if (Inspect(handle, name, scope.Identity) is not { } item) continue;
                if (npm)
                {
                    using var stream = new FileStream(handle, FileAccess.Read);
                    if (LogReceipt(stream, token) is not string hash) continue;
                    item = item with { Receipt = hash };
                }
                candidates.Add(item);
            }
            catch (Exception ex) when (Unavailable(ex)) { }
        }
        return (candidates.ToArray(), scanned, false);
    }

    private static bool Unavailable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException;

    private SafeFileHandle Open(string name, bool remove)
    {
        if (!Eligible(name)) throw new InvalidDataException();
        var path = Path.Combine(root, name);
        WallpaperLibrary.RequireLocal(path);
        // OPEN_EXISTING, no sharing, FILE_FLAG_OPEN_REPARSE_POINT, optional DELETE access.
        var h = CreateFileW(path, remove ? 0x80010000u : 0x80000000u, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (h.IsInvalid) { h.Dispose(); throw new IOException(); }
        return h;
    }

    // Hold each directory without FILE_SHARE_DELETE, root to leaf, until the
    // exclusive file handle is closed. Refuse aliases/reparse points rather than
    // trying to normalize them into an approved deletion scope.
    private DirectoryScope PinDirectories()
    {
        string drive = Path.GetPathRoot(root) ?? "";
        if (drive.Length != 3 || new DriveInfo(drive).DriveType != DriveType.Fixed)
            throw new InvalidDataException("A fixed local drive is required.");
        var chain = new Stack<string>();
        for (string? part = root; part is not null && part != drive; part = Path.GetDirectoryName(part))
            chain.Push(part);
        var scope = new DirectoryScope();
        try
        {
            foreach (var path in chain)
            {
                var h = CreateFileW(path, 0x80, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                scope.Handles.Add(h);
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

    private static bool MatchesPath(SafeFileHandle h, string path)
    {
        var actual = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(h, actual, (uint)actual.Capacity, 0);
        return length > 0 && length < actual.Capacity &&
            string.Equals(actual.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase);
    }

    private Candidate? Inspect(SafeFileHandle h, string name, DirectoryIdentity directory)
    {
        if (!MatchesPath(h, Path.Combine(root, name)) ||
            !GetFileInformationByHandle(h, out var info) || info.Links != 1 || info.Volume != directory.Volume ||
            (info.Attributes & ~(FileAttributes.Archive | FileAttributes.Normal)) != 0 ||
            info.SizeHigh != 0 || info.SizeLow is < 64 or > Mp4PreviewProbe.MaxBytes) return null;
        long modified = (long)info.WriteHigh << 32 | info.WriteLow;
        if (modified <= 0 || modified >= DateTime.UtcNow.AddDays(npm ? -30 : -7).ToFileTimeUtc()) return null;
        return new(name, info.SizeLow, modified, ((ulong)info.IdHigh << 32) | info.IdLow, info.Volume, directory);
    }

    internal Result Execute(IEnumerable<Candidate> plan, CancellationToken token, bool reportCancellation = false)
    {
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
                using var handle = Open(item.Name, true);
                if (Inspect(handle, item.Name, scope.Identity) != (item with { Receipt = null })) { skipped++; continue; }
                using var input = new FileStream(handle, FileAccess.Read);
                if (!npm) Mp4PreviewProbe.Inspect(input);
                var digest = npm ? LogReceipt(input, token) : Digest(input, token);
                if (reportCancellation && token.IsCancellationRequested) return new(removed, skipped, bytes, true);
                token.ThrowIfCancellationRequested();
                int delete = 1;
                if (digest == null || digest != (npm ? item.Receipt : item.Name[41..105]) || Inspect(handle, item.Name, scope.Identity) != (item with { Receipt = null }) ||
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

    private static string Digest(Stream input, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder buffer, uint size, uint flags);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoNative info);
    [DllImport("kernel32.dll")]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref int value, int size);
}
