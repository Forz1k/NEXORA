using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Nexora.Connect;

/// <summary>Conservative, exact selected local IPv4 identity. No network trust is inferred from RFC1918.</summary>
internal readonly record struct LanObservation(uint Address,int Prefix,uint Index,ulong Luid,Guid InterfaceGuid,Guid NetworkGuid,
    bool ManagedUp,bool Preferred,bool GuidMatches,uint ManagedType,uint NativeType,uint TunnelType,uint PhysicalMedium,
    uint AccessType,uint DirectionType,byte Flags,uint OperStatus,uint AdminStatus,uint MediaConnectState);

internal static class PrivateLanPolicy
{
    internal static uint? V4(IPAddress? address) => address?.AddressFamily==AddressFamily.InterNetwork
        ? BinaryPrimitives.ReadUInt32BigEndian(address.GetAddressBytes()) : null;
    internal static IPAddress AddressOf(uint address)
    {
        Span<byte> bytes=stackalloc byte[4];BinaryPrimitives.WriteUInt32BigEndian(bytes,address);return new IPAddress(bytes);
    }
    internal static bool IsPrivate(uint v)=>
        (v&0xff000000)==0x0a000000 || (v&0xfff00000)==0xac100000 || (v&0xffff0000)==0xc0a80000;
    internal static uint? ParsePrivate(string text)
    {
        if(!IPAddress.TryParse(text,out var parsed)||parsed.ToString()!=text||V4(parsed) is not {} v||!IsPrivate(v))return null;
        return v;
    }
    internal static bool Confirm(uint address,string? answer)=>answer=="BIND "+AddressOf(address);
    static uint Mask(int prefix)=>uint.MaxValue << (32-prefix);
    static bool Usable(uint v,int prefix)
    {
        if(prefix is <24 or >30 || !IsPrivate(v))return false;
        uint mask=Mask(prefix), network=v&mask,broadcast=network|~mask;
        return v!=network&&v!=broadcast&&IsPrivate(network)&&IsPrivate(broadcast);
    }
    internal static bool Eligible(LanObservation v)=>
        Usable(v.Address,v.Prefix)&&v.Index!=0&&v.Luid!=0&&v.InterfaceGuid!=Guid.Empty&&v.NetworkGuid!=Guid.Empty&&
        v.ManagedUp&&v.Preferred&&v.GuidMatches&&v.ManagedType==v.NativeType&&
        // IF_TYPE_ETHERNET_CSMACD / IF_TYPE_IEEE80211 with explicit physical medium, not an unknown/bare virtual adapter.
        ((v.NativeType==6&&v.PhysicalMedium==14)||(v.NativeType==71&&v.PhysicalMedium is 1 or 9))&&
        v.TunnelType==0&&v.AccessType==2&&v.DirectionType==0&&
        // Require hardware + connector present, reject filter/not authenticated/disconnected/paused/low power/endpoint bits.
        v.Flags==0x05&&v.OperStatus==1&&v.AdminStatus==1&&v.MediaConnectState==1;
    internal static LanObservation? Select(uint exact,IEnumerable<LanObservation> rows)
    {
        var matching=rows.Where(v=>v.Address==exact).Take(2).ToArray();
        return matching.Length==1&&Eligible(matching[0])?matching[0]:null;
    }
    internal static bool PeerAllowed(LanObservation selected,uint peer)=>
        Eligible(selected)&&Usable(peer,selected.Prefix)&&(selected.Address&Mask(selected.Prefix))==(peer&Mask(selected.Prefix));
}

/// <summary>One approved interface lease. An observed mismatch latches off until an explicit new launch.</summary>
internal sealed class PrivateLanLease(LanObservation identity,Func<uint,IReadOnlyList<LanObservation>> read,TimeProvider clock):IDisposable
{
    internal enum Admission {Denied,Throttled,Allowed}
    private sealed class WindowBudget(int limit,TimeProvider clock)
    {
        private readonly object gate=new();
        private readonly Queue<long> hits=new();
        internal bool Take(){
            lock(gate){
                long now=clock.GetTimestamp();
                while(hits.TryPeek(out long oldest)){
                    var age=clock.GetElapsedTime(oldest,now);
                    if(age<TimeSpan.Zero)return false;
                    if(age<TimeSpan.FromSeconds(10))break;
                    _=hits.Dequeue();
                }
                if(hits.Count>=limit)return false;
                hits.Enqueue(now);return true;
            }
        }
    }
    private readonly WindowBudget handshakes=new(32,clock);
    private readonly WindowBudget requests=new(80,clock);
    private int invalidated;
    private readonly CancellationTokenSource invalidation=new();
    private readonly long issued=clock.GetTimestamp();
    private static readonly TimeSpan Lifetime=TimeSpan.FromMinutes(15);
    internal CancellationToken Invalidated=>invalidation.Token;
    internal TimeSpan Remaining {
        get{
            var age=clock.GetElapsedTime(issued);
            return age<TimeSpan.Zero||age>=Lifetime?TimeSpan.Zero:Lifetime-age;
        }
    }
    private void Invalidate(){if(Interlocked.Exchange(ref invalidated,1)==0)invalidation.Cancel();}
    internal void Revoke()=>Invalidate();
    public void Dispose()=>invalidation.Dispose();
    internal IPAddress Address=>PrivateLanPolicy.AddressOf(identity.Address);
    internal int Prefix=>identity.Prefix;
    internal static PrivateLanLease? Acquire(uint exact,Func<uint,IReadOnlyList<LanObservation>> read,TimeProvider? clock=null)
    {
        try {
            var selected=PrivateLanPolicy.Select(exact,read(exact));
            return selected.HasValue?new(selected.Value,read,clock??TimeProvider.System):null;
        }catch(Exception e) when (Unavailable(e)){return null;}
    }
    private static bool Unavailable(Exception e)=> e is System.Net.NetworkInformation.NetworkInformationException
        or InvalidOperationException or UnauthorizedAccessException or NotSupportedException or System.IO.IOException
        or DllNotFoundException or EntryPointNotFoundException or ArgumentException or BadImageFormatException
        or System.ComponentModel.Win32Exception or System.Security.SecurityException;
    internal bool IsCurrent()
    {
        if(Volatile.Read(ref invalidated)!=0)return false;
        if(Remaining<=TimeSpan.Zero){Invalidate();return false;}
        bool same;
        try{same=PrivateLanPolicy.Select(identity.Address,read(identity.Address))==identity;}
        catch(Exception e) when(Unavailable(e)){same=false;}
        if(!same){Invalidate();return false;}
        if(Remaining<=TimeSpan.Zero){Invalidate();return false;}
        return Volatile.Read(ref invalidated)==0;
    }
    private Admission Admit(IPAddress? local,IPAddress? remote,WindowBudget budget)
    {
        // Cheap bound-endpoint and same-subnet prefilter before native interface or key-store reads.
        if(Volatile.Read(ref invalidated)!=0)return Admission.Denied;
        if(Remaining<=TimeSpan.Zero){Invalidate();return Admission.Denied;}
        if(PrivateLanPolicy.V4(local)!=identity.Address || PrivateLanPolicy.V4(remote) is not {} v ||
            !PrivateLanPolicy.PeerAllowed(identity,v))return Admission.Denied;
        if(!budget.Take())return Admission.Throttled; // rate pressure alone must not revoke the lease
        return IsCurrent()?Admission.Allowed:Admission.Denied;
    }
    internal Admission AdmitHandshake(IPAddress? local,IPAddress? remote)=>Admit(local,remote,handshakes);
    internal Admission AdmitRequest(IPAddress? local,IPAddress? remote)=>Admit(local,remote,requests);
}
