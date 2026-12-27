using Nexora.Core;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

internal static class DesktopGifWorkerChecks
{
    internal static readonly (string Name,Action<string> Run)[] All=
    [
        ("Independent GIF schema and exact unique managed content lease",Selection),
        ("Independent GIF actual time scales variable frame deadlines with FPS cap",Timeline)
    ];
    // Existing two-frame strict 1x1 fixture, no real user material or codec.
    private static readonly byte[] Fixture=[
        71,73,70,56,57,97,1,0,1,0,128,0,0,0,0,0,255,255,255,
        33,249,4,0,0,0,0,0,44,0,0,0,0,1,0,1,0,0,2,2,68,1,0,
        33,249,4,0,5,0,0,0,44,0,0,0,0,1,0,1,0,0,2,2,76,1,0,59];
    private static void Check(bool yes,string message){if(!yes)throw new InvalidOperationException(message);}
    private static bool Reject(Action action)
    {
        try{action();return false;}
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or OperationCanceledException or ArgumentException or NotSupportedException)
        {return true;}
    }

    private static void Selection(string root)
    {
        var config=new DesktopWallpaperSelectionStore(root);
        var library=new StudioLibrary(root);
        string source=Path.Combine(root,"synthetic.gif");File.WriteAllBytes(source,Fixture);
        string hash=Convert.ToHexString(SHA256.HashData(Fixture));
        string target=DesktopWallpaperSelection.TokenFor("synthetic display");
        var mp4=new DesktopWallpaperSelection(@"\\.\DISPLAY2",target,hash,true,30,Quality:WallpaperQuality.Ultra);
        string marker=Path.Combine(root,DesktopWallpaperSelectionStore.FileName);
        Check(config.Load() is null,"no implied default selection");
        config.Save(mp4);
        byte[] legacy=File.ReadAllBytes(marker);
        Check(!System.Text.Encoding.UTF8.GetString(legacy).Contains("SourceKind",StringComparison.Ordinal) &&
            JsonDocument.Parse(legacy).RootElement.GetProperty("Schema").GetInt32()==1&&config.Load()==mp4,"legacy schema1 MP4 unchanged");
        Check(File.ReadAllBytes(marker).SequenceEqual(legacy),"read does not migrate/write");
        var gif=mp4 with { SourceKind=DesktopWallpaperSource.Gif,Accelerated=false,Speed=1.5,Fps=24 };
        Check(Reject(()=>config.Save(gif with {Accelerated=true}))&&
              Reject(()=>config.Save(gif with {SourceKind=(DesktopWallpaperSource)99}))&&
              Reject(()=>config.Save(gif with {VideoHash="../outside"})),"unsupported kind/options/path denied");
        config.Save(gif);
        byte[] current=File.ReadAllBytes(marker);
        using(var json=JsonDocument.Parse(current))Check(json.RootElement.GetProperty("Schema").GetInt32()==2&&
            json.RootElement.GetProperty("Selection").GetProperty("SourceKind").GetInt32()==1&&config.Load()==gif,"explicit schema2 GIF");
        Check(File.ReadAllBytes(marker).SequenceEqual(current),"schema2 read remains read-only");
        File.WriteAllBytes(marker,System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(current).Replace("\"Schema\":2","\"Schema\":1")));
        Check(Reject(()=>_=config.Load()),"schema1 may not reinterpret GIF as video");
        File.WriteAllBytes(marker,System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(current).Replace("\"SourceKind\":1","\"SourceKind\":77")));
        Check(Reject(()=>_=config.Load()),"unknown kind fails closed");
        File.WriteAllBytes(marker,System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(current).Replace("\"Schema\":2","\"Schema\":3")));
        Check(Reject(()=>_=config.Load()),"future schema fails closed");
        config.Save(gif);
        void Open(DesktopWallpaperSelection selection,CancellationToken cancel=default)
        {var got=config.OpenImportedGifAsync(selection,cancel).GetAwaiter().GetResult();got.File.Dispose();}
        Check(Reject(()=>Open(gif))&&Reject(()=>Open(mp4))&&Reject(()=>config.OpenImportedAsync(gif,default).GetAwaiter().GetResult().Dispose()),"missing/other media route denied");
        Check(library.AddGif(source),"owned imported fixture");
        string path=library.FindImportedGif(hash);
        var result=config.OpenImportedGifAsync(gif,default).GetAwaiter().GetResult();
        using(result.File)
        {
            Check(result.File.Position==0&&result.File.Length==Fixture.Length&&result.Source.Bytes.SequenceEqual(Fixture)&&result.Source.FrameMilliseconds.SequenceEqual(new[]{34,50}),"same verified source bytes and variable delays");
            if(OperatingSystem.IsWindows())
                Check(Reject(()=>File.WriteAllBytes(path,[1,2]))&&Reject(()=>File.Move(path,path+".moved")),"actual held GIF denies writes and rename");
        }
        Check(Reject(()=>Open(gif,new CancellationToken(true))),"cancel before opening");
        string duplicate=Path.Combine(Path.GetDirectoryName(path)!,"gif-duplicate--"+hash+".gif");
        File.Copy(path,duplicate);try{Check(Reject(()=>Open(gif)),"duplicate SHA selection ambiguous");}finally{File.Delete(duplicate);}
        byte[] damaged=(byte[])Fixture.Clone();damaged[^1]^=1;File.WriteAllBytes(path,damaged);
        Check(Reject(()=>Open(gif)),"exact tamper rejected");File.WriteAllBytes(path,Fixture);
        if(OperatingSystem.IsWindows())
        {
            string link=Path.Combine(root,"synthetic-hardlink.gif");
            if(!CreateHardLinkW(link,path,IntPtr.Zero))throw new InvalidOperationException("Native hardlink fixture unavailable.");
            try
            {
                using var same=NativeRuntimePackagePin.PinPackageFile(path);
                Check(Reject(()=>_=WindowsCatalogFile.ReadIdentity(same,path)),"same handle hardlink identity denied");
                Check(Reject(()=>Open(gif)),"hardlink source rejected");
            }
            finally{File.Delete(link);}
            string saved=Path.Combine(root,"synthetic-reparse-target.gif");
            File.Move(path,saved);
            try
            {
                bool made=false;
                try{File.CreateSymbolicLink(path,saved);made=true;}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException)
                {Console.WriteLine("NEXORA_GIF_NATIVE_REPARSE=NOT_RUN_symbolic_link_unavailable");}
                if(made)
                {
                    try
                    {
                        Check(Reject(()=>NativeRuntimePackagePin.PinPackageFile(path).Dispose()),"exact handle reparse denied");
                        Check(Reject(()=>Open(gif)),"reparse source rejected");
                        Console.WriteLine("NEXORA_GIF_NATIVE_REPARSE=actual_same_handle_link_denied");
                    }
                    finally{File.Delete(path);}
                }
            }
            finally{File.Move(saved,path);}
            Console.WriteLine("NEXORA_GIF_NATIVE_IDENTITY=actual_windows_held_file_hardlink_denied");
        }
        else Console.WriteLine("NEXORA_GIF_NATIVE_IDENTITY=NOT_RUN_non_windows");
        // Valid structural header but geometry beyond Eco; no native decoder
        // ever receives this intentionally synthetic fixture.
        byte[] big=(byte[])Fixture.Clone();big[6]=0x40;big[7]=0x06;big[8]=0x84;big[9]=0x03; // 1600x900
        string oversized=Path.Combine(root,"big.gif");File.WriteAllBytes(oversized,big);
        Check(library.AddGif(oversized),"structural GIF for quality gate");
        var bigChoice=gif with{VideoHash=Convert.ToHexString(SHA256.HashData(big)),Quality=WallpaperQuality.Eco};
        Check(Reject(()=>Open(bigChoice)),"quality geometry refusal before native decode");
        Check(File.ReadAllBytes(source).SequenceEqual(Fixture),"original preserved");
        config.Save(mp4);Check(File.ReadAllBytes(marker).SequenceEqual(legacy),"MP4 saved after GIF exactly historical schema");
        config.Save(null);Check(config.Load() is null,"disable compatible");
    }

    private static void Timeline(string root)
    {
        var timeline=new GifTimeline([100,250]);
        Check(timeline.SamplePlayback(0,60,1)==(0,100,0L),"first natural deadline");
        Check(timeline.SamplePlayback(49,60,2)==(0,17,0L),"speed cap on near deadline");
        Check(timeline.SamplePlayback(50,60,2)==(1,125,0L),"double-speed variable frame");
        Check(timeline.SamplePlayback(175,60,2)==(0,50,1L),"double-speed loop");
        Check(timeline.SamplePlayback(199,15,.5)==(0,67,0L),"slow speed fps cap");
        Check(timeline.SamplePlayback(200,15,.5)==(1,500,0L),"slow speed variable frame");
        Check(Reject(()=>timeline.SamplePlayback(0,60,double.NaN))&&Reject(()=>timeline.SamplePlayback(0,60,9))&&Reject(()=>timeline.SamplePlayback(-1,60,1)),"invalid playback clock");
        var longRun=timeline.SamplePlayback(long.MaxValue,60,2);
        Check(longRun.Frame is 0 or 1&&longRun.WaitMilliseconds>=17&&longRun.Loops>0,"long active time bounded");
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CreateHardLinkW(string newName,string existingName,IntPtr security);
}
