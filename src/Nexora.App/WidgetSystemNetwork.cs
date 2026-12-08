using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private sealed record NetworkObservation(long Ticks, Dictionary<string, WidgetNetworkCounters> Counters);
    private NetworkObservation? lastNetworkObservation;
    private long nextNetworkObservation;
    private int networkContext;
    private bool networkObservationPending;
    private bool NetworkPageVisible => IsVisible && WindowState != WindowState.Minimized &&
        WidgetsPage.Visibility == Visibility.Visible;

    private void ResetNetworkObservation()
    {
        ++networkContext;
        nextNetworkObservation = 0;
        lastNetworkObservation = null;
    }

    private async void RenderSystemNetwork()
    {
        if (safeMode)
        {
            WidgetNetwork.Text = "Недоступно в безопасном режиме";
            return;
        }

        long now = Environment.TickCount64;
        if (!NetworkPageVisible || networkObservationPending || now < nextNetworkObservation) return;
        int context = networkContext;
        networkObservationPending = true;
        nextNetworkObservation = now + 5_000;
        if (lastNetworkObservation is null) WidgetNetwork.Text = "Замер локального трафика…";
        try
        {
            var current = await Task.Run(ReadNetworkObservation);
            if (context != networkContext || !NetworkPageVisible) return;
            if (current is null)
            {
                lastNetworkObservation = null;
                WidgetNetwork.Text = "Счётчики сети недоступны";
                return;
            }
            WidgetNetwork.Text = current.Counters.Count == 0
                ? "Нет активных Ethernet или Wi‑Fi"
                : lastNetworkObservation is { } previous &&
                  WidgetNetworkRate.Between(previous.Counters, current.Counters,
                      (current.Ticks - previous.Ticks) / 1000d) is { } rate
                    ? rate.Format()
                    : "Собираем показания…";
            lastNetworkObservation = current;
        }
        finally { networkObservationPending = false; }
    }

    private static NetworkObservation? ReadNetworkObservation()
    {
        try
        {
            var counters = new Dictionary<string, WidgetNetworkCounters>(StringComparer.Ordinal);
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or
                        NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.Wireless80211))
                    continue;
                var stats = adapter.GetIPStatistics();
                if (stats.BytesReceived < 0 || stats.BytesSent < 0 ||
                    !counters.TryAdd(adapter.Id, new(stats.BytesReceived, stats.BytesSent)))
                    return null;
            }
            // Identifiers stay in volatile memory only. There are no addresses, network requests or logs.
            return new(Environment.TickCount64, counters);
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }
}
