using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Nexora.AuroraBridge;

/// A receipt describes one completed Basic probe; it does not represent a reusable grant.
public readonly record struct AuroraBasicReceipt(byte ProtocolVersion, byte RemainingCallsAtObservation);

/// Read-only client of Aurora's existing one-use Local SDK v1. No listener, discovery,
/// generic send, snapshot, model, voice, filesystem, or command-dispatch surface.
public static class AuroraBasicSession
{
    private const byte V = 1, Basic = 1;
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(3);

    /// The caller obtains the one-use key in its own trusted, private UI and erases its own copy.
    /// showComparison displays a non-secret ticket for human comparison on the host. It cannot grant access.
    public static async Task<AuroraBasicReceipt> InspectAsync(ushort port, ReadOnlyMemory<byte> oneUseKey,
        Action<string> showComparison, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(showComparison);
        if (port == 0 || oneUseKey.Length != 16) throw new ArgumentException("Invalid pairing input.");
        cancellation.ThrowIfCancellationRequested();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        lifetime.CancelAfter(TimeSpan.FromSeconds(90));
        using var sock = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        using (var handshake = Bounded(lifetime.Token, IoTimeout))
        {
            await sock.ConnectAsync(IPAddress.Loopback, port, handshake.Token);
            var remote = (IPEndPoint?)sock.Client.RemoteEndPoint;
            var local = (IPEndPoint?)sock.Client.LocalEndPoint;
            if (remote?.Address.Equals(IPAddress.Loopback) != true || remote.Port != port
                || local?.Address.Equals(IPAddress.Loopback) != true || local.Port == 0) throw Denied();
            var stream = sock.GetStream();
            byte[] hello = new byte[17];
            hello[0] = Basic;
            RandomNumberGenerator.Fill(hello.AsSpan(1));
            await Send(stream, 1, hello, handshake.Token);
            byte[] challenge = await Receive(stream, 2, 48, handshake.Token);
            byte[] transcript = new byte["AURORA-LOCAL-SDK"u8.Length + 7 + 32];
            "AURORA-LOCAL-SDK"u8.CopyTo(transcript);
            int i = "AURORA-LOCAL-SDK"u8.Length;
            transcript[i] = V; transcript[i + 1] = 2; transcript[i + 2] = Basic;
            BinaryPrimitives.WriteUInt16BigEndian(transcript.AsSpan(i + 3), port);
            BinaryPrimitives.WriteUInt16BigEndian(transcript.AsSpan(i + 5), checked((ushort)local.Port));
            hello.AsSpan(1).CopyTo(transcript.AsSpan(i + 7));
            challenge.AsSpan(0, 16).CopyTo(transcript.AsSpan(i + 23));
            byte[] expected = HMACSHA256.HashData(oneUseKey.Span, transcript);
            try
            {
                if (!CryptographicOperations.FixedTimeEquals(challenge.AsSpan(16), expected)) throw Denied();
            }
            finally { CryptographicOperations.ZeroMemory(expected); }
            transcript[i + 1] = 3;
            byte[] proof = HMACSHA256.HashData(oneUseKey.Span, transcript);
            try { await Send(stream, 3, proof, handshake.Token); }
            finally { CryptographicOperations.ZeroMemory(proof); }
            byte[] ticket = await Receive(stream, 4, 4, handshake.Token);
            showComparison(Convert.ToHexStringLower(ticket));
        }
        // Only the independently confirmed host may send GRANT. No request before this point.
        byte[] grant = await Receive(sock.GetStream(), 5, 16, lifetime.Token);
        byte[] body = new byte[18];
        try
        {
            grant.CopyTo(body, 0);
            using (var ping = Bounded(lifetime.Token, IoTimeout))
            {
                body[16] = 1; body[17] = 1;
                await Send(sock.GetStream(), 6, body, ping.Token);
                byte[] receipt = await Receive(sock.GetStream(), 7, 2, ping.Token);
                if (receipt[0] != 1 || receipt[1] != 1) throw Denied();
            }
            await Task.Delay(TimeSpan.FromMilliseconds(200), lifetime.Token); // host minimum is 150 ms
            using var status = Bounded(lifetime.Token, IoTimeout);
            body[16] = 2; body[17] = 2;
            await Send(sock.GetStream(), 6, body, status.Token);
            byte[] reply = await Receive(sock.GetStream(), 7, 5, status.Token);
            if (reply[0] != 2 || reply[1] != 2 || reply[2] != Basic || reply[3] != 14 || reply[4] != 0)
                throw Denied();
            return new(V, reply[3]);
        }
        finally { CryptographicOperations.ZeroMemory(grant); CryptographicOperations.ZeroMemory(body); }
    }

    private static CancellationTokenSource Bounded(CancellationToken parent, TimeSpan duration)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(parent);
        cts.CancelAfter(duration);
        return cts;
    }

    private static InvalidDataException Denied() => new("Unexpected SDK v1 Basic response.");

    private static async Task Send(NetworkStream stream, byte op, byte[] payload, CancellationToken ct)
    {
        byte[] frame = new byte[payload.Length + 4];
        BinaryPrimitives.WriteUInt16BigEndian(frame, checked((ushort)(payload.Length + 2)));
        frame[2] = V; frame[3] = op; payload.CopyTo(frame, 4);
        try { await stream.WriteAsync(frame, ct); }
        finally { CryptographicOperations.ZeroMemory(frame); }
    }

    private static async Task<byte[]> Receive(NetworkStream stream, byte op, int length, CancellationToken ct)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, ct);
        if (BinaryPrimitives.ReadUInt16BigEndian(header) != length + 2 || header[2] != V || header[3] != op)
            throw Denied();
        byte[] payload = new byte[length]; // bounded by caller's fixed schema, never by remote length
        try { await stream.ReadExactlyAsync(payload, ct); return payload; }
        catch { CryptographicOperations.ZeroMemory(payload); throw; }
    }
}
