using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

internal readonly record struct DesktopNetworkReading(string DisplayName, WidgetNetworkSample Sample);

internal static class DesktopNetworkBadge
{
    private static readonly WidgetSampleBroker<NetworkInterface?> Routes =
        new(ReadRoute, () => Environment.TickCount64, intervalMilliseconds: 2000);

    // Reserved documentation addresses. These sockaddr records are used only for a local
    // route-table lookup: no sockets are connected, and nothing is sent to these addresses.
    private static readonly byte[] IPv4Destination = Destination("192.0.2.1");
    private static readonly byte[] IPv6Destination = Destination("2001:db8::1");

    internal static async Task<DesktopNetworkReading?> RequestSample()
    {
        var adapter = await Routes.Read().ConfigureAwait(false);
        if (adapter is null) return null;
        var reading = await NetworkPassiveSampler.Request(adapter).ConfigureAwait(false);
        return reading is null ? null : ReadBadge(adapter, reading);
    }

    private static NetworkInterface? ReadRoute()
    {
        try
        {
            var route = new WidgetNetworkRoute(BestIndex(IPv4Destination), BestIndex(IPv6Destination));
            if (route.Unavailable) return null;
            NetworkInterface? ipv6 = null;
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                try
                {
                    var properties = adapter.GetIPProperties();
                    if (route.IPv4Index > 0 && adapter.Supports(NetworkInterfaceComponent.IPv4) &&
                        route.MatchesIPv4(properties.GetIPv4Properties()?.Index))
                        return adapter;
                    if (route.IPv6Index > 0 && adapter.Supports(NetworkInterfaceComponent.IPv6) &&
                        route.MatchesIPv6(properties.GetIPv6Properties()?.Index))
                        ipv6 = adapter;
                }
                catch (NetworkInformationException) { /* Interface disappeared during enumeration. */ }
            }
            return ipv6;
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or
            UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        { return null; }
    }

    private static DesktopNetworkReading ReadBadge(NetworkInterface adapter, PassiveNetworkReading reading)
    {
        string name = new(adapter.Name.Where(c => !char.IsControl(c) &&
            char.GetUnicodeCategory(c) != UnicodeCategory.Format).Take(64).ToArray());
        if (string.IsNullOrWhiteSpace(name)) name = adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Сетевой адаптер";
        return new(name, new(reading.Counters.AdapterId, reading.Counters.Received, reading.Counters.Sent, reading.MeasuredMilliseconds));
    }

    private static byte[] Destination(string address)
    {
        var socketAddress = new IPEndPoint(IPAddress.Parse(address), port: 0).Serialize();
        return socketAddress.Buffer.Span[..socketAddress.Size].ToArray();
    }

    private static int BestIndex(byte[] destination) =>
        GetBestInterfaceEx(destination, out uint index) == 0 && index <= int.MaxValue ? (int)index : 0;

    // Sockaddr sizes and address encoding are supplied by .NET's IPEndPoint.Serialize().
    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetBestInterfaceEx([In] byte[] destinationAddress, out uint bestIfIndex);

    internal static void Render(TextBlock value, TextBlock detail, DesktopNetworkReading? current, WidgetNetworkRate? rate)
    {
        string Pair(double n) => n >= 1048576d ? $"{n/1048576d:0.#} МиБ/с" : $"{n/1024d:0.#} КиБ/с";
        if (rate is { } r)
        {
            value.Text = "↓ " + Pair(r.ReceiveBytesPerSecond);
            detail.Text = "↑ " + Pair(r.SendBytesPerSecond) + " · " + current?.DisplayName;
        }
        else
        {
            value.Text = "↓ —";
            detail.Text = current is { } adapter ? "↑ — · " + adapter.DisplayName : "Нет данных адаптера";
        }
    }
}
