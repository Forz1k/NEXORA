using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Nexora.Core;

// Read-only socket snapshot. This is not a traffic counter.
public static class NetworkSocketInventory
{
    public record Owner(int Pid, int Tcp4, int Tcp6, int Udp4, int Udp6);
    public record Snapshot(IReadOnlyList<Owner> Owners, int UnavailableMask);
    private record Layout(uint Family, bool Tcp, int Size, int PidOffset);
    private static readonly Layout[] Layouts =
        [new(2, true, 24, 20), new(23, true, 56, 52), new(2, false, 12, 8), new(23, false, 28, 24)];
    private const int MaxBytes = 16 * 1024 * 1024;
    private const uint InsufficientBuffer = 122;

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetExtendedTcpTable([Out] byte[]? table, ref uint length,
        [MarshalAs(UnmanagedType.Bool)] bool order, uint family, int tableClass, uint reserved);
    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetExtendedUdpTable([Out] byte[]? table, ref uint length,
        [MarshalAs(UnmanagedType.Bool)] bool order, uint family, int tableClass, uint reserved);

    internal static Dictionary<int, int>? ReadOwners(ReadOnlySpan<byte> table, int rowSize, int pidOffset)
    {
        if (table.Length < 4 || rowSize < 4 || pidOffset < 0 || pidOffset > rowSize - 4) return null;
        var count = BinaryPrimitives.ReadUInt32LittleEndian(table);
        if (count > (table.Length - 4) / rowSize) return null;
        var result = new Dictionary<int, int>();
        for (int i = 0; i < count; i++)
        {
            var pid = BinaryPrimitives.ReadInt32LittleEndian(table.Slice(4 + i * rowSize + pidOffset, 4));
            if (pid > 0) result[pid] = result.GetValueOrDefault(pid) + 1;
        }
        return result;
    }

    private static Dictionary<int,int>? Read(Layout layout)
    {
        uint Request(byte[]? buffer, ref uint size) => layout.Tcp
            ? GetExtendedTcpTable(buffer, ref size, false, layout.Family, 5, 0)
            : GetExtendedUdpTable(buffer, ref size, false, layout.Family, 1, 0);
        uint size = 0;
        var status = Request(null, ref size);
        if (status != InsufficientBuffer) return null;
        for (int attempt = 0; attempt < 3 && size is >= 4 and <= MaxBytes; attempt++)
        {
            var buffer = new byte[size];
            status = Request(buffer, ref size);
            if (status == 0 && size >= 4 && size <= buffer.Length)
                return ReadOwners(buffer.AsSpan(0, (int)size), layout.Size, layout.PidOffset);
            if (status != InsufficientBuffer) break;
        }
        return null;
    }

    public static Snapshot Read()
    {
        if (!OperatingSystem.IsWindows()) return new([], (1 << Layouts.Length) - 1);
        var all = new Dictionary<int,int[]>();
        int unavailable = 0;
        for (int i = 0; i < Layouts.Length; i++)
        {
            var owners = Read(Layouts[i]);
            if (owners is null) { unavailable |= 1 << i; continue; }
            foreach (var (pid, count) in owners)
            {
                if (!all.TryGetValue(pid, out var counts)) all[pid] = counts = new int[Layouts.Length];
                counts[i] = count;
            }
        }
        return new(all.Select(x => new Owner(x.Key, x.Value[0],x.Value[1],x.Value[2],x.Value[3]))
            .OrderBy(x => x.Pid).ToArray(), unavailable);
    }
}
