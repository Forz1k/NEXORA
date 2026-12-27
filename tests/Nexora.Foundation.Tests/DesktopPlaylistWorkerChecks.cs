using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;
using Nexora.Core;

internal static class DesktopPlaylistWorkerChecks
{
    private static void Check(bool value,string name){if(!value)throw new InvalidOperationException(name);}
    private static bool Reject(Action test)
    {
        try{test();return false;}
        catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or OperationCanceledException or ArgumentException or NotSupportedException){return true;}
    }
    private static DesktopWallpaperPlaylist Snapshot(params DesktopWallpaperSelection[] entries)=>new(Guid.NewGuid().ToString("N"),Guid.NewGuid().ToString("N"),10,false,entries.ToImmutableArray());
    private static DesktopWallpaperSelection Choice(char hash,DesktopWallpaperSource source=DesktopWallpaperSource.Gif)=>new(@"\\.\DISPLAY2",
        DesktopWallpaperSelection.TokenFor("synthetic bound target"),new string(hash,64),false,30,SourceKind:source);
    internal static void Verify(string root,Func<byte[]> makeMp4)
    {
        var a=Choice('A');var b=Choice('B',DesktopWallpaperSource.Mp4);var c=Choice('C');
        var store=new DesktopWallpaperSelectionStore(root);string marker=Path.Combine(root,DesktopWallpaperSelectionStore.FileName);
        Check(store.LoadConfiguration() is {Selection:null,Playlist:null,Identity:""},"no implied rotation");
        store.Save(a);byte[] legacy=File.ReadAllBytes(marker);
        Check(store.Load()==a&&store.LoadConfiguration().Playlist is null,"schema2 still single");
        var saved=Snapshot(a,b,c);store.SavePlaylist(saved);byte[] exact=File.ReadAllBytes(marker);
        var opened=store.LoadConfiguration();
        Check(opened.Selection is null&&opened.Playlist is {} plan&&plan.Entries.SequenceEqual(saved.Entries)&&plan.ListId==saved.ListId&&
            plan.SnapshotId==saved.SnapshotId&&plan.Seconds==10&&!plan.Shuffle&&opened.Identity==Convert.ToHexString(SHA256.HashData(exact)),"immutable exact schema3");
        Check(Reject(()=>_=store.Load())&&File.ReadAllBytes(marker).SequenceEqual(exact),"legacy read refuses playlist without rewrite");
        using(var json=JsonDocument.Parse(exact))Check(json.RootElement.GetProperty("Schema").GetInt32()==3&&json.RootElement.GetProperty("Selection").ValueKind==JsonValueKind.Null&&
            json.RootElement.GetProperty("Playlist").GetProperty("Entries").GetArrayLength()==3,"explicit typed schema3");
        foreach(var invalid in new[]{saved with {Entries=[a]},saved with {Entries=[a,a]},saved with {Entries=[a,b with{Display=@"\\.\DISPLAY1"}]},
            saved with {Entries=[a,b with{TargetToken=new string('D',64)}]},saved with {Entries=[a,b with{SourceKind=(DesktopWallpaperSource)99}]},
            saved with {Entries=[a,b with{VideoHash="outside"}]},saved with {Entries=[a,null!]},saved with {Seconds=9},saved with {Seconds=86401},
            saved with {Entries=Enumerable.Range(0,17).Select(i=>a with{VideoHash=i.ToString("X64")}).ToImmutableArray()},saved with {SnapshotId="not-a-guid"}})
            Check(Reject(()=>store.SavePlaylist(invalid))&&File.ReadAllBytes(marker).SequenceEqual(exact),"invalid snapshot never replaces current");
        string body=System.Text.Encoding.UTF8.GetString(exact);
        foreach(string malformed in new[]{body.Replace("\"Schema\":3","\"Schema\":4"),body.Replace("\"Schema\":3","\"Schema\":2"),
            body.Replace("\"Schema\":3","\"Schema\":3,\"Schema\":3"),body.Replace("\"Shuffle\":false","\"Shuffle\":false,\"Path\":\"arbitrary\""),body.Replace("\"Shuffle\":false,",""),body.Replace("\"Selection\":null,",""),body+" ",
            body.Replace("\"Selection\":null","\"Selection\":"+JsonSerializer.Serialize(b))})
        {File.WriteAllText(marker,malformed);Check(Reject(()=>_=store.LoadConfiguration()),"unknown/malformed schema denied");}
        store.SavePlaylist(saved);Check(store.LoadConfiguration().Identity==opened.Identity,"same exact snapshot bytes only");
        store.SavePlaylist(saved with{SnapshotId=Guid.NewGuid().ToString("N")});Check(store.LoadConfiguration().Identity!=opened.Identity,"explicit replacement changes fence");
        store.Save(a);Check(File.ReadAllBytes(marker).SequenceEqual(legacy),"schema2 write exact unchanged");
        File.WriteAllText(marker,System.Text.Encoding.UTF8.GetString(legacy)[..^1]+",\"Playlist\":null}");
        Check(Reject(()=>_=store.LoadConfiguration()),"old schema does not admit new null member");
        store.Save(b);Check(store.Load()==b,"schema1 single selection replaces playlist");
        store.Save(null);Check(store.Load() is null&&store.LoadConfiguration().Playlist is null,"disable replaces rotation");
        // Actual same-handle strict imported MP4 identity: existing V19 read
        // remains separate, playlist verifies held plain single-link bytes.
        byte[] fixture=makeMp4();string original=Path.Combine(root,"synthetic.mp4");File.WriteAllBytes(original,fixture);
        var media=b with{VideoHash=Convert.ToHexString(SHA256.HashData(fixture))};
        new WallpaperProjects(root).ImportVideo(original,default);
        string path=store.ImportedVideoPath(media);
        using(var input=store.OpenImportedAsync(media,default,strictPlaylistIdentity:true).GetAwaiter().GetResult())
            Check(input.Position==0&&input.Length==fixture.Length,"strict playlist MP4 exact handle");
        if(OperatingSystem.IsWindows())
        {
            string link=Path.Combine(root,"owned-hardlink.mp4");
            Check(CreateHardLinkW(link,path,IntPtr.Zero),"native MP4 hardlink fixture");
            try{Check(Reject(()=>store.OpenImportedAsync(media,default,strictPlaylistIdentity:true).GetAwaiter().GetResult().Dispose()),"strict MP4 multi-link denial");}
            finally{File.Delete(link);}
            store.SavePlaylist(saved);string configLink=Path.Combine(root,"owned-config-hardlink.json");
            Check(CreateHardLinkW(configLink,marker,IntPtr.Zero),"config link fixture");
            try{Check(Reject(()=>_=store.LoadConfiguration()),"strict config multi-link denial");}finally{File.Delete(configLink);}
            Console.WriteLine("NEXORA_PLAYLIST_NATIVE_IDENTITY=actual_windows_mp4_and_config_hardlink_denied");
        }
        File.WriteAllBytes(path,[1,2,3]);Check(Reject(()=>store.OpenImportedAsync(media,default,strictPlaylistIdentity:true).GetAwaiter().GetResult().Dispose()),"tampered source rejected");
        Check(File.ReadAllBytes(original).SequenceEqual(fixture),"original source unchanged");
    }
    internal static void Timing()
    {
        var a=Choice('A');var b=Choice('B');var c=Choice('C');
        var run=new DesktopWallpaperRotation(Snapshot(a,b,c),new string('F',64));
        Check(run.SelectNext()&&run.Target==a,"ordered first");
        Check(run.MatchesTarget(a,a.TargetToken)&&!run.MatchesTarget(a,null)&&
            !run.MatchesTarget(a,DesktopWallpaperSelection.TokenFor("same geometry replacement"))&&
            !run.MatchesTarget(b,a.TargetToken),"replaced or unavailable display and stale selection denied before presentation");
        Check(!run.Observe(0,false,false,a)&&!run.Observe(50000,false,false,a),"no pre-first-frame elapsed");
        Check(!run.Observe(50000,false,true,a)&&!run.Observe(53000,false,true,a),"fresh clock start");
        run.ObserveHold(53000,true);Check(!run.Observe(90000,true,false,a),"hold does not consume interval");
        run.CrossHoldBoundary(91000);run.ObserveHold(92000,false);Check(!run.Observe(92000,false,false,a),"release without fresh frame parked");
        Check(!run.Observe(95000,false,true,a)&&!run.Observe(101999,false,true,a)&&run.Observe(102000,false,true,a),"exact remaining after resumed fresh frame");
        Check(run.SelectNext()&&run.Target==b,"second after single due");
        Check(!run.Observe(150000,false,true,a),"old frame cannot arm new target");
        run.Reject(b);Check(run.Rejected==1&&run.SelectNext()&&run.Target==c,"bad entry skipped once");
        Check(!run.Observe(150000,false,true,c)&&run.Observe(160000,false,true,c)&&run.SelectNext()&&run.Target==a,"ordered wrap skips rejected");
        run.Reject(a);Check(run.Rejected==2&&run.SelectNext()&&run.Target==c&&!run.CanRotate,"last source retained");
        Check(!run.Observe(160000,false,true,c)&&!run.Observe(300000,false,true,c),"no same-source endless reopen");
        run.Reject(c);Check(run.Exhausted&&run.Terminal&&!run.SelectNext(),"all rejected terminal");
        var shuffled=new DesktopWallpaperRotation(Snapshot(a,b,c) with{Shuffle=true},new string('F',64),new Random(5));
        Check(shuffled.SelectNext(),"shuffle first");var previous=shuffled.Target;
        for(int i=0;i<20;i++){Check(shuffled.SelectNext()&&shuffled.Target!=previous,"shuffle no immediate repeat");previous=shuffled.Target;}
        int before=shuffled.Boundary;shuffled.ObserveHold(10,true);shuffled.ObserveHold(11,false);
        Check(shuffled.Boundary==before+2,"complete hold round trip observed during an async transition");
        var recovery=new DesktopWallpaperRotation(Snapshot(a,b),new string('F',64));
        Check(recovery.SelectNext(),"recovery initial target");recovery.TopologyBlocked=true;
        Check(recovery.ScheduleRecovery(true) is null&&!recovery.Terminal,"held topology does not spend recovery budget");
        Check(recovery.ScheduleRecovery(false)==TimeSpan.FromMilliseconds(500),"initial bounded delay");
        recovery.ObserveHold(400,true);Check(recovery.ScheduleRecovery(true) is null,"interrupted delay remains parked");
        recovery.ObserveHold(10000,false);Check(recovery.ScheduleRecovery(false)==TimeSpan.FromSeconds(1),"release continues same finite recovery budget");
        foreach(int delay in new[]{2,4,8,15})Check(recovery.ScheduleRecovery(false)==TimeSpan.FromSeconds(delay),"bounded remaining recovery delay");
        Check(recovery.ScheduleRecovery(false) is null&&recovery.Terminal&&!recovery.SelectNext(),"exhaustion terminal until explicit new run");
        var recovered=new DesktopWallpaperRotation(Snapshot(a,b),new string('F',64));Check(recovered.SelectNext(),"fresh recovery run");
        recovered.TopologyBlocked=true;Check(recovered.ScheduleRecovery(false)==TimeSpan.FromMilliseconds(500),"first recovery");
        recovered.TopologyBlocked=false;Check(!recovered.Observe(1000,false,true,a),"actual fresh presentation renews budget");
        recovered.TopologyBlocked=true;Check(recovered.ScheduleRecovery(false)==TimeSpan.FromMilliseconds(500),"new genuine topology loss gets finite new window");
        Check(DesktopWallpaperRotation.MayReuseSingle(a,false,false,a)&&!DesktopWallpaperRotation.MayReuseSingle(a,false,false,b)&&
            !DesktopWallpaperRotation.MayReuseSingle(a,true,false,a)&&!DesktopWallpaperRotation.MayReuseSingle(a,false,true,a),
            "leaving a playlist must retire even its identical opening/current selection before single activation");
        var uncertain=new DesktopWallpaperRotation(Snapshot(a,b),new string('F',64));
        Check(uncertain.SelectNext()&&uncertain.RequireRetirement(true),"ordinary confirmed prior retirement admitted");
        Check(!uncertain.RequireRetirement(false)&&uncertain.Terminal&&!uncertain.RequireRetirement(true)&&!uncertain.SelectNext(),
            "unconfirmed old surface retirement is sticky terminal; no next or retry");
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CreateHardLinkW(string file,string existing,IntPtr reserved);
}
