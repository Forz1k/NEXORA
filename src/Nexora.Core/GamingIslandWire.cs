using System.Buffers.Binary;

namespace Nexora.Core;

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
}
