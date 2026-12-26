using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Nexora.Connect;

/// <summary>Read-only local adapter state. No routing, packet transmission, firewall or network configuration.</summary>
internal static class WindowsLanObservation
{
    // Windows SDK netioapi.h MIB_IF_ROW2 (x64), verified against the existing
    // native/crates/nexora-telemetry definition. Only fields used for eligibility
    // are declared; the remaining bytes exist in the full-size blittable buffer.
    [StructLayout(LayoutKind.Explicit,Size=1352)]
    internal struct MibIfRow2
    {
        [FieldOffset(0)] internal ulong Luid;
        [FieldOffset(8)] internal uint Index;
        [FieldOffset(12)] internal Guid InterfaceGuid;
        [FieldOffset(1128)] internal uint Type;
        [FieldOffset(1132)] internal uint TunnelType;
        [FieldOffset(1140)] internal uint PhysicalMedium;
        [FieldOffset(1144)] internal uint AccessType;
        [FieldOffset(1148)] internal uint DirectionType;
        [FieldOffset(1152)] internal byte Flags;
        [FieldOffset(1156)] internal uint OperStatus;
        [FieldOffset(1160)] internal uint AdminStatus;
        [FieldOffset(1164)] internal uint MediaConnectState;
        [FieldOffset(1168)] internal Guid NetworkGuid;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("iphlpapi.dll",ExactSpelling=true)]
    private static extern uint GetIfEntry2Ex(uint level,ref MibIfRow2 row);
    internal static bool KnownAbi()=>Marshal.SizeOf<MibIfRow2>()==1352&&
        Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.Index)).ToInt32()==8&&
        Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.Flags)).ToInt32()==1152&&
        Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.OperStatus)).ToInt32()==1156&&
        Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.NetworkGuid)).ToInt32()==1168;
    [SupportedOSPlatform("windows")]
    private static MibIfRow2 Query(uint index)
    {
        if(RuntimeInformation.ProcessArchitecture!=Architecture.X64 || !KnownAbi() || index==0)
            throw new NotSupportedException("Unsupported interface ABI");
        var row=new MibIfRow2{Index=index};
        // MibIfEntryNormalWithoutStatistics, Windows 10 1703+. No counters read or used.
        if(GetIfEntry2Ex(2,ref row)!=0||row.Index!=index||row.Luid==0)
            throw new InvalidOperationException("Interface state unavailable");
        return row;
    }
    [SupportedOSPlatform("windows")]
    internal static IReadOnlyList<LanObservation> Read(uint exact)
    {
        if(!PrivateLanPolicy.IsPrivate(exact))return [];
        var result=new List<LanObservation>();
        long started=System.Diagnostics.Stopwatch.GetTimestamp();
        // Enumerate only local assigned addresses; query native state only for exact matching interface.
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            var props=nic.GetIPProperties();
            foreach(var address in props.UnicastAddresses.Where(x=>x.Address.AddressFamily==AddressFamily.InterNetwork &&
                         PrivateLanPolicy.V4(x.Address)==exact))
            {
                var ip4=props.GetIPv4Properties();if(ip4==null||ip4.Index<=0)
                    throw new InvalidOperationException("Interface index unavailable");
                var row=Query((uint)ip4.Index);
                result.Add(new(exact,address.PrefixLength,row.Index,row.Luid,row.InterfaceGuid,row.NetworkGuid,
                    nic.OperationalStatus==OperationalStatus.Up,address.DuplicateAddressDetectionState==DuplicateAddressDetectionState.Preferred,
                    Guid.TryParse(nic.Id,out var id)&&id==row.InterfaceGuid,(uint)nic.NetworkInterfaceType,row.Type,
                    row.TunnelType,row.PhysicalMedium,row.AccessType,row.DirectionType,row.Flags,row.OperStatus,row.AdminStatus,row.MediaConnectState));
            }
        }
        if(System.Diagnostics.Stopwatch.GetElapsedTime(started)>TimeSpan.FromSeconds(2))
            throw new InvalidOperationException("Delayed interface observation");
        return result;
    }
    [SupportedOSPlatform("windows")]
    internal static bool HostedLoopbackAbiProbe()
    {
        // Test harness only: one known loopback interface READ; never query/activate a LAN interface.
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")return false;
        int idx=NetworkInterface.LoopbackInterfaceIndex;if(idx<=0)return false;
        var row=Query((uint)idx);
        return row.Index==idx&&row.Type==24&&row.AccessType==1&&row.InterfaceGuid!=Guid.Empty&&(row.Flags&1)==0;
    }
}
