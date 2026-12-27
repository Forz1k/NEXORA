using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Nexora.Core;

internal static class DesktopPairWorkerChecks
{
    private static void Check(bool value,string name){if(!value)throw new InvalidOperationException(name);}
    private static bool Reject(Action operation)
    {try{operation();return false;}catch(Exception ex)when(ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return true;}}
    private static DesktopWallpaperSelection Choice(int screen,char hash,DesktopWallpaperSource format=DesktopWallpaperSource.Gif)=>new(
        $@"\\.\DISPLAY{screen}",DesktopWallpaperSelection.TokenFor("synthetic monitor "+screen),new string(hash,64),false,30,
        SourceKind:format);
    internal static void Verify(string root)
    {
        var a=Choice(1,'A');var b=Choice(2,'B',DesktopWallpaperSource.Mp4);var c=Choice(2,'C');
        var pair=new DesktopWallpaperPair(Guid.NewGuid().ToString("N"),[a,b]);
        var config=new DesktopWallpaperSelectionStore(root);string path=Path.Combine(root,DesktopWallpaperSelectionStore.FileName);
        void SaveSnapshot(DesktopWallpaperPair target){config.Save(target.Entries[0]);config.SavePair(target,config.LoadConfiguration());}
        Check(pair.Valid&&new DesktopWallpaperPair(pair.SnapshotId,[a,c]).Valid,"one MP4+GIF or two GIFs");
        config.Save(a);byte[] v2=File.ReadAllBytes(path);
        config.Save(b);byte[] v1=File.ReadAllBytes(path);
        var list=new DesktopWallpaperPlaylist(Guid.NewGuid().ToString("N"),Guid.NewGuid().ToString("N"),30,false,[a,a with{VideoHash=new string('D',64)}]);
        config.SavePlaylist(list);byte[] v3=File.ReadAllBytes(path);
        config.Save(a);var stale=config.LoadConfiguration();config.Save(b);
        byte[] currentSingle=File.ReadAllBytes(path);
        Check(Reject(()=>config.SavePair(pair,stale))&&File.ReadAllBytes(path).SequenceEqual(currentSingle),"stale first cannot overwrite newer selection");
        config.Save(a);var firstExpected=config.LoadConfiguration();
        // Another cooperating writer in the same named OS lease prevents
        // every writer route, including initial V19 creation and playlist.
        using(var entered=new ManualResetEventSlim())
        using(var release=new ManualResetEventSlim())
        {
            var owner=Task.Run(()=>{
                using var mutex=new Mutex(false,DesktopWallpaperSelectionStore.WriterMutexName(root));
                if(!mutex.WaitOne(TimeSpan.FromSeconds(2)))throw new InvalidOperationException("Fixture lease unexpectedly busy.");
                try{entered.Set();if(!release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Fixture lease release.");}
                finally{mutex.ReleaseMutex();}
            });
            try
            {
                Check(entered.Wait(TimeSpan.FromSeconds(3)),"actual named write lease held by other thread");
                byte[] before=File.ReadAllBytes(path);
                Check(Reject(()=>config.Save(b))&&Reject(()=>config.SaveNew(b))&&Reject(()=>config.SavePlaylist(list))&&
                    Reject(()=>config.SavePair(pair,firstExpected))&&File.ReadAllBytes(path).SequenceEqual(before),"all cooperating writers share one busy lease");
            }
            finally{release.Set();owner.GetAwaiter().GetResult();}
        }
        config.SavePair(pair,firstExpected);byte[] v4=File.ReadAllBytes(path);
        var loaded=config.LoadConfiguration();string identity=Convert.ToHexString(SHA256.HashData(v4));
        Check(loaded.Selection is null&&loaded.Playlist is null&&loaded.Pair is {Valid:true}&&pair.Matches(loaded,identity)&&
            loaded.Pair.Entries.SequenceEqual(pair.Entries)&&loaded.Identity==identity,"strict exact immutable schema4");
        Check(Reject(()=>_=config.Load())&&File.ReadAllBytes(path).SequenceEqual(v4),"single legacy admission rejects pair");
        if(OperatingSystem.IsWindows())
        {
            string link=Path.Combine(root,"owned-pair-config-link.json");
            Check(CreateHardLinkW(link,path,IntPtr.Zero),"actual pair config hardlink fixture");
            try{Check(Reject(()=>_=config.LoadConfiguration()),"same-handle schema4 hardlink denial");}
            finally{File.Delete(link);}
            Console.WriteLine("NEXORA_PAIR_NATIVE_IDENTITY=actual_windows_pair_config_hardlink_denied");
        }

        Check(Reject(()=>config.SavePair(pair,config.LoadConfiguration()))&&File.ReadAllBytes(path).SequenceEqual(v4),"pair is not an implicit first selection");
        using(var json=JsonDocument.Parse(v4))Check(json.RootElement.GetProperty("Schema").GetInt32()==4&&
            json.RootElement.GetProperty("Selection").ValueKind==JsonValueKind.Null&&json.RootElement.GetProperty("Pair").GetProperty("Entries").GetArrayLength()==2,"typed fixed pair");
        foreach(var invalid in new[]{pair with{Entries=[a]},pair with{Entries=[a,b,c]},pair with{Entries=[a,a]},
            pair with{Entries=[a,b with{TargetToken=a.TargetToken}]},pair with{Entries=[a,b with{Display=a.Display}]},
            pair with{Entries=[a with{SourceKind=DesktopWallpaperSource.Mp4},b]},pair with{Entries=[a,b with{Fps=60}]},
            pair with{Entries=[a,null!]},pair with{SnapshotId="outside"}})
            Check(Reject(()=>config.SavePair(invalid,firstExpected))&&File.ReadAllBytes(path).SequenceEqual(v4),"invalid pair cannot overwrite current");
        string body=Encoding.UTF8.GetString(v4);
        foreach(var invalid in new[]{body.Replace("\"Schema\":4","\"Schema\":3"),body.Replace("\"Schema\":4","\"Schema\":5"),
            body.Replace("\"Schema\":4","\"Schema\":4,\"Schema\":4"),body.Replace("\"Selection\":null","\"Selection\":null,\"Playlist\":null"),body+" "})
        {File.WriteAllText(path,invalid);Check(Reject(()=>_=config.LoadConfiguration()),"noncanonical/unknown/mixed pair denied");}
        SaveSnapshot(pair);Check(pair.Matches(config.LoadConfiguration(),identity),"exact copy current");
        SaveSnapshot(pair with{SnapshotId=Guid.NewGuid().ToString("N")});Check(!pair.Matches(config.LoadConfiguration(),identity),"snapshot revision changes fence");
        Check(pair.MatchesTarget(a,a.TargetToken)&&!pair.MatchesTarget(a,b.TargetToken)&&!pair.MatchesTarget(a,null)&&
            !pair.MatchesTarget(a with{VideoHash=new string('F',64)},a.TargetToken),"no monitor/name reuse or stale candidate");
        config.Save(a);Check(File.ReadAllBytes(path).SequenceEqual(v2),"schema2 exact bytes unchanged");
        config.Save(b);Check(File.ReadAllBytes(path).SequenceEqual(v1),"schema1 exact bytes unchanged");
        config.SavePlaylist(list);Check(File.ReadAllBytes(path).SequenceEqual(v3),"schema3 exact bytes unchanged");
        foreach(byte[] old in new[]{v1,v2,v3})
        {File.WriteAllText(path,Encoding.UTF8.GetString(old)[..^1]+",\"Pair\":null}");Check(Reject(()=>_=config.LoadConfiguration()),"pair member even null forbidden in schemas1-3");}
        config.Save(null);Check(config.Load() is null&&config.LoadConfiguration().Pair is null,"explicit disable removes pair");
        var balanced=new GifPreviewSource([],1000,1000,Enumerable.Repeat(100,12).ToArray());
        var tooMuch=balanced with{FrameMilliseconds=Enumerable.Repeat(100,13).ToArray()};
        Check(DesktopWallpaperPair.AllowsGif(balanced)&&!DesktopWallpaperPair.AllowsGif(tooMuch)&&!DesktopWallpaperPair.AllowsGif(balanced with{Width=-1})&&
            2*DesktopWallpaperPair.GifBytesPerTarget==96_000_000,"aggregate logical GIF budget boundary");
        Check(DesktopWallpaperPair.AllowsVideo(new(1920,1080,10,30,30))&&
            !DesktopWallpaperPair.AllowsVideo(new(2560,1440,10,30,30))&&
            !DesktopWallpaperPair.AllowsVideo(new(1920,1080,10,60,60)),"paired MP4 cap independent of user Ultra");
    }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CreateHardLinkW(string file,string existing,IntPtr reserved);
    internal static void Recovery()
    {
        Check(!DesktopWallpaperPairRecovery.ShouldHold(false,false,true)&&DesktopWallpaperPairRecovery.ShouldHold(false,true,true)&&
            DesktopWallpaperPairRecovery.ShouldHold(true,false,false)&&!DesktopWallpaperPairRecovery.ShouldHold(false,true,false),
            "missing/replaced is topology, genuine available cover and global hold are independent");
        var one=new DesktopWallpaperPairRecovery();var two=new DesktopWallpaperPairRecovery();
        Check(one.TryBegin(0,false)&&two.TryBegin(0,false),"independent first activation");
        one.LostTopology();Check(!one.TryBegin(100,true)&&two.TryBegin(100,false),"held loss parks one target, not sibling");
        Check(!one.TryBegin(200,false)&&!one.TryBegin(699,false)&&one.TryBegin(700,false),"first bounded same-target retry");
        one.LostTopology();Check(!one.TryBegin(800,false)&&!one.TryBegin(5000,true)&&one.TryBegin(5000,false),"hold does not start decoder or reset retry");
        long now=5000;
        foreach(long wait in new[]{2000L,4000,8000,15000})
        {
            one.LostTopology();
            Check(!one.TryBegin(now,false)&&!one.TryBegin(now+wait-1,false)&&one.TryBegin(now+wait,false),"finite topology retry");
            now+=wait;
        }
        one.LostTopology();Check(!one.TryBegin(now,false)&&one.Terminal&&!one.TryBegin(now+50000,false),"finite exhaustion needs explicit reload");
        Check(two.TryBegin(now,false)&&!two.Terminal,"sibling budget unaffected");
        two.LostTopology();Check(!two.TryBegin(now,false)&&two.TryBegin(now+500,false),"second target own recovery");
        two.ConfirmedFrame();two.LostTopology();Check(!two.TryBegin(now+500,false)&&two.TryBegin(now+1000,false),"only verified frame renews window");
        two.Fail();two.ConfirmedFrame();Check(two.Terminal&&!two.TryBegin(now+5000,false),"sticky retirement/source failure terminal");
    }
}
