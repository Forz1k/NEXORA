using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Nexora.Core;

public enum OpenRgbCheckStatus { Connected, Unavailable, TimedOut, InvalidReply, Interrupted }
public readonly record struct OpenRgbCheckResult(OpenRgbCheckStatus Status, uint? ControllerCount);

/// <summary>One opt-in read from the local OpenRGB SDK endpoint. No lighting commands.</summary>
public static class OpenRgbLocalProbe
{
    private const int StandardPort = 6742;
    private const int MaximumControllers = 256;

    public static async Task<OpenRgbCheckResult> CheckAsync(CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(IPAddress.Loopback, StandardPort, limit.Token).ConfigureAwait(false);
            using NetworkStream stream = client.GetStream();
            await stream.WriteAsync(CreateCountRequest(), limit.Token).ConfigureAwait(false);
            return new(OpenRgbCheckStatus.Connected, await ReadControllerCountAsync(stream, limit.Token).ConfigureAwait(false));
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

    // ID 0 requests controller count in both versioned and legacy SDK protocol revisions.
    // No destination, name, device identifiers or setting commands can be supplied.
    public static byte[] CreateCountRequest()
    {
        var request = new byte[16];
        "ORGB"u8.CopyTo(request);
        return request;
    }

    public static async Task<uint> ReadControllerCountAsync(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[16], data = new byte[4];
        for (int i = 0; i < 3; i++)
        {
            await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
            if (!header.AsSpan(0, 4).SequenceEqual("ORGB"u8))
                throw new InvalidDataException("Unexpected SDK header.");
            uint device = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
            uint packet = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8, 4));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12, 4));
            if (device != 0) throw new InvalidDataException("Unexpected SDK device index.");
            if (packet == 100 && length == 0) continue; // Asynchronous notice; never follow up.
            if (packet != 0 || length != 4) throw new InvalidDataException("Unexpected SDK response packet.");
            await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(data);
            if (count > MaximumControllers) throw new InvalidDataException("Controller count exceeds the supported bound.");
            return count;
        }
        throw new InvalidDataException("SDK did not return a bounded count reply.");
    }
}
