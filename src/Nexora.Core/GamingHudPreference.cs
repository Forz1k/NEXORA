using System.Buffers.Binary;
namespace Nexora.Core;
internal static class GamingHudPreference{
    // Only three product choices. Never assign rights to unsupported secondary/exclusive/Always toggles.
    internal static bool Valid(byte mode,byte shortcut)=>mode<=2 && (mode==1?shortcut is >=1 and <=3:shortcut==0);
    internal static GamingOverlayMode Mode(byte mode)=>mode switch{0=>GamingOverlayMode.Adaptive,1=>GamingOverlayMode.HotkeyOnly,2=>GamingOverlayMode.Hidden,_=>(GamingOverlayMode)255};
    // Only a transient authenticated display hint; no game indicator, metric, identity or command crosses the pipe.
    internal static byte[] Suppress(ulong sequence,ulong tick){
        if(sequence==0||tick==0)throw new ArgumentOutOfRangeException(nameof(sequence));
        byte[] raw=new byte[24];"NXG1"u8.CopyTo(raw);raw[4]=7;raw[5]=2;
        BinaryPrimitives.WriteUInt64LittleEndian(raw.AsSpan(8),sequence);BinaryPrimitives.WriteUInt64LittleEndian(raw.AsSpan(16),tick);return raw;
    }
}
