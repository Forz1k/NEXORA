using System.Buffers.Binary;

namespace Nexora.Core;

// Documented SYSTEM_CPU_SET_INFORMATION prefix; IDs are transient OS identifiers.
internal readonly record struct CpuSetRow(uint Id, ushort Group, byte Logical, byte Core, byte Efficiency, byte Flags)
{
    internal bool Eligible => Flags == 0; // No parked, allocated, real-time or unknown flag.
}

internal static class CpuSchedulerPlan
{
    internal const int Limit = 512;
    internal const int BufferLimit = 64 * 1024;
    internal const byte WindowsDefault = 0, OnePerCore = 1, FastClass = 2;
    internal static bool ValidTrial(byte trial) => trial <= FastClass;

    internal static CpuSetRow[]? Parse(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length is < 32 or > BufferLimit) return null;
        var rows = new List<CpuSetRow>();
        var ids = new HashSet<uint>();
        var homes = new HashSet<(ushort, byte)>();
        while (!buffer.IsEmpty)
        {
            if (buffer.Length < 8 || rows.Count >= Limit) return null;
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(buffer);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]);
            // Unknown record types/layouts are not grounds for a partial scheduling plan.
            if (size < 32 || size > (uint)buffer.Length || (size & 7) != 0 || type != 0) return null;
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(buffer[8..]);
            ushort group = BinaryPrimitives.ReadUInt16LittleEndian(buffer[12..]);
            byte logical = buffer[14];
            if (logical >= 64 || !ids.Add(id) || !homes.Add((group, logical))) return null;
            rows.Add(new(id, group, logical, buffer[15], buffer[18], buffer[19]));
            buffer = buffer[(int)size..];
        }
        return rows.OrderBy(x => x.Group).ThenBy(x => x.Logical).ToArray();
    }

    // Empty means either Windows default (no assignment) or unavailable for a non-default trial.
    // These are comparison hypotheses, not a claim that fewer cores are faster.
    internal static CpuSetRow[] Select(CpuSetRow[] rows, byte trial)
    {
        if (rows.Length is < 1 or > Limit || !ValidTrial(trial) || trial == WindowsDefault ||
            rows.Any(x => x.Logical >= 64) || rows.Select(x => x.Id).Distinct().Count() != rows.Length ||
            rows.Select(x => (x.Group, x.Logical)).Distinct().Count() != rows.Length)
            return [];
        var eligible = rows.Where(x => x.Eligible);
        if (trial == FastClass)
        {
            if (rows.Select(x => x.Efficiency).Distinct().Count() < 2) return [];
            byte fastest = rows.Max(x => x.Efficiency);
            eligible = eligible.Where(x => x.Efficiency == fastest);
        }
        var sorted = eligible.OrderBy(x => x.Group).ThenBy(x => x.Logical).ToArray();
        return trial == OnePerCore
            ? sorted.GroupBy(x => (x.Group, x.Core)).Select(x => x.First()).ToArray()
            : sorted;
    }

    internal static bool CanProbe(CpuSetRow[] selected, ulong? ownedMask) =>
        ownedMask is ulong mask && mask != 0 && selected.Length is > 0 and <= 64 &&
        selected.All(x => x.Group == 0 && x.Logical < 64 && x.Eligible && (mask & (1UL << x.Logical)) != 0);
}
