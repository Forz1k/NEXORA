using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Nexora.AuroraBridge;

/// <summary>Local transport receipt only. Not a model response or execution approval.</summary>
public readonly record struct AuroraProposalReceipt(byte ProtocolVersion);

/// <summary>Explicit, single-use SDK v2 text proposal to Aurora's owner-controlled Desktop.
/// Does not connect to v1, launch a process, return model output, or grant inference.</summary>
public static class AuroraProposalSession
{
    private const byte V = 2, Capability = 1, Hello = 1, Challenge = 2, Proof = 3, Ticket = 4, Grant = 5, Offer = 6, Receipt = 7;
    public const int MaxInputBytes = 2048;
    private const int TagBytes = 16;
    private static readonly TimeSpan IoTimeout = TimeSpan.FromSeconds(3);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static bool ValidText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxInputBytes) return false;
        try { if (StrictUtf8.GetByteCount(text) > MaxInputBytes) return false; }
        catch (EncoderFallbackException) { return false; }
        foreach (Rune c in text.EnumerateRunes())
        {
            int v = c.Value;
            if ((v != '\n' && Rune.GetUnicodeCategory(c) == UnicodeCategory.Control)
                || v is 0x061c or 0x00ad or 0x180e or >= 0x200b and <= 0x200f or >= 0x2028 and <= 0x202e or >= 0x2060 and <= 0x206f or 0xfeff) return false;
        }
        return true;
    }

    public static async Task<AuroraProposalReceipt> ProposeAsync(ushort port, ReadOnlyMemory<byte> oneUseKey,
        string text, Action<string> showComparison, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(showComparison);
        if (port == 0 || oneUseKey.Length != 16 || !ValidText(text)) throw new ArgumentException("Invalid local proposal input.");
        cancellation.ThrowIfCancellationRequested();
        if (!AesGcm.IsSupported) throw new InvalidOperationException("SDK v2 cryptography unavailable.");
        using var lifetime = Bounded(cancellation, TimeSpan.FromSeconds(90));
        using var sock = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        byte[] transcript;
        byte[] payload = StrictUtf8.GetBytes(text);
        try
        {
            using (var handshake = Bounded(lifetime.Token, IoTimeout))
            {
                await sock.ConnectAsync(IPAddress.Loopback, port, handshake.Token);
                var remote = (IPEndPoint?)sock.Client.RemoteEndPoint;
                var local = (IPEndPoint?)sock.Client.LocalEndPoint;
                if (remote?.Address.Equals(IPAddress.Loopback) != true || remote.Port != port
                    || local?.Address.Equals(IPAddress.Loopback) != true || local.Port == 0) throw Denied();
                var stream = sock.GetStream();
                byte[] hello = new byte[17]; hello[0] = Capability;
                RandomNumberGenerator.Fill(hello.AsSpan(1));
                await Send(stream, Hello, hello, handshake.Token);
                byte[] challenge = await Receive(stream, Challenge, 48, handshake.Token);
                transcript = new byte["AURORA-LOCAL-PROPOSAL"u8.Length + 7 + 32];
                "AURORA-LOCAL-PROPOSAL"u8.CopyTo(transcript);
                int i = "AURORA-LOCAL-PROPOSAL"u8.Length;
                transcript[i] = V; transcript[i + 1] = Challenge; transcript[i + 2] = Capability;
                BinaryPrimitives.WriteUInt16BigEndian(transcript.AsSpan(i + 3), port);
                BinaryPrimitives.WriteUInt16BigEndian(transcript.AsSpan(i + 5), checked((ushort)local.Port));
                hello.AsSpan(1).CopyTo(transcript.AsSpan(i + 7));
                challenge.AsSpan(0, 16).CopyTo(transcript.AsSpan(i + 23));
                byte[] expected = HMACSHA256.HashData(oneUseKey.Span, transcript);
                try { if (!CryptographicOperations.FixedTimeEquals(challenge.AsSpan(16), expected)) throw Denied(); }
                finally { CryptographicOperations.ZeroMemory(expected); }
                transcript[i + 1] = Proof;
                byte[] proof = HMACSHA256.HashData(oneUseKey.Span, transcript);
                try { await Send(stream, Proof, proof, handshake.Token); }
                finally { CryptographicOperations.ZeroMemory(proof); }
                transcript[i + 1] = Ticket;
                byte[] comparison = HMACSHA256.HashData(oneUseKey.Span, transcript);
                try { showComparison(Convert.ToHexStringLower(comparison.AsSpan(0, 4))); }
                finally { CryptographicOperations.ZeroMemory(comparison); }
            }
            // No text is sent until the separately owner-confirmed authenticated grant.
            var net = sock.GetStream();
            byte[] grant = await Receive(net, Grant, TagBytes + 1, lifetime.Token);
            RejectUnlessAck(oneUseKey.Span, transcript, Grant, grant);
            // Revocation during a buffered grant must be observed before offering
            // any text. As always, an offer already written cannot be unsent.
            lifetime.Token.ThrowIfCancellationRequested();
            using var request = Bounded(lifetime.Token, IoTimeout);
            byte[] envelope = Seal(oneUseKey.Span, transcript, Offer, payload);
            try { request.Token.ThrowIfCancellationRequested(); await Send(net, Offer, envelope, request.Token); }
            finally { CryptographicOperations.ZeroMemory(envelope); }
            byte[] receipt = await Receive(net, Receipt, TagBytes + 1, request.Token);
            RejectUnlessAck(oneUseKey.Span, transcript, Receipt, receipt);
            return new(V);
        }
        finally { CryptographicOperations.ZeroMemory(payload); }
    }

    // Per-role 256-bit AES-GCM keys HMAC-derived with a distinct KDF role from a
    // transcript containing fresh client and server nonces and exact ports. One record
    // per role/key, so the fixed zero nonce is never reused. Proof and ticket separate.
    private static byte[] Key(ReadOnlySpan<byte> secret, byte[] transcript, byte role)
    {
        transcript["AURORA-LOCAL-PROPOSAL"u8.Length + 1] = (byte)(0x80 | role);
        byte[] key = HMACSHA256.HashData(secret, transcript);
        transcript["AURORA-LOCAL-PROPOSAL"u8.Length + 1] = role; // AAD binds exact role and transcript
        return key;
    }
    private static byte[] Seal(ReadOnlySpan<byte> secret, byte[] transcript, byte role, byte[] text)
    {
        byte[] key = Key(secret, transcript, role);
        byte[] frame = new byte[text.Length + TagBytes];
        try { using var aead = new AesGcm(key, TagBytes); aead.Encrypt(new byte[12], text, frame.AsSpan(0,text.Length), frame.AsSpan(text.Length), transcript); return frame; }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    private static void RejectUnlessAck(ReadOnlySpan<byte> secret, byte[] transcript, byte role, byte[] envelope)
    {
        byte[] key = Key(secret, transcript, role);
        byte[] plain = new byte[1];
        try
        {
            using var aead = new AesGcm(key, TagBytes);
            try { aead.Decrypt(new byte[12], envelope.AsSpan(0, 1), envelope.AsSpan(1), plain, transcript); }
            catch (CryptographicException) { throw Denied(); }
            if (plain[0] != 1) throw Denied();
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); CryptographicOperations.ZeroMemory(envelope); }
    }
    private static CancellationTokenSource Bounded(CancellationToken parent, TimeSpan duration)
    { var cts = CancellationTokenSource.CreateLinkedTokenSource(parent); cts.CancelAfter(duration); return cts; }
    private static InvalidDataException Denied() => new("Unexpected or unauthenticated SDK v2 proposal response.");
    private static async Task Send(NetworkStream stream, byte op, byte[] payload, CancellationToken ct)
    {
        if (payload.Length > MaxInputBytes + TagBytes) throw Denied();
        byte[] frame = new byte[payload.Length + 4]; BinaryPrimitives.WriteUInt16BigEndian(frame, checked((ushort)(payload.Length + 2)));
        frame[2] = V; frame[3] = op; payload.CopyTo(frame, 4);
        try { await stream.WriteAsync(frame, ct); } finally { CryptographicOperations.ZeroMemory(frame); }
    }
    private static async Task<byte[]> Receive(NetworkStream stream, byte op, int length, CancellationToken ct)
    {
        byte[] header = new byte[4]; await stream.ReadExactlyAsync(header, ct);
        if (BinaryPrimitives.ReadUInt16BigEndian(header) != length + 2 || header[2] != V || header[3] != op) throw Denied();
        byte[] payload = new byte[length];
        try { await stream.ReadExactlyAsync(payload, ct); return payload; }
        catch { CryptographicOperations.ZeroMemory(payload); throw; }
    }
}
