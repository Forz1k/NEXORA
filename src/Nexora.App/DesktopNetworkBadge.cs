using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

internal readonly record struct DesktopNetworkReading(string DisplayName, WidgetNetworkSample Sample);

internal static class DesktopNetworkBadge
{
    private static int activeRead;

    internal static DesktopNetworkReading? Read()
    {
        // A retired Explorer host and its replacement must not start overlapping OS queries.
        if (Interlocked.CompareExchange(ref activeRead, 1, 0) != 0) return null;
        try
        {
            // No requests, DNS, interface changes, capture or PID enumeration.
            // One operational Ethernet/Wi-Fi adapter, not an aggregate that can double-count virtual links.
            var network = NetworkInterface.GetAllNetworkInterfaces()
                .Where(x => x.OperationalStatus == OperationalStatus.Up && IsLocalType(x.NetworkInterfaceType))
                .OrderBy(x => x.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                .ThenBy(x => x.Id, StringComparer.Ordinal).FirstOrDefault();
            if (network is null) return null;
            var counters = network.GetIPStatistics();
            long received = counters.BytesReceived, sent = counters.BytesSent;
            if (received < 0 || sent < 0 || string.IsNullOrEmpty(network.Id)) return null;
            string name = new(network.Name.Where(c => !char.IsControl(c)).Take(64).ToArray());
            if (string.IsNullOrWhiteSpace(name)) name = network.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Ethernet";
            return new(name, new(network.Id, received, sent, Environment.TickCount64));
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or UnauthorizedAccessException)
        { return null; }
        finally { Volatile.Write(ref activeRead, 0); }
    }

    private static bool IsLocalType(NetworkInterfaceType type) => type is NetworkInterfaceType.Ethernet or
        NetworkInterfaceType.Ethernet3Megabit or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx or
        NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211;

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
