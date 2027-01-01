using System.Buffers.Binary;
namespace Nexora.Core;
// Each 3-bit digit is an explicitly chosen display priority. This data is appearance, never source consent.
internal static class GamingCompactProfile{
    internal const int Present=1,FrameTime=2,Duration=3,Clock=4;
    internal static int[] Slots(ushort packed)=>[(packed&7),(packed>>3)&7,(packed>>6)&7];
    internal static ushort Pack(IEnumerable<int> selected){
        var a=selected.Where(x=>x!=0).ToArray();
        if(a.Length>3||a.Any(x=>x is <1 or >4)||a.Distinct().Count()!=a.Length)throw new ArgumentOutOfRangeException(nameof(selected));
        return (ushort)a.Select((v,i)=>v<<(3*i)).Sum();
    }
    internal static bool Valid(ushort w){var a=Slots(w);return w<=511&&a.All(x=>x<=4)&&a.Where(x=>x>0).Distinct().Count()==a.Count(x=>x>0)&&
        !a.SkipWhile(x=>x>0).Any(x=>x!=0);}
    // V5 = old same-schema body + compact priorities. Preserve every old liveness clock, bounds,
    // rendering authority and validation. No wrapper for clears, cues or legacy un-timed FPS.
    internal static byte[] Wrap(byte[] inner,ushort selection){
        if(!Valid(selection)||selection==0||inner.Length<32||!inner.AsSpan(0,4).SequenceEqual("NXG1"u8)||inner[5]!=1||inner[7]!=0||
           inner.Length!=(inner[4] switch{1=>32,2=>56,3 or 6=>GamingIslandWire.ChartBytes,_=>-1})||
           (inner[4]==1&&BinaryPrimitives.ReadUInt16LittleEndian(inner.AsSpan(28))!=ushort.MaxValue))throw new ArgumentOutOfRangeException(nameof(selection));
        var b=new byte[inner.Length+2];inner.CopyTo(b,0);b[7]=b[4];b[4]=5;BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(inner.Length),selection);return b;
    }
}
