using System.Buffers;
using System.Globalization;
using System.Text;
using Kind = Nexora.Core.CareRegistry.Kind;

namespace Nexora.Core;

/// <summary>One opt-in read-only comparison. The native result is telemetry, never a plan authority.</summary>
internal sealed class CareFormatComparison(CareFormatComparison.Probe Native)
{
    internal delegate bool? Probe(Kind kind, string name, byte[] input, int length);
    internal sealed record RuleCounts(Kind Rule, int Compared, int Mismatches, int Unavailable, long ComparedBytes)
    {
        public int ObservationOnly { get; init; }
        public int InputBounds { get; init; }
        public int BudgetReached { get; init; }
        public int SnapshotUnavailable { get; init; }
        public int PrecheckUnverified { get; init; }
        public int NativeUnavailable { get; init; }
    }

    // Distinct from deletion eligibility. Only used in Comparison Mode from an
    // already allowlisted CrashDumps root; never gates or authorizes Apply.
    internal static bool IsObservationOnlyDumpLeaf(string name)
    {
        if (name.Length is < 11 or > 255 || !name.EndsWith(".dmp", StringComparison.Ordinal)) return false;
        int marker = name.LastIndexOf(".exe.", StringComparison.Ordinal);
        if (marker is < 1 or > 220 || marker + 5 >= name.Length - 4) return false;
        ReadOnlySpan<char> pid = name.AsSpan(marker + 5, name.Length - 4 - marker - 5);
        if (pid.Length is < 1 or > 10 || pid[0] == '0') return false;
        foreach (char c in pid)
            if (!char.IsAsciiDigit(c)) return false;
        string stem = name[..marker];
        if (stem.StartsWith('.') || stem.StartsWith(' ') || stem.EndsWith('.') || stem.EndsWith(' ')) return false;
        foreach (var rune in stem.EnumerateRunes())
            if (!Rune.IsLetterOrDigit(rune) &&
                Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark) &&
                rune.Value is not ('_' or '-' or ' ' or '.'))
                return false;
        string first = stem.Split('.', 2)[0].TrimEnd();
        if (first.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") return false;
        return first.Length != 4 ||
            !(first.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || first.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) ||
            first[3] is not (>= '1' and <= '9' or '¹' or '²' or '³');
    }

    // Per-session limits are separate from the concrete managed enumeration and receipt limits.
    internal const long MaxComparedBytes = 64L * 1024 * 1024;
    internal const int MaxComparedFiles = 128;
    private readonly Dictionary<Kind, RuleCounts> rules = [];
    private long remainingBytes = MaxComparedBytes;
    private int remainingFiles = MaxComparedFiles;

    internal IReadOnlyList<RuleCounts> Counts => rules.Values.OrderBy(x => x.Rule).ToArray();

    internal static bool Supports(Kind kind) => MaxSize(kind) != 0;

    private static int MaxSize(Kind kind) => kind switch
    {
        Kind.Msi or Kind.FirefoxThumb => 2 * 1024 * 1024,
        Kind.MsbuildFailure or Kind.JavaFatal => 4 * 1024 * 1024,
        Kind.Dump => 32 * 1024 * 1024,
        _ => 0
    };

    internal static bool Recognized(Kind kind, string name, Stream input) =>
        CareFormatsV9.IsNew(kind) ? CareFormatsV9.Identifies(kind, name, input) : CareRegistry.Header(kind, input);

    internal void NoteInaccessible(Kind kind, bool observationOnly, bool precheck = false)
    {
        if (!Supports(kind)) return;
        var count = rules.GetValueOrDefault(kind) ?? new(kind, 0, 0, 0, 0);
        rules[kind] = count with
        {
            ObservationOnly = count.ObservationOnly + (observationOnly ? 1 : 0),
            Unavailable = count.Unavailable + 1,
            SnapshotUnavailable = count.SnapshotUnavailable + (precheck ? 0 : 1),
            PrecheckUnverified = count.PrecheckUnverified + (precheck ? 1 : 0)
        };
    }

    /// <summary>Returns only the managed outcome on the same captured bytes, or null for normal managed fallback.</summary>
    internal bool? Observe(Kind kind, string name, Stream input, CancellationToken token, bool observationOnly = false)
    {
        token.ThrowIfCancellationRequested();
        int maxSize = MaxSize(kind);
        if (maxSize == 0) return null;
        var count = rules.GetValueOrDefault(kind) ?? new(kind, 0, 0, 0, 0);
        if (observationOnly) count = count with { ObservationOnly = count.ObservationOnly + 1 };
        rules[kind] = count;
        long length = input.Length;
        if (length is < 64 || length > maxSize)
        {
            rules[kind] = count with { Unavailable = count.Unavailable + 1, InputBounds = count.InputBounds + 1 };
            return null;
        }
        if (length > remainingBytes || remainingFiles == 0)
        {
            rules[kind] = count with { Unavailable = count.Unavailable + 1, BudgetReached = count.BudgetReached + 1 };
            return null;
        }

        // Snapshot bytes from the already pinned and fully vetted file handle. Only the exact
        // initialized length is made visible to either implementation. Do not retain local data.
        byte[] buffer = ArrayPool<byte>.Shared.Rent(checked((int)length));
        remainingBytes -= length;
        remainingFiles--;
        try
        {
            input.Position = 0;
            for (int offset = 0; offset < length;)
            {
                token.ThrowIfCancellationRequested();
                int read = input.Read(buffer, offset, (int)Math.Min(64 * 1024, length - offset));
                if (read == 0)
                {
                    rules[kind] = count with { Unavailable = count.Unavailable + 1, SnapshotUnavailable = count.SnapshotUnavailable + 1 };
                    return null;
                }
                offset += read;
            }
            if (input.Length != length)
            {
                rules[kind] = count with { Unavailable = count.Unavailable + 1, SnapshotUnavailable = count.SnapshotUnavailable + 1 };
                return null;
            }
            using var snapshot = new MemoryStream(buffer, 0, (int)length, writable: false);
            bool managed = Recognized(kind, name, snapshot);
            token.ThrowIfCancellationRequested();
            bool? native = Native(kind, name, buffer, (int)length);
            token.ThrowIfCancellationRequested();
            rules[kind] = native is bool observed
                ? count with { Compared = count.Compared + 1, Mismatches = count.Mismatches + (observed != managed ? 1 : 0), ComparedBytes = count.ComparedBytes + length }
                : count with { Unavailable = count.Unavailable + 1, NativeUnavailable = count.NativeUnavailable + 1 };
            return managed;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException)
        {
            rules[kind] = count with { Unavailable = count.Unavailable + 1, SnapshotUnavailable = count.SnapshotUnavailable + 1 };
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            input.Position = 0;
        }
    }
}
