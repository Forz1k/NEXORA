using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Nexora.Core;

public enum WorkshopArchiveVerdict { Accepted, InvalidArchive, Untrusted, InvalidMetadata, Incompatible, IncorrectAsset }
public readonly record struct WorkshopArchiveResult(WorkshopArchiveVerdict Verdict, WorkshopVerifiedMetadata? Metadata = null);

/// <summary>Checks an already-open local package stream. Does not publish, unpack to disk, parse asset contents, or run anything.</summary>
public static class WorkshopArchive
{
    private const int MaxArchive = 25 * 1024 * 1024;
    private const int MaxDirectory = 8 * 1024;
    private const int EndLength = 22;
    private const int DirectoryHeaderLength = 46;

    public static WorkshopArchiveResult Verify(Stream source, ReadOnlySpan<byte> trustedPublicKey, Version appVersion)
    {
        if (!source.CanRead || !source.CanSeek) return new(WorkshopArchiveVerdict.InvalidArchive);
        try
        {
            if (!TryReadBoundedDirectory(source, out int declaredEntries))
                return new(WorkshopArchiveVerdict.InvalidArchive);
            source.Position = 0;
            using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count != declaredEntries) return new(WorkshopArchiveVerdict.InvalidArchive);
            Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.Ordinal);
            var windowsNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                uint attributes = (uint)entry.ExternalAttributes;
                if (entry.Length <= 0 || (attributes & 0x410U) != 0 ||
                    (attributes >> 28) is not (0 or 8) ||
                    !windowsNames.Add(entry.FullName) || !entries.TryAdd(entry.FullName, entry))
                    return new(WorkshopArchiveVerdict.InvalidArchive);
            }
            if (!entries.TryGetValue("manifest.json", out var manifestEntry) ||
                !entries.TryGetValue("manifest.sig", out var signatureEntry) ||
                manifestEntry.Length is < 2 or > WorkshopTrust.MaximumManifestBytes ||
                signatureEntry.Length is < 256 or > 512)
                return new(WorkshopArchiveVerdict.InvalidArchive);

            var verified = WorkshopTrust.Verify(ReadSmall(manifestEntry), ReadSmall(signatureEntry),
                trustedPublicKey, appVersion);
            if (verified is not { Verdict: WorkshopVerdict.Accepted, Metadata: { } metadata })
                return new(verified.Verdict switch
                {
                    WorkshopVerdict.Untrusted => WorkshopArchiveVerdict.Untrusted,
                    WorkshopVerdict.Incompatible => WorkshopArchiveVerdict.Incompatible,
                    _ => WorkshopArchiveVerdict.InvalidMetadata
                });
            if (entries.Count != metadata.Assets.Count + 2)
                return new(WorkshopArchiveVerdict.IncorrectAsset);
            foreach (var asset in metadata.Assets)
            {
                if (!entries.TryGetValue(asset.Path, out var entry) || entry.Length != asset.Size || !Matches(entry, asset))
                    return new(WorkshopArchiveVerdict.IncorrectAsset);
            }
            return new(WorkshopArchiveVerdict.Accepted, metadata);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            return new(WorkshopArchiveVerdict.InvalidArchive);
        }
    }

    private static bool TryReadBoundedDirectory(Stream source, out int count)
    {
        count = 0;
        long length = source.Length;
        if (length is < EndLength or > MaxArchive) return false;
        Span<byte> end = stackalloc byte[EndLength];
        source.Position = length - EndLength;
        source.ReadExactly(end);
        // Flat non-ZIP64 layout: no comments, multiple disks, or records after the central directory.
        if (U32(end, 0) != 0x06054B50 || U16(end, 4) != 0 || U16(end, 6) != 0 || U16(end, 20) != 0)
            return false;
        count = U16(end, 10);
        uint size = U32(end, 12), offset = U32(end, 16);
        if (count is < 3 or > 14 || U16(end, 8) != count || size is < DirectoryHeaderLength or > MaxDirectory ||
            offset == 0 || (long)offset + size != length - EndLength) return false;
        var directory = new byte[(int)size];
        source.Position = offset;
        source.ReadExactly(directory);
        ReadOnlySpan<byte> remaining = directory;
        for (int i = 0; i < count; i++)
        {
            if (remaining.Length < DirectoryHeaderLength || U32(remaining, 0) != 0x02014B50 ||
                (U16(remaining, 8) & ~0x0808) != 0 || U16(remaining, 10) is not (0 or 8) ||
                U16(remaining, 34) != 0 || U32(remaining, 20) > MaxArchive ||
                U32(remaining, 42) >= offset)
                return false;
            int name = U16(remaining, 28), extra = U16(remaining, 30), comment = U16(remaining, 32);
            int next = DirectoryHeaderLength + name + extra;
            if (name is < 1 or > 80 || extra > 256 || comment != 0 || next > remaining.Length) return false;
            foreach (byte value in remaining.Slice(DirectoryHeaderLength, name))
                if (value is < 33 or > 126) return false;
            remaining = remaining[next..];
        }
        return remaining.IsEmpty;
    }

    private static ushort U16(ReadOnlySpan<byte> span, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(span[offset..]);

    private static uint U32(ReadOnlySpan<byte> span, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(span[offset..]);

    private static byte[] ReadSmall(ZipArchiveEntry entry)
    {
        byte[] bytes = new byte[(int)entry.Length];
        using var stream = entry.Open();
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Archive entry exceeds its declared size.");
        return bytes;
    }

    private static bool Matches(ZipArchiveEntry entry, WorkshopAsset asset)
    {
        using var stream = entry.Open();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> bytes = stackalloc byte[8192];
        int remaining = asset.Size;
        while (remaining > 0)
        {
            int read = stream.Read(bytes[..Math.Min(bytes.Length, remaining)]);
            if (read == 0) return false;
            hash.AppendData(bytes[..read]);
            remaining -= read;
        }
        return stream.ReadByte() == -1 &&
            CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(asset.Sha256));
    }
}
