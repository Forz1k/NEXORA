using System.Buffers.Binary;

namespace Nexora.Core;

// Fixed NX12 read-only capability. Only the four typed read operations are
// reachable; no raw request, process launch, Shutdown or arbitrary write API.
internal sealed class NativeRuntimeReadOnlyProtocol(Stream stream)
{
    private const int SnapshotBytes = 184;
    private uint next;
    // Existing WPF's separately scoped terminal stop uses the next wire sequence;
    // it remains outside this adapter. No mutable sequence or stream is exposed.
    internal uint LastRequestId => next;
    internal bool HasNativeTray { get; private set; }
    internal bool IsPersistentTray { get; private set; }
    internal bool IsNativeIconReady { get; private set; }

    private async Task<byte[]> Exchange(ushort op, int size, CancellationToken outer, int mode = 0)
    {
        outer.ThrowIfCancellationRequested();
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(outer);
        bound.CancelAfter(TimeSpan.FromSeconds(4));
        byte[] tx = new byte[mode == 0 ? 16 : 20];
        "NX12"u8.CopyTo(tx);
        BinaryPrimitives.WriteUInt16LittleEndian(tx.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(tx.AsSpan(6), op);
        BinaryPrimitives.WriteUInt32LittleEndian(tx.AsSpan(8), checked(++next));
        if (mode != 0)
        {
            BinaryPrimitives.WriteInt32LittleEndian(tx.AsSpan(12), 4);
            BinaryPrimitives.WriteInt32LittleEndian(tx.AsSpan(16), mode);
        }
        await stream.WriteAsync(tx, bound.Token).ConfigureAwait(false);
        byte[] reply = new byte[16];
        await stream.ReadExactlyAsync(reply, bound.Token).ConfigureAwait(false);
        if (!reply.AsSpan(0, 4).SequenceEqual("NX12"u8) ||
            BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(4)) != 1 ||
            BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(6)) != (ushort)(0x8000 | op) ||
            BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(8)) != next ||
            BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(12)) != size)
            throw new InvalidDataException("Unexpected bounded Runtime reply.");
        byte[] body = new byte[size];
        await stream.ReadExactlyAsync(body, bound.Token).ConfigureAwait(false);
        return body;
    }

    internal async Task Hello(CancellationToken token)
    {
        byte[] hello = await Exchange(1, 8, token).ConfigureAwait(false);
        uint capabilities = BinaryPrimitives.ReadUInt32LittleEndian(hello);
        if (capabilities is not (7 or 15 or 31 or 63) ||
            BinaryPrimitives.ReadUInt32LittleEndian(hello.AsSpan(4)) != SnapshotBytes)
            throw new InvalidDataException("Runtime capabilities are incompatible.");
        HasNativeTray = (capabilities & 8) != 0;
        IsPersistentTray = (capabilities & 16) != 0;
        IsNativeIconReady = capabilities is 15 or 63;
    }

    internal async Task<ulong[]> ReadSnapshot(CancellationToken token)
    {
        await Hello(token).ConfigureAwait(false);
        await Exchange(2, 0, token, mode: 2).ConfigureAwait(false);
        byte[] raw = await Exchange(3, SnapshotBytes, token).ConfigureAwait(false);
        ulong flags = BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(8));
        if (BinaryPrimitives.ReadUInt64LittleEndian(raw) == 0 || (flags >> 21) != 0)
            throw new InvalidDataException("Runtime returned invalid telemetry flags.");
        ulong[] data = new ulong[22];
        data[0] = flags;
        for (int i = 0; i < 21; i++)
        {
            ulong value = BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(16 + i * 8));
            if ((flags & (1ul << i)) == 0 && value != 0)
                throw new InvalidDataException("Runtime returned unmeasured telemetry.");
            data[i + 1] = value;
        }
        await Exchange(4, 0, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return data;
    }

}
