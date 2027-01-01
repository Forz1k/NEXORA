using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Nexora.Core;

namespace Nexora.App;

// Studio only. No shell namespace, URL, shell thumbnail handler, file associations, game launch or wire output.
internal static class LocalGameIcon
{
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint ExtractIconExW(string file,int index,out IntPtr large,IntPtr small,uint count);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
    internal static BitmapSource? Read(GameProfile profile)
    {
        try {
            if(profile.LocalIconPng is {} png)return ReadPng(png);
            if(!GameProcessProbe.IsLocalGamePath(profile.Executable)||GamingExecutableCatalog.IsInfrastructure(profile.Executable))return null;
            WallpaperLibrary.RequireLocal(profile.Executable);
            using var pin=File.Open(profile.Executable,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(pin.Length is <64 or >536870912)return null;
            uint n=ExtractIconExW(profile.Executable,0,out var handle,IntPtr.Zero,1);
            try {
                if(n!=1||handle==IntPtr.Zero)return null;
                var icon=Imaging.CreateBitmapSourceFromHIcon(handle,Int32Rect.Empty,BitmapSizeOptions.FromWidthAndHeight(32,32));
                icon.Freeze();return icon;
            } finally {if(handle!=IntPtr.Zero)DestroyIcon(handle);}
        }catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or COMException or InvalidOperationException or FormatException){return null;}
    }
    internal static BitmapSource? ReadPng(string path)
    {
        if(path.Length>350||!Path.IsPathFullyQualified(path)||!path.EndsWith(".png",StringComparison.OrdinalIgnoreCase)||
            path.Length<4||path[1]!=':'||path.AsSpan(2).Contains(':'))return null;
        WallpaperLibrary.RequireLocal(path);
        using var file=File.OpenRead(path);
        if(file.Length is <33 or >2*1024*1024)return null;
        Span<byte> header=stackalloc byte[24];file.ReadExactly(header);
        if(!header[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})||!header[12..16].SequenceEqual("IHDR"u8)||
            BinaryPrimitives.ReadUInt32BigEndian(header[8..])!=13)return null;
        int w=BinaryPrimitives.ReadInt32BigEndian(header[16..]),h=BinaryPrimitives.ReadInt32BigEndian(header[20..]);
        if(w is <1 or >1024||h is <1 or >1024)return null;
        file.Position=0;var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;
        b.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
        if(w>=h)b.DecodePixelWidth=Math.Min(w,32);else b.DecodePixelHeight=Math.Min(h,32);
        b.StreamSource=file;b.EndInit();b.Freeze();return b;
    }
}
