using System.Runtime.InteropServices;

namespace Nexora.Core;

// ShellAPI.h packs this struct only on non-WIN64. The app builds and enables this binding on x64.
[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct RecycleBinNativeInfo
{
    [FieldOffset(0)] internal uint Size;
    [FieldOffset(8)] internal long Bytes;
    [FieldOffset(16)] internal long Count;
}

internal readonly record struct RecycleBinSnapshot(string Root, string VolumeId, long Count, long Bytes)
{
    internal static bool IsDriveRoot(string? root) => root is {Length: 3} &&
        char.IsAsciiLetter(root[0]) && root[1] == ':' && root[2] == '\\';
    internal bool Valid => IsDriveRoot(Root) && !string.IsNullOrEmpty(VolumeId) && Count >= 0 && Bytes >= 0;
}

internal enum RecycleBinOutcome { Unavailable, Empty, Declined, Changed, Emptied, Cancelled, PartialOrChanged, Unverified }
internal readonly record struct RecycleBinResult(RecycleBinOutcome Outcome, int HResult = 0, long? Remaining = null);

internal static class RecycleBinPlan
{
    internal const int Cancelled = unchecked((int)0x800704C7);
    internal const int Abort = unchecked((int)0x80004004);

    // All operations are supplied by the caller so the policy can be exercised without touching Explorer.
    internal static RecycleBinResult Execute(RecycleBinSnapshot selected, Func<bool> enabled,
        Func<string, RecycleBinSnapshot?> read, Func<RecycleBinSnapshot, bool> confirm, Func<string, int> empty)
    {
        if (!selected.Valid || !enabled()) return new(RecycleBinOutcome.Unavailable);
        if (read(selected.Root) != selected) return new(RecycleBinOutcome.Changed);
        if (selected.Count == 0) return new(RecycleBinOutcome.Empty);
        if (!confirm(selected)) return new(RecycleBinOutcome.Declined);
        if (!enabled() || read(selected.Root) != selected) return new(RecycleBinOutcome.Changed);

        // Windows acts on the whole volume's bin, not a frozen set of items. Keep its confirmation UI enabled.
        var hr = empty(selected.Root);
        var after = read(selected.Root);
        if (after is not { Valid: true } observed || observed.Root != selected.Root || observed.VolumeId != selected.VolumeId)
            return new(RecycleBinOutcome.Unverified, hr);
        if (hr == 0 && observed.Count == 0) return new(RecycleBinOutcome.Emptied, hr, 0);
        if (observed.Count != selected.Count || observed.Bytes != selected.Bytes || hr == 0)
            return new(RecycleBinOutcome.PartialOrChanged, hr, observed.Count);
        if (hr is Cancelled or Abort) return new(RecycleBinOutcome.Cancelled, hr, observed.Count);
        return new(RecycleBinOutcome.Unverified, hr, observed.Count);
    }
}
