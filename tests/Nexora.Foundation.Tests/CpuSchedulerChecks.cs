using System.Buffers.Binary;
using Nexora.Core;

internal static class CpuSchedulerChecks
{
    private static void Require(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    private static byte[] Record(uint id, ushort group, byte logical, byte core, byte efficiency, byte flags = 0, int size = 32)
    {
        var bytes = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), id);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), group);
        bytes[14] = logical; bytes[15] = core; bytes[18] = efficiency; bytes[19] = flags;
        return bytes;
    }

    internal static void Run(string dir)
    {
        byte[] buffer = [.. Record(10, 0, 0, 0, 4), .. Record(11, 0, 1, 0, 4),
            .. Record(20, 0, 2, 1, 1, 1), .. Record(21, 0, 3, 1, 1),
            .. Record(30, 1, 0, 0, 4, 2), .. Record(31, 1, 1, 0, 4, 0, 40)];
        var rows = CpuSchedulerPlan.Parse(buffer) ?? throw new InvalidOperationException("ABI fixture");
        Require(rows.Length == 6 && rows[5].Id == 31 && rows[2].Flags == 1, "size-based parsing");
        Require(CpuSchedulerPlan.Select(rows, 1).Select(x => x.Id).SequenceEqual(new uint[] { 10, 21, 31 }), "one per group/core; parked and allocated excluded");
        Require(CpuSchedulerPlan.Select(rows, 2).Select(x => x.Id).SequenceEqual(new uint[] { 10, 11, 31 }), "fast class, includes siblings");
        Require(CpuSchedulerPlan.Select(rows.Where(x => x.Efficiency == 4).ToArray(), 2).Length == 0, "homogeneous CPU must not invent hybrid plan");
        Require(CpuSchedulerPlan.Select(rows, 0).Length == 0 && CpuSchedulerPlan.Select(rows, 3).Length == 0, "default/invalid trial");
        Require(CpuSchedulerPlan.Select([new(1, 0, 0, 0, 3, 128)], 1).Length == 0, "unknown flags");
        Require(CpuSchedulerPlan.Select([new(1, 0, 0, 0, 3, 0), new(2, 0, 1, 1, 4, 1)], 2).Length == 0, "do not substitute lower class");
        Require(CpuSchedulerPlan.Parse(buffer.AsSpan(0, buffer.Length - 1)) == null, "truncation");
        Require(CpuSchedulerPlan.Parse([.. Record(1, 0, 0, 0, 0), .. Record(1, 0, 1, 1, 0)]) == null, "duplicate ID");
        Require(CpuSchedulerPlan.Parse([.. Record(1, 0, 0, 0, 0), .. Record(2, 0, 0, 1, 0)]) == null, "duplicate home");
        Require(CpuSchedulerPlan.Parse(Record(1, 0, 64, 0, 0)) == null, "invalid processor index");
        var bad = Record(1, 0, 0, 0, 0); bad[4] = 1;
        Require(CpuSchedulerPlan.Parse(bad) == null, "unknown record type");
        bad = Record(1, 0, 0, 0, 0); bad[0] = 0;
        Require(CpuSchedulerPlan.Parse(bad) == null, "zero record size");
        Require(CpuSchedulerPlan.CanProbe([rows[0], rows[1]], 3) &&
            !CpuSchedulerPlan.CanProbe([rows[0], rows[1]], 1) &&
            !CpuSchedulerPlan.CanProbe([rows[5]], ulong.MaxValue) &&
            !CpuSchedulerPlan.CanProbe([rows[2]], ulong.MaxValue), "owned mask and group gate");

        var store = new GameLibraryStore(dir);
        var original = new GameProfile("Game", @"D:\Games\game.exe", true);
        store.Save(new([original], []));
        Require(store.Load()!.Games[0].CpuSchedulerTrial == 0, "legacy/default preference");
        store.Save(new([original with { CpuSchedulerTrial = 1 }], []));
        Require(store.Load()!.Games[0].CpuSchedulerTrial == 1 && store.Load()!.Games[0].Auto, "individual preference persisted");
        bool rejected = false;
        try { store.Save(new([original with { CpuSchedulerTrial = 9 }], [])); }
        catch (InvalidDataException) { rejected = true; }
        Require(rejected && store.Load()!.Games[0].CpuSchedulerTrial == 1, "invalid preference must not replace valid file");
    }

    internal static void RunNative(string _)
    {
        if (!OperatingSystem.IsWindows() || IntPtr.Size != 8)
        {
            Console.WriteLine("CPU_SCHEDULER_NATIVE=NOT_RUN_PLATFORM");
            return;
        }
        var snapshot = CpuSchedulerNative.Capture();
        if (snapshot == null || snapshot.Groups != 1 ||
            !CpuSchedulerPlan.CanProbe(CpuSchedulerPlan.Select(snapshot.Rows, 1), snapshot.OwnAffinityMask))
        {
            Console.WriteLine("CPU_SCHEDULER_NATIVE=NOT_AVAILABLE_TOPOLOGY_OR_MASK");
            return;
        }
        var probe = CpuSchedulerNative.ProbeOwnedThread(1);
        Console.WriteLine("CPU_SCHEDULER_NATIVE=" + probe);
        Require(probe == CpuSchedulerProbeResult.Verified, "eligible native owned-thread probe did not verify");
    }
}
