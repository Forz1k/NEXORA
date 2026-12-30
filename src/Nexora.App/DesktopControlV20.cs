using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Nexora.Core;

namespace Nexora.App;

// This channel is private to the original parent-created child. Never a named listener.
// At most one read and one acknowledgement, each 24 bytes, with no arbitrary arguments.
internal sealed class DesktopControlV20 : IDisposable
{
    internal const byte Start = 1, Apply = 2, Stop = 3, Ack = 0x80;
    internal const ushort Reload=DesktopControlFramePolicy.Reload, Power=DesktopControlFramePolicy.Power, Suspended=DesktopControlFramePolicy.Suspended,
        ManualOn=DesktopControlFramePolicy.ManualOn, ManualOff=DesktopControlFramePolicy.ManualOff, Topology=DesktopControlFramePolicy.Topology,
        StandbyArm=DesktopControlFramePolicy.StandbyArm, StandbyDisarm=DesktopControlFramePolicy.StandbyDisarm;
    internal readonly record struct Frame(byte Kind, ushort Flags, ulong Id);
    private readonly Stream input = Console.OpenStandardInput(), output = Console.OpenStandardOutput();
    private readonly byte[] read = new byte[24], write = new byte[24];
    private readonly ulong generation;
    private Frame previous;

    internal DesktopControlV20()
    {
        using var self = Process.GetCurrentProcess();
        generation = checked((ulong)self.StartTime.ToUniversalTime().ToFileTimeUtc());
    }
    private async Task<Frame?> Read(CancellationToken token)
    {
        int n = await Task.Run(() =>
        {
            int offset = 0;
            while (offset < read.Length)
            {
                int count = input.Read(read, offset, read.Length - offset);
                if (count == 0) break;
                offset += count;
            }
            return offset;
        }).WaitAsync(token);
        if (n == 0) return null;
        if (n != 24 || !read.AsSpan(0, 5).SequenceEqual("NXDW\u0001"u8) ||
            BinaryPrimitives.ReadUInt64LittleEndian(read.AsSpan(16)) != generation)
            throw new InvalidDataException("Desktop frame length/version/generation mismatch.");
        return new Frame(read[5], BinaryPrimitives.ReadUInt16LittleEndian(read.AsSpan(6)),
            BinaryPrimitives.ReadUInt64LittleEndian(read.AsSpan(8)));
    }
    internal async Task<Frame> ReadOpening(CancellationToken limit)
    {
        var frame = await Read(limit);
        if (frame is not { Kind: Start, Id: 1 } f || !DesktopControlFramePolicy.Opening(f.Flags))
            throw new InvalidDataException("The private Desktop channel did not authenticate START.");
        return f;
    }
    internal void Reply(Frame f)
    {
        "NXDW\u0001"u8.CopyTo(write);
        write[5] = (byte)(Ack | f.Kind);
        BinaryPrimitives.WriteUInt16LittleEndian(write.AsSpan(6), f.Flags);
        BinaryPrimitives.WriteUInt64LittleEndian(write.AsSpan(8), f.Id);
        BinaryPrimitives.WriteUInt64LittleEndian(write.AsSpan(16), generation);
        output.Write(write, 0, write.Length);
        previous = f;
    }
    // STOP is returned to the owner; acknowledge it only after stop/disposal restores resources.
    internal async Task<Frame?> Serve(Func<ushort, Task<bool>> apply, CancellationToken stopped)
    {
        int duplicate = 0;
        while (await Read(stopped) is { } f)
        {
            stopped.ThrowIfCancellationRequested();
            if (f.Id == previous.Id && f == previous && duplicate++ == 0)
            {
                Reply(f); // exact last request, at most one retry, never reapply
                continue;
            }
            if (previous.Id == ulong.MaxValue || f.Id != previous.Id + 1)
                throw new InvalidDataException("Desktop frame is stale, repeated or out of order.");
            duplicate = 0;
            if (f.Kind == Stop && f.Flags == 0) return f;
            if (f.Kind != Apply || !DesktopControlFramePolicy.Applying(f.Flags))
                throw new InvalidDataException("Invalid bounded Desktop command.");
            if (!await apply(f.Flags)) return null;
            stopped.ThrowIfCancellationRequested();
            Reply(f);
        }
        return null;
    }
    public void Dispose() { input.Dispose(); output.Dispose(); }
}

internal static partial class NamedRuntimePilot
{
    internal static async Task<int> QaV20DesktopControlChild()
    {
        if (!HasDesktopWorkerPackage || !Console.IsInputRedirected || !Console.IsOutputRedirected ||
            QaV18AppLocalChild() != 0) return 2;
        uint parent = DesktopWorkerV19.ReadParent();
        if (parent == 0 || !ProcessIdToSessionId(parent, out uint parentSession) ||
            !ProcessIdToSessionId((uint)Environment.ProcessId, out uint selfSession) || parentSession != selfSession)
            return 2;
        using var expected = new VerifiedHost();
        using var owner = OpenProcess(0x00101000u, false, parent);
        if (owner.IsInvalid || !OpenProcessToken(owner, 8, out var peerToken)) return 2;
        using (peerToken)
        using (var peer = new WindowsIdentity(peerToken.DangerousGetHandle()))
        using (var self = WindowsIdentity.GetCurrent())
            if (!string.Equals(peer.User?.Value, self.User?.Value, StringComparison.Ordinal)) return 2;
        var path = new StringBuilder(1024);
        uint capacity = (uint)path.Capacity;
        using var child = Process.GetCurrentProcess();
        if (!QueryFullProcessImageNameW(owner, 0, path, ref capacity) ||
            !string.Equals(path.ToString(), expected.PathName, StringComparison.OrdinalIgnoreCase) ||
            !GetProcessTimes(owner, out long created, out _, out _, out _) || created <= 0 ||
            created >= child.StartTime.ToUniversalTime().ToFileTimeUtc()) return 2;
        using var fence = new HostFence(owner);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(fence.Stopped);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        using var channel = new DesktopControlV20();
        bool held = false;
        int howMany = 0;
        var starts = await channel.ReadOpening(deadline.Token);
        if (starts.Flags == (DesktopControlV20.Power | DesktopControlV20.StandbyArm))
        {
            // Inert transport exercise only, not a worker activation bypass.
            // No settings, desktop surface or user data are consulted.
            bool armed = true;
            channel.Reply(starts);
            var ending = await channel.Serve(flags =>
            {
                if (flags != DesktopControlV20.StandbyDisarm || !armed)
                    throw new InvalidDataException("Unexpected inert StandBy fixture transition.");
                armed=false; return Task.FromResult(true);
            }, deadline.Token);
            if (armed || ending is not { } stopFrame) return 2;
            channel.Reply(stopFrame);
            return 0;
        }
        if (starts.Flags != 0) return 2;
        channel.Reply(starts);
        var end = await channel.Serve(flags =>
        {
            // Fixed inert owned hold only; never reads settings or opens a desktop surface.
            if (flags != (held ? DesktopControlV20.ManualOff : DesktopControlV20.ManualOn))
                throw new InvalidDataException("Fixture lost ordered hold/release.");
            held = !held;
            howMany++;
            return Task.FromResult(true);
        }, deadline.Token);
        if (end is { } stop)
        {
            if (held || howMany is not (64 or 128 or 1000)) return 2;
            channel.Reply(stop);
            return 0;
        }
        // Inert EOF explicitly restores the acquired synthetic hold; distinct from STOP.
        bool eofRestored = held && howMany == 1;
        held = false;
        return eofRestored ? 0 : 2;
    }
}
