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
    private const byte V = 2, Capability = 1, ReplyCapability = 2, AppearanceCapability = 3, WorkflowCapability = 4, AppearancePreviewKind = 1, WorkflowReviewKind = 2, Hello = 1, Challenge = 2, Proof = 3, Ticket = 4, Grant = 5, Offer = 6, Receipt = 7;
    public const int MaxInputBytes = 2048;
    public const int MaxAppearanceNameBytes = 192, MaxAppearanceNameUnits = 128;
    public const int MaxWorkflowPhraseBytes = 144, MaxWorkflowPhraseUnits = 48;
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
        if (!ValidText(text)) throw new ArgumentException("Invalid local proposal input.");
        await ExchangeAsync(port, oneUseKey, Capability, text, showComparison, cancellation);
        return new(V);
    }

    /// <summary>Receive exactly one explicitly shared, previously completed local text.
    /// No history query, inference, credentials or command execution.</summary>
    public static async Task<string> ReceiveReplyAsync(ushort port, ReadOnlyMemory<byte> oneUseKey,
        Action<string> showComparison, CancellationToken cancellation)
        => (await ExchangeAsync(port, oneUseKey, ReplyCapability, null, showComparison, cancellation))!;

    public static bool ValidAppearanceName(string text)
    {
        if (text is not { Length: > 0 and <= MaxAppearanceNameUnits } || !ValidText(text) || StrictUtf8.GetByteCount(text) > MaxAppearanceNameBytes) return false;
        foreach (Rune rune in text.EnumerateRunes())
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) return false;
        return true;
    }

    /// <summary>One typed preview-name proposal. Transport receipt is not a match,
    /// preview approval, execution, or authorization to change any setting.</summary>
    public static async Task<string> ReceiveAppearanceNameAsync(ushort port, ReadOnlyMemory<byte> oneUseKey,
        Action<string> showComparison, CancellationToken cancellation)
        => (await ExchangeAsync(port, oneUseKey, AppearanceCapability, null, showComparison, cancellation))!;

    public static bool ValidWorkflowPhrase(string text) =>
        text is { Length: > 0 and <= MaxWorkflowPhraseUnits } && ValidAppearanceName(text) && StrictUtf8.GetByteCount(text) <= MaxWorkflowPhraseBytes;

    /// <summary>One typed saved-workflow review proposal. Transport receipt is not a match,
    /// review, execution approval, or permission to launch anything.</summary>
    public static async Task<string> ReceiveWorkflowPhraseAsync(ushort port, ReadOnlyMemory<byte> oneUseKey,
        Action<string> showComparison, CancellationToken cancellation)
        => (await ExchangeAsync(port, oneUseKey, WorkflowCapability, null, showComparison, cancellation))!;

    private static async Task<string?> ExchangeAsync(ushort port, ReadOnlyMemory<byte> oneUseKey,
        byte capability, string? text, Action<string> showComparison, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(showComparison);
        if (port == 0 || oneUseKey.Length != 16) throw new ArgumentException("Invalid local proposal input.");
        cancellation.ThrowIfCancellationRequested();
        if (!AesGcm.IsSupported) throw new InvalidOperationException("SDK v2 cryptography unavailable.");
        using var lifetime = Bounded(cancellation, TimeSpan.FromSeconds(90));
        using var sock = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        byte[] transcript;
        bool receive = capability != Capability, appearance = capability == AppearanceCapability, workflow = capability == WorkflowCapability;
        byte[] domain = capability switch
        {
            ReplyCapability => "AURORA-LOCAL-REPLY"u8.ToArray(),
            AppearanceCapability => "AURORA-LOCAL-APPEARANCE-PREVIEW"u8.ToArray(),
            WorkflowCapability => "AURORA-LOCAL-WORKFLOW-REVIEW"u8.ToArray(),
            _ => "AURORA-LOCAL-PROPOSAL"u8.ToArray()
        };
        int i = domain.Length;
        byte[] payload = text is null ? [] : StrictUtf8.GetBytes(text);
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
                byte[] hello = new byte[17]; hello[0] = capability;
                RandomNumberGenerator.Fill(hello.AsSpan(1));
                await Send(stream, Hello, hello, handshake.Token);
                byte[] challenge = await Receive(stream, Challenge, 48, handshake.Token);
                transcript = new byte[i + 7 + 32];
                domain.CopyTo(transcript, 0);
                transcript[i] = V; transcript[i + 1] = Challenge; transcript[i + 2] = capability;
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
            RejectUnlessAck(oneUseKey.Span, transcript, i, Grant, grant);
            // Revocation during a buffered grant must be observed before offering
            // any text. As always, an offer already written cannot be unsent.
            lifetime.Token.ThrowIfCancellationRequested();
            using var request = Bounded(lifetime.Token, IoTimeout);
            if (receive)
            {
                int prefix = appearance || workflow ? 1 : 0;
                int bound = workflow ? MaxWorkflowPhraseBytes : appearance ? MaxAppearanceNameBytes : MaxInputBytes;
                byte[] encrypted = await Receive(net, Offer, TagBytes + 1 + prefix, TagBytes + bound + prefix, request.Token);
                byte[] plain = new byte[encrypted.Length - TagBytes];
                byte[] ack = [];
                try
                {
                    Open(oneUseKey.Span, transcript, i, Offer, encrypted, plain);
                    if ((appearance && plain[0] != AppearancePreviewKind) || (workflow && plain[0] != WorkflowReviewKind)) throw Denied();
                    string reply;
                    try { reply = StrictUtf8.GetString(plain.AsSpan(prefix)); } catch (DecoderFallbackException) { throw Denied(); }
                    if (workflow ? !ValidWorkflowPhrase(reply) : appearance ? !ValidAppearanceName(reply) : !ValidText(reply)) throw Denied();
                    request.Token.ThrowIfCancellationRequested();
                    ack = Seal(oneUseKey.Span, transcript, i, Receipt, [1]);
                    await Send(net, Receipt, ack, request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    return reply;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(encrypted);
                    CryptographicOperations.ZeroMemory(plain);
                    CryptographicOperations.ZeroMemory(ack);
                }
            }
            byte[] envelope = Seal(oneUseKey.Span, transcript, i, Offer, payload);
            try { request.Token.ThrowIfCancellationRequested(); await Send(net, Offer, envelope, request.Token); }
            finally { CryptographicOperations.ZeroMemory(envelope); }
            byte[] receipt = await Receive(net, Receipt, TagBytes + 1, request.Token);
            RejectUnlessAck(oneUseKey.Span, transcript, i, Receipt, receipt);
            return null;
        }
        finally { CryptographicOperations.ZeroMemory(payload); }
    }

    // Per-role 256-bit AES-GCM keys HMAC-derived with a distinct KDF role from a
    // transcript containing fresh client and server nonces and exact ports. One record
    // per role/key, so the fixed zero nonce is never reused. Proof and ticket separate.
    private static byte[] Key(ReadOnlySpan<byte> secret, byte[] transcript, int domainBytes, byte role)
    {
        transcript[domainBytes + 1] = (byte)(0x80 | role);
        byte[] key = HMACSHA256.HashData(secret, transcript);
        transcript[domainBytes + 1] = role; // AAD binds exact role and transcript
        return key;
    }
    private static byte[] Seal(ReadOnlySpan<byte> secret, byte[] transcript, int domainBytes, byte role, byte[] text)
    {
        byte[] key = Key(secret, transcript, domainBytes, role);
        byte[] frame = new byte[text.Length + TagBytes];
        try { using var aead = new AesGcm(key, TagBytes); aead.Encrypt(new byte[12], text, frame.AsSpan(0,text.Length), frame.AsSpan(text.Length), transcript); return frame; }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    private static void Open(ReadOnlySpan<byte> secret, byte[] transcript, int domainBytes, byte role, byte[] envelope, byte[] plain)
    {
        byte[] key = Key(secret, transcript, domainBytes, role);
        try
        {
            using var aead = new AesGcm(key, TagBytes);
            try { aead.Decrypt(new byte[12], envelope.AsSpan(0, plain.Length), envelope.AsSpan(plain.Length), plain, transcript); }
            catch (CryptographicException) { throw Denied(); }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static void RejectUnlessAck(ReadOnlySpan<byte> secret, byte[] transcript, int domainBytes, byte role, byte[] envelope)
    {
        byte[] plain = new byte[1];
        try
        {
            Open(secret, transcript, domainBytes, role, envelope, plain);
            if (plain[0] != 1) throw Denied();
        }
        finally { CryptographicOperations.ZeroMemory(plain); CryptographicOperations.ZeroMemory(envelope); }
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
    private static Task<byte[]> Receive(NetworkStream stream, byte op, int length, CancellationToken ct)
        => Receive(stream, op, length, length, ct);

    private static async Task<byte[]> Receive(NetworkStream stream, byte op, int min, int max, CancellationToken ct)
    {
        byte[] header = new byte[4]; await stream.ReadExactlyAsync(header, ct);
        int length = BinaryPrimitives.ReadUInt16BigEndian(header) - 2;
        if (length < min || length > max || header[2] != V || header[3] != op) throw Denied();
        byte[] payload = new byte[length];
        try { await stream.ReadExactlyAsync(payload, ct); return payload; }
        catch { CryptographicOperations.ZeroMemory(payload); throw; }
    }
}
