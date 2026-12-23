using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Nexora.Core;

// Read-only IP Helper EStats. No packet capture, DNS, interface changes, enabling
// counters or elevation. Connection endpoints are temporary opaque join keys;
// only process IDs, rates and coverage counts leave the acquisition layer.
internal static class TcpObservedTraffic
{
    internal readonly record struct Key(int Pid, int Family, long ConnectionCreated, string Endpoints);
    internal readonly record struct Row(ulong Sent, ulong Received, long At);
    internal sealed record Snapshot(Dictionary<Key, Row> Measured, int VisibleEstablished, int UnavailableFamilies);
    internal readonly record struct Rate(int Pid, int Connections, double SentPerSecond, double ReceivedPerSecond);
    private const int MaxRows = 1024, MaxObserved = 256;
    private const int Ipv4 = 2, Ipv6 = 23, Established = 5, OwnerModuleConnections = 7;

    internal static IReadOnlyDictionary<int, Rate> Compare(Snapshot previous, Snapshot current, TimeProvider clock)
    {
        var result = new Dictionary<int, Rate>();
        foreach (var (key, b) in current.Measured)
        {
            if (!previous.Measured.TryGetValue(key, out var a) || !TryRates(a, b, clock, out var sent, out var received)) continue;
            result.TryGetValue(key.Pid, out var existing);
            result[key.Pid] = new(key.Pid, existing.Connections + 1,
                existing.SentPerSecond + sent, existing.ReceivedPerSecond + received);
        }
        return result;
    }

    private static bool TryRates(Row a, Row b, TimeProvider clock, out double sent, out double received)
    {
        sent = received = 0;
        if (b.At <= a.At || b.Sent < a.Sent || b.Received < a.Received) return false;
        double seconds = clock.GetElapsedTime(a.At, b.At).TotalSeconds;
        if (!(seconds >= .5 && seconds <= 10)) return false;
        sent = (b.Sent - a.Sent) / seconds;
        received = (b.Received - a.Received) / seconds;
        return true;
    }

    internal const int SustainedRxThreshold = 128 * 1024; // bytes/s, indicator only
    internal readonly record struct PersistentRx(int Pid, int Connections, double FirstRx, double SecondRx)
    {
        internal double LowerRx => Math.Min(FirstRx, SecondRx);
    }

    // Only the *intersection* of connection identities in three captures contributes to
    // either interval. Consecutive activity by unrelated/recycled PIDs is not persistence.
    // The returned summary contains no endpoint, file name, process name, or packet data.
    internal static IReadOnlyDictionary<int, PersistentRx> ComparePersistentRx(
        Snapshot first, Snapshot middle, Snapshot last, TimeProvider clock)
    {
        var result = new Dictionary<int, PersistentRx>();
        foreach (var (key, c) in last.Measured)
        {
            if (!first.Measured.TryGetValue(key, out var a) || !middle.Measured.TryGetValue(key, out var b) ||
                !TryRates(a, b, clock, out _, out double left) || !TryRates(b, c, clock, out _, out double right)) continue;
            result.TryGetValue(key.Pid, out var existing);
            result[key.Pid] = new(key.Pid, existing.Connections + 1, existing.FirstRx + left, existing.SecondRx + right);
        }
        return result;
    }

    internal static Snapshot Capture(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var result = new Dictionary<Key,Row>();
        if (!OperatingSystem.IsWindows() || IntPtr.Size != 8) return new(result, 0, 2);
        int visible = 0, unavailable = 0;
        foreach (int family in new[]{Ipv4, Ipv6})
        {
            try
            {
                var before = Topology(family, token);
                if (before is null) { unavailable++; continue; }
                visible += before.Count;
                if (before.Count > MaxObserved) { unavailable++; continue; }
                if (before.Count == 0) continue;
                var tentative = new Dictionary<Key,Row>();
                byte[] rod = new byte[96]; // sizeof(TCP_ESTATS_DATA_ROD_v0), Windows x64.
                foreach (var (key,row) in before)
                {
                    token.ThrowIfCancellationRequested();
                    byte enabled;
                    uint status = family == Ipv4
                        ? GetPerTcpConnectionEStats(row,1,out enabled,0,1,IntPtr.Zero,0,0,rod,0,(uint)rod.Length)
                        : GetPerTcp6ConnectionEStats(row,1,out enabled,0,1,IntPtr.Zero,0,0,rod,0,(uint)rod.Length);
                    if (status == 0 && enabled == 1)
                        tentative.Add(key,new(BinaryPrimitives.ReadUInt64LittleEndian(rod),
                            BinaryPrimitives.ReadUInt64LittleEndian(rod.AsSpan(16)),TimeProvider.System.GetTimestamp()));
                }
                // EStats takes a tuple, not a held connection handle. Confirm its owner and
                // creation stamp again before exposing a reading; do not pair recycled tuples.
                if (tentative.Count > 0)
                {
                    var after = Topology(family, token);
                    if (after is null) { unavailable++; continue; }
                    foreach (var (key,value) in tentative)
                        if (after.ContainsKey(key)) result.Add(key,value);
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            { unavailable++; }
        }
        return new(result,visible,unavailable);
    }

    internal static Dictionary<Key,byte[]>? Topology(int family, CancellationToken token)
    {
        if (family is not (Ipv4 or Ipv6)) return null;
        token.ThrowIfCancellationRequested();
        uint size = 0;
        if (GetExtendedTcpTable(null,ref size,false,family,OwnerModuleConnections,0) != 122) return null;
        // A changing table may grow between the two API calls. Single bounded retry.
        for (int attempt=0;attempt<2;attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (size < 4 || size > 1_048_576) return null;
            byte[] buf = new byte[(int)size];
            uint status = GetExtendedTcpTable(buf,ref size,false,family,OwnerModuleConnections,0);
            if (status == 122) continue;
            if (status != 0 || size > buf.Length) return null;
            return Decode(family, buf.AsSpan(0,(int)size));
        }
        return null;
    }

    // MIB_{TCP,TCP6}TABLE_OWNER_MODULE on x64: DWORD count, alignment padding,
    // then rows. liCreateTimestamp and OwningModuleInfo[] are 64-bit aligned.
    internal static Dictionary<Key,byte[]>? Decode(int family, ReadOnlySpan<byte> table)
    {
        if (family is not (Ipv4 or Ipv6) || table.Length < 4) return null;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(table);
        int stride = family == Ipv4 ? 160 : 192;
        if (count > MaxRows || (count > 0 && (long)count*stride + 8 > table.Length)) return null;
        var rows = new Dictionary<Key,byte[]>();
        for (int i=0;i<count;i++)
        {
            var owner = table.Slice(8+i*stride,stride);
            int stateOffset = family == Ipv4 ? 0 : 48, pidOffset = family == Ipv4 ? 20 : 52;
            if (BinaryPrimitives.ReadUInt32LittleEndian(owner[stateOffset..]) != Established) continue;
            int pid = BinaryPrimitives.ReadInt32LittleEndian(owner[pidOffset..]);
            long created = BinaryPrimitives.ReadInt64LittleEndian(owner[(pidOffset+4)..]);
            if (pid <= 0 || created <= 0) continue;
            var endpoints = family == Ipv4 ? owner.Slice(4,16) : owner[..48];
            byte[] query = new byte[4+endpoints.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(query, Established);
            endpoints.CopyTo(query.AsSpan(4));
            if (!rows.TryAdd(new(pid,family,created,Convert.ToHexString(endpoints)),query)) return null;
        }
        return rows;
    }

    [DllImport("iphlpapi.dll", ExactSpelling=true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetExtendedTcpTable([Out] byte[]? table, ref uint size,
        [MarshalAs(UnmanagedType.Bool)] bool order, int family,int tableClass,uint reserved);
    [DllImport("iphlpapi.dll", ExactSpelling=true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetPerTcpConnectionEStats([In] byte[] row,int type,out byte enabled,
        uint version,uint rwSize,IntPtr ros,uint rosVersion,uint rosSize,[Out] byte[] data,uint rodVersion,uint rodSize);
    [DllImport("iphlpapi.dll", ExactSpelling=true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetPerTcp6ConnectionEStats([In] byte[] row,int type,out byte enabled,
        uint version,uint rwSize,IntPtr ros,uint rosVersion,uint rosSize,[Out] byte[] data,uint rodVersion,uint rodSize);
}
