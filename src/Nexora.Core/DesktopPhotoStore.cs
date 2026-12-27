using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace Nexora.Core;

internal sealed record DesktopPhoto(string Stamp,WallpaperPng Png);

// This fixed app-profile envelope is the only photo path the renderer sees.
// It stores normalized pixels and exact-layout/content digests, never a source path.
internal sealed class DesktopPhotoStore(string directory)
{
    internal const string FileName="desktop-photo-v1.bin";
    internal const int MaxPngBytes=2*1024*1024;
    private const int HeaderBytes=88; // magic, layout digest, PNG digest, epoch nonce, length
    private static readonly byte[] Disabled="disabled"u8.ToArray();
    private readonly string root=Path.GetFullPath(directory);
    private string PhotoPath=>Path.Combine(root,FileName);
    private string LayoutPath=>Path.Combine(root,DesktopWidgetRollback.LayoutName);
    private static bool Same(byte[]? a,byte[]? b)=>a is null?b is null:b is not null&&a.AsSpan().SequenceEqual(b);
    private static bool ValidLayout(byte[] expected)
    {
        if(expected.Length is <=0 or >DesktopWidgetLayout.MaxBytes)return false;
        var rows=JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(expected,DesktopWidgetLayout.Json);
        return rows is not null&&DesktopWidgetLayout.IsValid(rows)&&rows.Any(p=>p.Kind=="photo");
    }
    private FileStream? Open(string path,int bound)
    {
        WidgetBoardStore.RequireUnredirected(root);FileAttributes attrs;
        try{attrs=File.GetAttributes(path);}catch(FileNotFoundException){return null;}catch(DirectoryNotFoundException){return null;}
        if((attrs&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device|FileAttributes.Offline))!=0)
            throw new InvalidDataException("Not a plain local photo profile file.");
        var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        try
        {
            _=WindowsCatalogFile.ReadIdentity(input,path);
            if(input.Length is <=0||input.Length>bound)throw new InvalidDataException("Photo profile file size.");
            return input;
        }
        catch{input.Dispose();throw;}
    }
    private byte[]? Read(string path,int bound)
    {
        using var s=Open(path,bound);
        if(s is null)return null;
        var bytes=new byte[(int)s.Length];s.ReadExactly(bytes);
        if(s.ReadByte()!=-1)throw new InvalidDataException("Photo profile file changed.");
        return bytes;
    }
    private bool LayoutMatches(byte[] expected)=>ValidLayout(expected)&&Same(Read(LayoutPath,DesktopWidgetLayout.MaxBytes),expected);
    private static string? HeaderStamp(byte[] header,long fileLength,byte[] expected)
    {
        if(header.Length!=HeaderBytes||!header.AsSpan(0,4).SequenceEqual("NXP1"u8)||
            !header.AsSpan(4,32).SequenceEqual(SHA256.HashData(expected)))return null;
        int n=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(84,4));
        if(n is <57 or >MaxPngBytes||fileLength!=HeaderBytes+n||new Guid(header.AsSpan(68,16))==Guid.Empty)return null;
        // Exact publication identity including layout, digest, random epoch, payload length.
        return Convert.ToHexString(SHA256.HashData(header));
    }
    internal DesktopPhoto? Load(byte[] expected)
    {
        try
        {
            if(!LayoutMatches(expected))return null;
            using var s=Open(PhotoPath,HeaderBytes+MaxPngBytes);
            if(s is null||s.Length<HeaderBytes)return null;
            var header=new byte[HeaderBytes];s.ReadExactly(header);
            if(HeaderStamp(header,s.Length,expected) is not {} stamp)return null;
            var png=new byte[(int)(s.Length-HeaderBytes)];s.ReadExactly(png);
            if(s.ReadByte()!=-1||!header.AsSpan(36,32).SequenceEqual(SHA256.HashData(png)))return null;
            var parsed=WallpaperLibrary.ParsePhotoSnapshot(png);
            return LayoutMatches(expected)&&IsCurrent(expected,stamp)?new(stamp,parsed):null;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {return null;}
    }
    // A cached already-validated bitmap may remain only while its exact small
    // envelope header and layout are still current. Never decode/poll pixels.
    internal bool IsCurrent(byte[] expected,string stamp)
    {
        try
        {
            if(!LayoutMatches(expected))return false;
            using var s=Open(PhotoPath,HeaderBytes+MaxPngBytes);
            if(s is null||s.Length<HeaderBytes)return false;
            var header=new byte[HeaderBytes];s.ReadExactly(header);
            return HeaderStamp(header,s.Length,expected)==stamp;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {return false;}
    }
    internal void Publish(byte[] expected,WallpaperPng png)
    {
        if(!LayoutMatches(expected))throw new InvalidDataException("Saved photo layout changed.");
        if(png.Bytes.Length>MaxPngBytes)throw new InvalidDataException("Photo size.");
        var snapshot=png.Bytes.ToArray();
        var parsed=WallpaperLibrary.ParsePhotoSnapshot(snapshot);
        if(parsed.Width!=png.Width||parsed.Height!=png.Height)throw new InvalidDataException("Photo dimensions changed.");
        byte[] all=new byte[HeaderBytes+snapshot.Length];
        "NXP1"u8.CopyTo(all);SHA256.HashData(expected).CopyTo(all,4);SHA256.HashData(snapshot).CopyTo(all,36);
        Guid.NewGuid().ToByteArray().CopyTo(all,68);BinaryPrimitives.WriteInt32LittleEndian(all.AsSpan(84,4),snapshot.Length);
        snapshot.CopyTo(all,HeaderBytes);
        Replace(all,Read(PhotoPath,HeaderBytes+MaxPngBytes),()=>LayoutMatches(expected));
    }
    internal void Revoke()
    {
        var old=Read(PhotoPath,HeaderBytes+MaxPngBytes);
        if(old is null||old.AsSpan().SequenceEqual(Disabled))return;
        // Replace the active managed copy; the original user file is never touched.
        Replace(Disabled,old,()=>true);
    }
    private void Replace(byte[] payload,byte[]? prior,Func<bool> permitted)
    {
        string tmp=Path.Combine(root,".desktop-photo-"+Guid.NewGuid().ToString("N")+".tmp");
        bool owned=false;WidgetBoardStore.RequireUnredirected(root);
        try
        {
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {owned=true;_=WindowsCatalogFile.ReadIdentity(output,tmp);output.Write(payload);output.Flush(true);}
            if(!permitted()||!Same(prior,Read(PhotoPath,HeaderBytes+MaxPngBytes)))throw new IOException("Photo publication changed externally.");
            WidgetBoardStore.RequireUnredirected(root);File.Move(tmp,PhotoPath,overwrite:prior is not null);owned=false;
        }
        finally{if(owned){WidgetBoardStore.RequireUnredirected(root);File.Delete(tmp);}}
    }
}
