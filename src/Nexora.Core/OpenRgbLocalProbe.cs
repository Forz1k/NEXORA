using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Nexora.Core;

public enum OpenRgbCheckStatus { Connected, Unavailable, TimedOut, InvalidReply, Interrupted }
public enum OpenRgbControllerKind { Unknown, Motherboard, Memory, Graphics, Cooler, Strip, Keyboard, Mouse,
    MouseMat, Headset, HeadsetStand, Gamepad, Light, Speakers }
public readonly record struct OpenRgbControllerSummary(string Name, string Vendor,
    OpenRgbControllerKind Kind = OpenRgbControllerKind.Unknown);
public readonly record struct OpenRgbCheckResult(OpenRgbCheckStatus Status, uint? ControllerCount,
    uint? ServerProtocol = null, IReadOnlyList<OpenRgbControllerSummary>? Summaries = null, bool SummariesComplete = false);

/// <summary>Opt-in local inventory; no lighting commands or persistent device identities.</summary>
public static class OpenRgbLocalProbe
{
    private const int StandardPort = 6742;
    private const uint SupportedProtocol = 5; // Indexed controller lists, even against newer servers.
    private const int MaximumControllers = 256, MaximumSummaries = 8, MaximumReply = 96 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static Task<OpenRgbCheckResult> CheckAsync(CancellationToken cancellationToken) =>
        CheckLoopbackAsync(StandardPort, cancellationToken);

    internal static async Task<OpenRgbCheckResult> CheckLoopbackAsync(int port, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using (var client = await ConnectAsync(port, limit.Token).ConfigureAwait(false))
            using (var stream = client.GetStream())
            {
                uint? version = await QueryVersionAsync(stream, limit.Token).ConfigureAwait(false);
                if (version is > 0) return await InspectAsync(stream, version.Value, limit.Token).ConfigureAwait(false);
                // Old servers need not acknowledge version. Reconnect so a late reply cannot be
                // confused with the count, and do not claim firmware or controller compatibility.
            }
            using var legacy = await ConnectAsync(port, limit.Token).ConfigureAwait(false);
            using var legacyStream = legacy.GetStream();
            await legacyStream.WriteAsync(CreateCountRequest(), limit.Token).ConfigureAwait(false);
            return new(OpenRgbCheckStatus.Connected, await ReadControllerCountAsync(legacyStream, limit.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            return new(cancellationToken.IsCancellationRequested ? OpenRgbCheckStatus.Interrupted : OpenRgbCheckStatus.TimedOut, null);
        }
        catch (EndOfStreamException) { return new(OpenRgbCheckStatus.InvalidReply, null); }
        catch (InvalidDataException) { return new(OpenRgbCheckStatus.InvalidReply, null); }
        catch (SocketException) { return new(OpenRgbCheckStatus.Unavailable, null); }
        catch (IOException) { return new(OpenRgbCheckStatus.Unavailable, null); }
    }

    private static async Task<TcpClient> ConnectAsync(int port, CancellationToken token)
    {
        var client = new TcpClient(AddressFamily.InterNetwork);
        try { await client.ConnectAsync(IPAddress.Loopback, port, token).ConfigureAwait(false); return client; }
        catch { client.Dispose(); throw; }
    }

    private static async Task<uint?> QueryVersionAsync(Stream stream, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromMilliseconds(400));
        await stream.WriteAsync(Request(40, 0, SupportedProtocol), token).ConfigureAwait(false);
        try
        {
            byte[] data = await ReadReplyAsync(stream, 40, 0, 4, allowInitialNotices: true, budget.Token).ConfigureAwait(false);
            if (data.Length != 4) throw new InvalidDataException("Invalid SDK protocol version reply.");
            return BinaryPrimitives.ReadUInt32LittleEndian(data);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (EndOfStreamException) { return null; }
    }

    private static async Task<OpenRgbCheckResult> InspectAsync(Stream stream, uint version, CancellationToken token)
    {
        await stream.WriteAsync(CreateCountRequest(), token).ConfigureAwait(false);
        uint count = await ReadControllerCountAsync(stream, token).ConfigureAwait(false);
        uint protocol = Math.Min(version, SupportedProtocol);
        var summaries = new List<OpenRgbControllerSummary>();
        try
        {
            for (uint i = 0; i < Math.Min(count, MaximumSummaries); i++)
            {
                await stream.WriteAsync(Request(1, i, protocol), token).ConfigureAwait(false);
                byte[] data = await ReadReplyAsync(stream, 1, i, MaximumReply, allowInitialNotices: false, token).ConfigureAwait(false);
                try { summaries.Add(ParseSummary(data)); }
                finally { Array.Clear(data); } // No raw descriptions or identifying fields are kept.
            }
            return new(OpenRgbCheckStatus.Connected, count, version, summaries.AsReadOnly(), summaries.Count == count);
        }
        catch (IOException) { return new(OpenRgbCheckStatus.Connected, count, version); }
        catch (InvalidDataException) { return new(OpenRgbCheckStatus.Connected, count, version); }
    }

    public static byte[] CreateCountRequest() => Request(0, 0, null);

    private static byte[] Request(uint command, uint device, uint? value)
    {
        var request = new byte[value.HasValue ? 20 : 16];
        "ORGB"u8.CopyTo(request);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(4, 4), device);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(8, 4), command);
        if (value is uint body)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(12, 4), 4);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(16, 4), body);
        }
        return request;
    }

    public static async Task<uint> ReadControllerCountAsync(Stream stream, CancellationToken token)
    {
        byte[] data = await ReadReplyAsync(stream, 0, 0, 4, allowInitialNotices: true, token).ConfigureAwait(false);
        if (data.Length != 4) throw new InvalidDataException("Invalid controller count reply.");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (count > MaximumControllers) throw new InvalidDataException("Controller count exceeds the supported bound.");
        return count;
    }

    private static async Task<byte[]> ReadReplyAsync(Stream stream, uint expectedCommand, uint expectedDevice,
        int maximumBytes, bool allowInitialNotices, CancellationToken token)
    {
        byte[] header = new byte[16];
        for (int i = 0; i < 3; i++)
        {
            await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
            if (!header.AsSpan(0, 4).SequenceEqual("ORGB"u8)) throw new InvalidDataException("Unexpected SDK header.");
            uint device = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
            uint packet = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8, 4));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4));
            if (device == 0 && packet == 100 && length == 0 && allowInitialNotices) continue;
            if (device != expectedDevice || packet != expectedCommand || length > maximumBytes)
                throw new InvalidDataException("Unexpected SDK response packet or changed device list.");
            byte[] data = new byte[(int)length];
            try { await stream.ReadExactlyAsync(data, token).ConfigureAwait(false); return data; }
            catch { Array.Clear(data); throw; }
        }
        throw new InvalidDataException("SDK did not return a bounded reply.");
    }

    private static OpenRgbControllerSummary ParseSummary(byte[] data)
    {
        if (data.Length < 14 || BinaryPrimitives.ReadUInt32LittleEndian(data) != (uint)data.Length)
            throw new InvalidDataException("Invalid SDK device description length.");
        // Stable early RGBController device types; later or unknown SDK values are not guessed.
        var kind = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4, 4)) switch
        {
            0 => OpenRgbControllerKind.Motherboard, 1 => OpenRgbControllerKind.Memory,
            2 => OpenRgbControllerKind.Graphics, 3 => OpenRgbControllerKind.Cooler,
            4 => OpenRgbControllerKind.Strip, 5 => OpenRgbControllerKind.Keyboard,
            6 => OpenRgbControllerKind.Mouse, 7 => OpenRgbControllerKind.MouseMat,
            8 => OpenRgbControllerKind.Headset, 9 => OpenRgbControllerKind.HeadsetStand,
            10 => OpenRgbControllerKind.Gamepad, 11 => OpenRgbControllerKind.Light,
            12 => OpenRgbControllerKind.Speakers, _ => OpenRgbControllerKind.Unknown
        };
        int offset = 8;
        string name = ReadText(data, ref offset);
        string vendor = ReadText(data, ref offset);
        return new(name.Length == 0 ? "Контроллер OpenRGB" : name, vendor, kind);
    }

    private static string ReadText(byte[] data, ref int offset)
    {
        if (offset > data.Length - 2) throw new InvalidDataException("Missing SDK string length.");
        int size = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
        offset += 2;
        if (size is < 1 or > 160 || size > data.Length - offset || data[offset + size - 1] != 0 ||
            data.AsSpan(offset, size - 1).Contains((byte)0))
            throw new InvalidDataException("Invalid SDK string.");
        string value;
        try { value = StrictUtf8.GetString(data.AsSpan(offset, size - 1)); }
        catch (DecoderFallbackException) { throw new InvalidDataException("Invalid SDK text encoding."); }
        offset += size;
        return new string(value.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray()).Trim();
    }
}
