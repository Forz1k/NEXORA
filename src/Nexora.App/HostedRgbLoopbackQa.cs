using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Nexora.App;

public partial class MainWindow
{
    internal async Task VerifyHostedRgbLoopbackAsync()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows")
            throw new InvalidOperationException("The fake SDK is exclusive to CI.");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(7));
        var sdk = new TcpListener(IPAddress.Loopback, 6742) { ExclusiveAddressUse = true };
        sdk.Start();
        try
        {
            RgbNav.IsChecked = true;
            VerifyRgbPaletteSmoke();
            await Task.Delay(180, limit.Token);
            if (!RgbRefresh.IsEnabled || sdk.Pending() || RgbDevices.Items.Count != 0)
                throw new InvalidOperationException("Opening the palette connected before explicit opt-in.");

            RgbRefresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using (var client = await sdk.AcceptTcpClientAsync(limit.Token))
            using (var stream = client.GetStream())
            {
                await ExpectReadCommandAsync(stream, 40, 0, true, limit.Token);
                await ReplyAsync(stream, 40, Word(5), limit.Token);
                await ExpectReadCommandAsync(stream, 0, 0, false, limit.Token);
                await ReplyAsync(stream, 0, Word(1), limit.Token);
                await ExpectReadCommandAsync(stream, 1, 0, true, limit.Token);
                await ReplyAsync(stream, 1, FakeController(), limit.Token);
                byte[] unexpected = new byte[1];
                if (await stream.ReadAsync(unexpected, limit.Token) != 0)
                    throw new InvalidOperationException("Read-only inventory sent an extra command.");
            }

            while (rgbRequest is not null) await Task.Delay(15, limit.Token);
            if (RgbDevices.Items.Count != 1 || RgbDevices.Items[0] is not string label ||
                label != "CI Synthetic · NEXORA Fixture" ||
                !RgbStatus.Text.Contains("Контроллеров в SDK: 1.", StringComparison.Ordinal) || !RgbRefresh.IsEnabled)
                throw new InvalidOperationException("The installed inventory did not display the mock controller.");

            RgbRefresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using (var client = await sdk.AcceptTcpClientAsync(limit.Token))
            using (var stream = client.GetStream())
            {
                await ExpectReadCommandAsync(stream, 40, 0, true, limit.Token);
                if (rgbRequest is null) throw new InvalidOperationException("Expected a pending request.");
                HomeNav.IsChecked = true;
                var closed = stream.ReadAsync(new byte[1], limit.Token).AsTask();
                if (await closed.WaitAsync(TimeSpan.FromSeconds(1), limit.Token) != 0 ||
                    rgbRequest is not null || RgbDevices.Items.Count != 0)
                    throw new InvalidOperationException("Leaving RGB did not clear the pending read.");
            }
            RgbNav.IsChecked = true;
            await Task.Delay(180, limit.Token);
            if (RgbDevices.Items.Count != 0 || !RgbRefresh.IsEnabled || sdk.Pending())
                throw new InvalidOperationException("Returning to RGB displayed stale data or made a new connection.");
        }
        finally { HomeNav.IsChecked = true; sdk.Stop(); }
    }

    private static async Task ExpectReadCommandAsync(NetworkStream stream, uint command, uint device, bool version,
        CancellationToken token)
    {
        byte[] bytes = new byte[version ? 20 : 16];
        await stream.ReadExactlyAsync(bytes, token);
        if (!bytes.AsSpan(0, 4).SequenceEqual("ORGB"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4)) != device ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8, 4)) != command ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12, 4)) != (version ? 4u : 0u) ||
            version && BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16, 4)) != 5)
            throw new InvalidDataException("Unexpected command in read-only fixture.");
    }

    private static async Task ReplyAsync(NetworkStream stream, uint command, byte[] payload, CancellationToken token)
    {
        byte[] bytes = new byte[16 + payload.Length];
        "ORGB"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8, 4), command);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12, 4), payload.Length);
        payload.CopyTo(bytes, 16);
        await stream.WriteAsync(bytes, token);
    }

    private static byte[] Word(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    private static byte[] FakeController()
    {
        var name = "CI Synthetic\0"u8;
        var vendor = "NEXORA Fixture\0"u8;
        byte[] bytes = new byte[12 + name.Length + vendor.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8, 2), (ushort)name.Length);
        name.CopyTo(bytes.AsSpan(10));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10 + name.Length, 2), (ushort)vendor.Length);
        vendor.CopyTo(bytes.AsSpan(12 + name.Length));
        return bytes;
    }
}
