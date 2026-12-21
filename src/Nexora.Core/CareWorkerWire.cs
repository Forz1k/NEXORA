using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace Nexora.Core;

// Read-only facts, not PreparedPlan. The product keeps only the first 40 safe preview rows
// and 100K bounded IDs, not two copies of every plan record.
internal sealed class CareWorkerWire(byte rule)
{
    internal const int Limit=100_000, Page=64, Header=36, Row=137, PreviewLimit=40;
    private readonly HashSet<(uint Volume,ulong File)> ids=[];
    private readonly List<PreviewCleanup.PreviewItem> preview=[];
    private uint sequence;
    internal uint Visited {get;private set;}
    internal ulong Blocked {get;private set;}
    internal ulong EnumerationErrors {get;private set;}
    internal long Bytes {get;private set;}
    internal int Count => ids.Count;
    internal IReadOnlyList<PreviewCleanup.PreviewItem> Preview => preview;
    // 0 more, 1 complete, 2 partial, 3 cancelled, 4 unavailable.
    internal byte Status {get;private set;}
    internal static byte[] Request(byte id)=>[(byte)'N',(byte)'C',(byte)'2',(byte)'0',1,id,0,0];

    internal int Next(ReadOnlySpan<byte> header)
    {
        if(header.Length!=Header || Status!=0 || !header[..4].SequenceEqual("NC20"u8) ||
            header[4]!=1 || header[5]!=rule || header[6]>4 || header[7]>Page)throw Bad();
        uint seq=BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        ulong visited=BinaryPrimitives.ReadUInt64LittleEndian(header[12..]),
            inaccessible=BinaryPrimitives.ReadUInt64LittleEndian(header[20..]),
            errors=BinaryPrimitives.ReadUInt64LittleEndian(header[28..]);
        byte state=header[6],n=header[7];
        if(seq!=++sequence || sequence>1564 || visited>Limit || visited<Visited || visited-Visited>Page ||
            (state==0 && visited-Visited!=Page) || n>visited-Visited || inaccessible<Blocked ||
            inaccessible-Blocked+n>visited-Visited || errors<EnumerationErrors || errors>1 ||
            (state==1 && (inaccessible!=0 || errors!=0)) ||
            (state==2 && inaccessible+errors==0 && visited!=Limit) ||
            (state==4 && (seq!=1 || visited+inaccessible+errors+n!=0)))throw Bad();
        Visited=(uint)visited;Blocked=inaccessible;EnumerationErrors=errors;Status=state;
        return n;
    }

    internal void Add(ReadOnlySpan<byte> r)
    {
        if(r.Length!=Row)throw Bad();
        var leaf=r[28..];int len=leaf.IndexOf((byte)0);if(len<0)len=leaf.Length;
        if(len==0 || leaf[len..].IndexOfAnyExcept((byte)0)>=0 ||
            leaf[..len].IndexOfAnyInRange((byte)128,byte.MaxValue)>=0)throw Bad();
        string name=Encoding.ASCII.GetString(leaf[..len]);
        if(!NameAllowed(name))throw Bad();
        uint volume=BinaryPrimitives.ReadUInt32LittleEndian(r);
        ulong file=BinaryPrimitives.ReadUInt64LittleEndian(r[4..]),
            when=BinaryPrimitives.ReadUInt64LittleEndian(r[12..]),size=BinaryPrimitives.ReadUInt64LittleEndian(r[20..]);
        ulong max=rule switch {1=>256UL<<20,2=>2UL<<20,3=>32UL<<20,4 or 5=>4UL<<20,6=>CareArchiveObservation.MaxBytes,7=>12UL<<20,_=>0};
        if(file==0 || when==0 || when>(ulong)DateTime.UtcNow.ToFileTimeUtc() || size<64 || size>max ||
            !ids.Add((volume,file)) || Count>Visited || Count>Limit)throw Bad();
        Bytes=checked(Bytes+(long)size);
        if(preview.Count<PreviewLimit)preview.Add(new(name,(long)size));
    }
    private bool NameAllowed(string name)=>rule switch
    {
        1=>PreviewCleanup.IsNormalizedLeaf(CareRegistry.Kind.Video,name),
        2=>PreviewCleanup.IsNormalizedLeaf(CareRegistry.Kind.Msi,name),
        3=>PreviewCleanup.IsNormalizedLeaf(CareRegistry.Kind.Dump,name),
        4=>PreviewCleanup.IsNormalizedLeaf(CareRegistry.Kind.JavaFatal,name),
        5=>PreviewCleanup.IsNormalizedLeaf(CareRegistry.Kind.MsbuildFailure,name),
        6=>name=="nexora.log.1",
        7=>Regex.IsMatch(name,@"\A\.import-[a-f0-9]{32}\.tmp\z",RegexOptions.CultureInvariant),
        _=>false
    };
    private static InvalidDataException Bad()=>new("Invalid System Care Worker frame.");
}
