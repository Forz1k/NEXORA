using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Nexora.Core;

// Only our v2 cache names are eligible. Older copies lack a content receipt.
public sealed class PreviewCleanup(string profile)
{
    internal sealed record Candidate(string Name, long Size, long Modified, ulong Id, uint Volume);
    public sealed record Result(int Removed, int Skipped, long LogicalBytes, bool Cancelled = false);

    // Contains exactly the file identities seen before confirmation. It has no public
    // path-taking apply API, cannot be edited or replayed, and never sweeps fresh files.
    public sealed class PreparedPlan
    {
        private readonly PreviewCleanup owner;
        private Candidate[]? items;
        public int Count { get; }
        public long LogicalBytes { get; }
        public int Scanned { get; }
        public bool Truncated { get; }

        internal PreparedPlan(PreviewCleanup owner, Candidate[] items, int scanned, bool truncated)
        {
            this.owner = owner;
            this.items = items;
            Count = items.Length;
            LogicalBytes = items.Sum(item => item.Size);
            Scanned = scanned;
            Truncated = truncated;
        }

        public Result Apply(CancellationToken token)
        {
            var approved = Interlocked.Exchange(ref items, null) ??
                throw new InvalidOperationException("The cleanup plan has already been used.");
            return owner.Execute(approved, token, reportCancellation: true);
        }
    }
    private readonly string root = Path.Combine(Path.GetFullPath(profile), "mp4-preview-cache");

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
        var candidates = new List<Candidate>();
        int scanned = 0;
        foreach (var path in Directory.EnumerateFiles(root))
        {
            token.ThrowIfCancellationRequested();
            if (scanned == 512) return (candidates.ToArray(), scanned, true);
            scanned++;
            string name = Path.GetFileName(path);
            if (!ValidName(name)) continue;
            try
            {
                using var handle = Open(name, false);
                if (Inspect(handle, name) is { } item) candidates.Add(item);
            }
            catch (Exception ex) when (Unavailable(ex)) { }
        }
        return (candidates.ToArray(), scanned, false);
    }

    private static bool Unavailable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException;

    private SafeFileHandle Open(string name, bool remove)
    {
        if (!ValidName(name)) throw new InvalidDataException();
        var path = Path.Combine(root, name);
        WallpaperLibrary.RequireLocal(path);
        // OPEN_EXISTING, no sharing, FILE_FLAG_OPEN_REPARSE_POINT, optional DELETE access.
        var h = CreateFileW(path, remove ? 0x80010000u : 0x80000000u, 0, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (h.IsInvalid) { h.Dispose(); throw new IOException(); }
        return h;
    }

    private Candidate? Inspect(SafeFileHandle h, string name)
    {
        var path = Path.Combine(root, name);
        var actual = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(h, actual, (uint)actual.Capacity, 0);
        if (length == 0 || length >= actual.Capacity ||
            !string.Equals(actual.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase) ||
            !GetFileInformationByHandle(h, out var info) || info.Links != 1 ||
            (info.Attributes & ~(FileAttributes.Archive | FileAttributes.Normal)) != 0 ||
            info.SizeHigh != 0 || info.SizeLow is < 64 or > Mp4PreviewProbe.MaxBytes) return null;
        long modified = (long)info.WriteHigh << 32 | info.WriteLow;
        if (modified <= 0 || modified >= DateTime.UtcNow.AddDays(-7).ToFileTimeUtc()) return null;
        return new(name, info.SizeLow, modified, ((ulong)info.IdHigh << 32) | info.IdLow, info.Volume);
    }

    public Result Run(CancellationToken token) => Execute(Plan(token), token);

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
                using var handle = Open(item.Name, true);
                if (Inspect(handle, item.Name) != item) { skipped++; continue; }
                using var input = new FileStream(handle, FileAccess.Read);
                Mp4PreviewProbe.Inspect(input);
                var digest = Convert.ToHexString(SHA256.HashData(input));
                if (reportCancellation && token.IsCancellationRequested) return new(removed, skipped, bytes, true);
                token.ThrowIfCancellationRequested();
                int delete = 1;
                if (digest != item.Name[41..105] || Inspect(handle, item.Name) != item ||
                    !SetFileInformationByHandle(handle, 4, ref delete, sizeof(int))) { skipped++; continue; }
                removed++;
                bytes += item.Size;
            }
            catch (Exception ex) when (Unavailable(ex)) { skipped++; }
        }
        return new(removed, skipped, bytes);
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
