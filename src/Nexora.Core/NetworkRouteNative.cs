using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Nexora.Core;

internal static class NetworkRouteNative
{
    [DllImport("iphlpapi.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetBestInterfaceEx([In] byte[] destination,out uint index);

    // Windows sockaddr_in (16) / sockaddr_in6 (28). Network address bytes are
    // already big endian; family and IPv6 zone are native little endian.
    internal static byte[]? SocketAddress(IPAddress ip)
    {
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = new byte[16];
            BinaryPrimitives.WriteUInt16LittleEndian(b,2);
            ip.GetAddressBytes().CopyTo(b,4);
            return b;
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && !ip.IsIPv4MappedToIPv6 &&
            ip.ScopeId is >=0 and <=uint.MaxValue)
        {
            byte[] b = new byte[28];
            BinaryPrimitives.WriteUInt16LittleEndian(b,23);
            ip.GetAddressBytes().CopyTo(b,8);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(24),(uint)ip.ScopeId);
            return b;
        }
        return null;
    }

    // Read-only, no DNS, sockets, external traffic, admin elevation, changes to routes or adapter settings.
    internal static NetworkRouteObservation? Read(NetworkProbeTarget target)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var ip = IPAddress.Parse(target.Address);
            var address = SocketAddress(ip);
            if (address == null || GetBestInterfaceEx(address,out uint index) != 0 || index == 0) return null;
            NetworkRouteObservation? found = null;
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || string.IsNullOrWhiteSpace(adapter.Id)) continue;
                try
                {
                    if (!adapter.Supports(ip.AddressFamily == AddressFamily.InterNetwork
                        ? NetworkInterfaceComponent.IPv4 : NetworkInterfaceComponent.IPv6)) continue;
                    var props = adapter.GetIPProperties();
                    int? candidate = ip.AddressFamily == AddressFamily.InterNetwork
                        ? props.GetIPv4Properties()?.Index : props.GetIPv6Properties()?.Index;
                    if (candidate is not >0 || (uint)candidate.Value != index) continue;
                    if (found != null) return null; // ambiguous enumeration
                    found = new(ip.AddressFamily,index,adapter.Id,adapter.Name);
                }
                catch (Exception e) when(e is NetworkInformationException or NotSupportedException) { return null; }
            }
            // The table may change during enumeration. A second matching lookup is
            // only a consistency check, not an atomic route/adapter snapshot.
            return found != null && GetBestInterfaceEx(address,out uint check) == 0 && check == index ? found : null;
        }
        catch (Exception e) when(e is NetworkInformationException or NotSupportedException or UnauthorizedAccessException or
            DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or SocketException or ArgumentException)
        { return null; }
    }
}
