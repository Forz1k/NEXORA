using Nexora.Core;
using System.Buffers.Binary;
using System.IO.Compression;

internal static class DesktopPhotoChecks
{
    internal static readonly (string Name,Action<string> Run)[] All=[
        ("Desktop photo reuses bounded PNG CRC and exact scanline preflight; rejects metadata, animation and oversize",Preflight),
        ("Photo envelope publishes only verified image, exact layout/digest/epoch, revoke and no default display",Publication),
        ("Photo rejects changed, corrupt and occupied profile paths; previous published bytes survive rejected writes",Invalid)
    ];
    private static void Check(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    private static void Refuse(Action action)
    {try{action();}catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){return;}throw new InvalidOperationException("Accepted unsafe photo.");}
    // Test-only deterministic 2x2 RGBA PNG data, not a second production decoder.
    internal static byte[] Png(bool metadata=false,bool animation=false,int width=2,bool overInflation=false)
    {
        using var png=new MemoryStream();png.Write(new byte[]{137,80,78,71,13,10,26,10});
        void Chunk(string type,byte[] payload)
        {
            Span<byte> size=stackalloc byte[4];BinaryPrimitives.WriteInt32BigEndian(size,payload.Length);png.Write(size);
            var body=System.Text.Encoding.ASCII.GetBytes(type).Concat(payload).ToArray();png.Write(body);
            uint crc=0xffffffff;
            foreach(byte value in body){crc^=value;for(int bit=0;bit<8;bit++)crc=(crc&1)!=0?(crc>>1)^0xedb88320:crc>>1;}
            BinaryPrimitives.WriteUInt32BigEndian(size,~crc);png.Write(size);
        }
        byte[] header=new byte[13];BinaryPrimitives.WriteInt32BigEndian(header,width);BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4,4),2);
        header[8]=8;header[9]=6;Chunk("IHDR",header);
        if(metadata)Chunk("iTXt","private"u8.ToArray());
        if(animation)Chunk("acTL",new byte[8]);
        using var compressed=new MemoryStream();
        using(var z=new ZLibStream(compressed,CompressionLevel.SmallestSize,true))
        {
            z.Write(new byte[]{0,255,0,0,255,0,255,0,255,0,0,0,255,255,255,255,255,255});
            if(overInflation)z.WriteByte(0);
        }
        Chunk("IDAT",compressed.ToArray());Chunk("IEND",[]);return png.ToArray();
    }
    private static byte[] Layout(string dir)
    {
        Directory.CreateDirectory(dir);
        DesktopWidgetPlacement[] rows=[new("photo","QA",0,10,80),new("photo","QA",100,80,100,Slot:1)];
        Check(DesktopWidgetLayout.IsValid(rows)&&DesktopWidgetLayout.Import(DesktopWidgetLayout.Export(rows)).SequenceEqual(rows)&&
            DesktopWidgetLayout.CardSize("photo")==new ValueTuple<int,int>(240,168),"optional photo layout type");
        var layout=DesktopTaskProgressStore.LayoutBytes(rows);
        Check(!DesktopWidgetRollback.IsV19Readable(layout),"old layout accepted photo kind");
        File.WriteAllBytes(Path.Combine(dir,DesktopWidgetRollback.LayoutName),layout);return layout;
    }
    private static void Preflight(string dir)
    {
        Directory.CreateDirectory(dir);string path=Path.Combine(dir,"local.png");
        byte[] valid=Png();File.WriteAllBytes(path,valid);
        var p=WallpaperLibrary.ReadPhotoPng(path);
        Check(p.Width==2&&p.Height==2&&p.Bytes.SequenceEqual(valid)&&WallpaperLibrary.ParsePhotoSnapshot(valid).Width==2,"shared valid PNG parser");
        foreach(var bad in new[]{Png(metadata:true),Png(animation:true),Png(width:2049),Png(overInflation:true)})
        {
            File.WriteAllBytes(path,bad);Refuse(()=>WallpaperLibrary.ReadPhotoPng(path));Check(File.ReadAllBytes(path).SequenceEqual(bad),"source changed");
        }
        var crc=(byte[])valid.Clone();crc[30]^=1;File.WriteAllBytes(path,crc);Refuse(()=>WallpaperLibrary.ReadPhotoPng(path));
        File.WriteAllBytes(path,valid);Check(WallpaperLibrary.ReadPng(path).Bytes.SequenceEqual(valid),"existing gallery parser regression");
        Refuse(()=>WallpaperLibrary.ReadPhotoPng(Path.Combine(dir,"other.jpg")));
    }
    private static void Publication(string dir)
    {
        byte[] layout=Layout(dir);var store=new DesktopPhotoStore(dir);string path=Path.Combine(dir,DesktopPhotoStore.FileName);
        Check(store.Load(layout)==null&&!File.Exists(path),"default no snapshot");
        var png=WallpaperLibrary.ParsePhotoSnapshot(Png());
        store.Publish(layout,png);var first=store.Load(layout);
        Check(first is not null&&first.Png.Bytes.SequenceEqual(png.Bytes)&&store.IsCurrent(layout,first.Stamp),"verified envelope");
        store.Publish(layout,png);var second=store.Load(layout);
        Check(second is not null&&second.Stamp!=first!.Stamp&&!store.IsCurrent(layout,first.Stamp),"publication epoch");
        File.WriteAllBytes(Path.Combine(dir,DesktopWidgetRollback.LayoutName),"[]"u8.ToArray());
        Check(!store.IsCurrent(layout,second!.Stamp)&&store.Load(layout)==null,"layout invalidation");
        store.Revoke();File.WriteAllBytes(Path.Combine(dir,DesktopWidgetRollback.LayoutName),layout);
        Check(store.Load(layout)==null&&!store.IsCurrent(layout,second.Stamp)&&File.ReadAllBytes(path).SequenceEqual("disabled"u8.ToArray()),"old layout cannot restore photo");
    }
    private static void Invalid(string dir)
    {
        byte[] layout=Layout(dir);var store=new DesktopPhotoStore(dir);string path=Path.Combine(dir,DesktopPhotoStore.FileName);
        var png=WallpaperLibrary.ParsePhotoSnapshot(Png());store.Publish(layout,png);
        var original=File.ReadAllBytes(path);Refuse(()=>store.Publish(layout,png with{Width=3}));
        Refuse(()=>store.Publish(layout,new(Png(metadata:true),2,2)));
        Check(original.SequenceEqual(File.ReadAllBytes(path)),"rejected publication lost prior bytes");
        if(OperatingSystem.IsWindows())
        {
            // A live non-delete-shared handle forces actual replace failure on Windows;
            // previous publication stays readable, not pre-revoked.
            using(var pin=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                Refuse(()=>store.Publish(layout,png));
            Check(original.SequenceEqual(File.ReadAllBytes(path))&&store.Load(layout)!=null,"failed atomic move lost prior image");
        }
        var damaged=(byte[])original.Clone();damaged[^1]^=1;File.WriteAllBytes(path,damaged);
        Check(store.Load(layout)==null&&File.ReadAllBytes(path).SequenceEqual(damaged),"corrupt digest accepted or rewritten");
        File.WriteAllBytes(path,original[..24]);Check(store.Load(layout)==null,"truncated envelope accepted");
        File.Delete(path);Directory.CreateDirectory(path);Check(store.Load(layout)==null,"directory read");
        Refuse(()=>store.Publish(layout,png));Check(Directory.Exists(path),"occupied path replaced");
    }
}
