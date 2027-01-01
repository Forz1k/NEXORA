using System.Buffers.Binary;

namespace Nexora.Core;

internal readonly record struct GamingWireMeter(ulong TickMs,ushort Fps10,uint MeanMs100);
internal readonly record struct GamingWireAlert(ulong TickMs,GamingNoticeKind Kind,ushort BaselineMs10,ushort ObservedMs10);
internal readonly record struct GamingWireDetails(GamingWireMeter? Meter,GamingWireAlert? Alert);

// Read-only one-way display snapshot on the existing verified Studio-parent → Island-child pipe.
// No title/path, process identifier, command, floating point, user text, or persisted authority.
internal static class GamingIslandWire
{
    internal const int Bytes=32;
    internal const int MaxAgeMs=6000;
    internal static byte[] Encode(ulong sequence,ulong tickMs,int? observedSeconds,ushort? presentFpsTenths=null)
    {
        if(sequence==0 || observedSeconds is <0 or >31_536_000 ||
           (presentFpsTenths!=null && (observedSeconds==null || presentFpsTenths==ushort.MaxValue)))throw new ArgumentOutOfRangeException();
        var b=new byte[Bytes];"NXG1"u8.CopyTo(b);b[4]=1;b[5]=(byte)(observedSeconds==null?0:1);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(8),sequence);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(16),tickMs);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(24),(uint)(observedSeconds??0));
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(28),presentFpsTenths??ushort.MaxValue);return b;
    }

    internal const int DetailBytes=56;
    internal static byte[] EncodeDetails(ulong sequence,ulong tickMs,int elapsed,GamingWireDetails value)
    {
        static bool Consistent(GamingWireMeter m){
            // Exact integer rounding intervals: (FPS * mean external interval milliseconds)==1000.
            // These are independently rounded measurements from the same raw ≈1s bin.
            ulong f=m.Fps10*2UL,ms=m.MeanMs100*2UL;
            return f>0 && ms>0 && (f-1)*(ms-1)<=4_000_000 && (f+1)*(ms+1)>4_000_000;
        }
        if((value.Meter is {} m && !Consistent(m)) || value is {Meter:null,Alert:null} || value.Meter is {TickMs:0} or {Fps10:0 or ushort.MaxValue} or {MeanMs100:0 or >125000} ||
           value.Alert is {TickMs:0} or {BaselineMs10:0 or ushort.MaxValue} or {ObservedMs10:0 or ushort.MaxValue} ||
           (value.Alert is {} alert && !Enum.IsDefined(alert.Kind)))throw new ArgumentOutOfRangeException(nameof(value));
        byte[] b=new byte[DetailBytes];Encode(sequence,tickMs,elapsed,value.Meter?.Fps10).CopyTo(b,0);
        b[4]=2;b[6]=value.Alert is {} a?(byte)(1+(byte)a.Kind):(byte)0;
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(32),value.Meter?.TickMs??0);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(40),value.Alert?.TickMs??0);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(48),value.Alert?.BaselineMs10??ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(50),value.Alert?.ObservedMs10??ushort.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(52),value.Meter?.MeanMs100??uint.MaxValue);
        return b;
    }
}
