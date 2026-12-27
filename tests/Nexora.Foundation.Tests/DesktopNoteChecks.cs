using System.Text.Json;
using Nexora.Core;

internal static class DesktopNoteChecks
{
    internal static readonly (string Name,Action<string> Run)[] All = [
        ("Desktop note is one plain bounded snapshot for the exact layout; exchange contains no private text",Publication),
        ("Desktop note rejects malformed Unicode, controls, future fields, changed layout and occupied paths",Invalid),
        ("Desktop note generation, hidden, revoke, expiry and clock fences never revive old private text",Cadence),
        ("Desktop note real Windows source-handle create-new collision, hardlink and reparse denial",NativeIdentity)
    ];
    private static void Check(bool ok,string step) { if(!ok) throw new InvalidOperationException(step); }
    private static void Refuse(Action action)
    { try { action(); } catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) { return; }
      throw new InvalidOperationException("Unsafe snapshot operation succeeded."); }
    private const string Sample = "Список задач\nSynthetic α🙂";
    private static byte[] Setup(string dir)
    {
        DesktopWidgetPlacement[] rows=[new("note","QA",10,20,125,Panel:1,Font:2)];
        Check(DesktopWidgetLayout.IsValid(rows)&&DesktopWidgetLayout.CardSize("note")==new ValueTuple<int,int>(240,192)&&
            !DesktopWidgetLayout.IsValid([..rows,rows[0] with{Slot=1}])&&
            DesktopWidgetLayout.Import(DesktopWidgetLayout.Export(rows)).SequenceEqual(rows),"single note placement geometry and exchange");
        byte[] bytes=DesktopTaskProgressStore.LayoutBytes(rows);
        Check(!DesktopWidgetRollback.IsV19Readable(bytes)&&!System.Text.Encoding.UTF8.GetString(DesktopWidgetLayout.Export(rows)).Contains("Text",StringComparison.Ordinal),"layout has no note text or old compatibility claim");
        File.WriteAllBytes(Path.Combine(dir,DesktopWidgetRollback.LayoutName),bytes);
        return bytes;
    }
    private static void Publication(string dir)
    {
        var layout=Setup(dir);var store=new DesktopNoteStore(dir);string path=Path.Combine(dir,DesktopNoteStore.FileName);
        Check(store.ReadForLayout(layout).Status==DesktopNoteStatus.Hidden&&!File.Exists(path),"default hidden creates nothing");
        store.Publish(layout,Sample,10000,3000);
        Check(store.ReadForLayout(layout).Data?.Text==Sample&&!Directory.Exists(Path.Combine(dir,"widgets")),"plain selected text only; no board read");
        using var json=JsonDocument.Parse(File.ReadAllBytes(path));
        Check(json.RootElement.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(new[]{"IssuedTick","IssuedUnixMs","LayoutSha256","Schema","Text"}),"no unexpected fields");
        // Actual replacement and revoke; the source board never exists in this fixture.
        store.Publish(layout,"Replacement",11000,4000);Check(store.ReadForLayout(layout).Data?.Text=="Replacement","exact replacement");
        File.WriteAllBytes(Path.Combine(dir,DesktopWidgetRollback.LayoutName),"[]"u8.ToArray());
        Check(store.ReadForLayout(layout).Status==DesktopNoteStatus.Stale,"changed layout nobody else displayed");
        store.Revoke();File.WriteAllBytes(Path.Combine(dir,DesktopWidgetRollback.LayoutName),layout);
        Check(store.ReadForLayout(layout).Status==DesktopNoteStatus.Hidden&&File.ReadAllBytes(path).SequenceEqual("disabled"u8.ToArray())&&
            !Directory.EnumerateFiles(dir,".desktop-note-*.tmp").Any(),"text-free tombstone; exact old layout cannot revive");
    }
    private static void Invalid(string dir)
    {
        var layout=Setup(dir);var store=new DesktopNoteStore(dir);string path=Path.Combine(dir,DesktopNoteStore.FileName);
        store.Publish(layout,Sample,10000,3000);var before=File.ReadAllBytes(path);
        foreach(string value in new[]{"","  ",new string('a',121),"a\nb\nc\nd\ne","a\rb","a\0b","a\u202Eb","a\u2028b","a\uD800b"})
        {Check(!DesktopNoteStore.ValidText(value),"invalid plain note accepted");Refuse(()=>store.Publish(layout,value,10000,3000));}
        Check(DesktopNoteStore.ValidText(new string('a',120))&&DesktopNoteStore.ValidText("a\nb\nc\nd")&&DesktopNoteStore.ValidText(Sample),"valid bound rejected");
        Refuse(()=>store.Publish(layout,Sample,-1,3000));Refuse(()=>store.Publish(layout,Sample,10000,-1));
        Refuse(()=>store.Publish("[]"u8.ToArray(),Sample,10000,3000));
        byte[] originalLayout=layout.ToArray();File.WriteAllText(Path.Combine(dir,DesktopWidgetRollback.LayoutName),"[]");
        Refuse(()=>store.Publish(originalLayout,Sample,10000,3000));File.WriteAllBytes(Path.Combine(dir,DesktopWidgetRollback.LayoutName),layout);
        Check(File.ReadAllBytes(path).SequenceEqual(before),"rejected publication modified old snapshot");
        foreach(string malformed in new[]{"{}","[]","{",new string('x',2049),
            System.Text.Encoding.UTF8.GetString(before).Replace("\"Schema\":1","\"Schema\":1,\"Future\":true"),
            System.Text.Encoding.UTF8.GetString(before).Replace("\"Schema\":1","\"Schema\":1,\"Schema\":1")})
        {File.WriteAllText(path,malformed);Check(store.ReadForLayout(layout).Status==DesktopNoteStatus.Unavailable,"malformed data exposed");}
        File.Delete(path);Directory.CreateDirectory(path);
        Check(store.ReadForLayout(layout).Status==DesktopNoteStatus.Unavailable,"occupied path accepted");
        Refuse(()=>store.Publish(layout,Sample,10000,3000));Refuse(store.Revoke);
        Check(Directory.Exists(path)&&!Directory.EnumerateFiles(dir,".desktop-note-*.tmp").Any(),"occupied object overwritten or stage leaked");
    }
    private static void Cadence(string dir)
    {
        var layout=Setup(dir);var store=new DesktopNoteStore(dir);long t=1000,u=1_780_000_000_000;
        var p=new DesktopNotePoller(()=>store.ReadForLayout(layout),t);
        Check(p.Observe(u,t).Status==DesktopNoteStatus.Hidden&&p.Reads==1,"initial hidden");
        store.Publish(layout,Sample,u+1,t+1);
        for(int i=1;i<5000;i+=1000)Check(p.Observe(u+i,t+i).Data is null,"early read");
        Check(p.Observe(u+5000,t+5000).Data?.Text==Sample&&p.Reads==2,"bounded refresh new exact note");
        var fresh=new DesktopNotePoller(()=>store.ReadForLayout(layout),t+5000);
        Check(fresh.Observe(u+5000,t+5000).Data is null,"new renderer revived old text");
        p.Invalidate(t+5001);
        Check(p.Observe(u+5001,t+5001).Data is null,"hidden renderer revived old text");
        t+=5002;u+=5002;store.Publish(layout,Sample,u,t);p.RequestRead();
        Check(p.Observe(u,t).Data?.Text==Sample&&p.Remaining(u+299999,t+299999)==1,"fresh explicit text and deadline");
        Check(p.Observe(u+299999,t+299999).Data?.Text==Sample&&p.Observe(u+300000,t+300000).Data is null,"exact expiry");
        p.RequestRead();Check(p.Observe(u+299998,t+299998).Data is null,"clock regression revived expired text");
        t+=300001;u+=300001;store.Publish(layout,Sample,u,t);p.RequestRead();Check(p.Observe(u,t).Data?.Text==Sample,"fresh publication after expiry");
        store.Revoke();Check(p.Observe(u+5000,t+5000).Data is null,"revoked text retained");
        t+=5001;u+=5001;store.Publish(layout,Sample,u,t);p.RequestRead();Check(p.Observe(u,t).Data?.Text==Sample,"republish after revoke");
        Check(p.Observe(u+60000,t+1).Data is null,"wall jump exposed stale note");
        p.RequestRead();Check(p.Observe(u+2,t+2).Data is null,"clock correction revived old note");
    }
    private static void NativeIdentity(string dir)
    {
        var layout=Setup(dir);var store=new DesktopNoteStore(dir);string path=Path.Combine(dir,DesktopNoteStore.FileName);
        store.Publish(layout,Sample,10000,3000);byte[] bytes=File.ReadAllBytes(path);
        if(OperatingSystem.IsWindows())
        {
            string stage=Path.Combine(dir,".desktop-note-collision-fixture.tmp");
            using(var output=WindowsCatalogFile.CreateOwnedStage(stage))
            {
                var id=WindowsCatalogFile.ReadIdentity(output,stage);output.Write("owned fixture"u8);output.Flush(true);
                var result=WindowsCatalogFile.RenameNoteStage(output,DesktopNoteStore.FileName,replace:false);
                Check(result.Status==unchecked((int)0xC0000035)&&WindowsCatalogFile.ReadIdentity(output,stage)==id,$"actual native non-replace collision status {result.Status:X8}/{result.IoStatus:X8}");
                WindowsCatalogFile.MarkDelete(output);
            }
            Check(!File.Exists(stage)&&File.ReadAllBytes(path).SequenceEqual(bytes),"exact stage removed; collision target untouched");
            using(var targetPin=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                Refuse(()=>store.Publish(layout,"Must not replace held destination",10001,3001));
            Check(File.ReadAllBytes(path).SequenceEqual(bytes)&&!Directory.EnumerateFiles(dir,".desktop-note-*.tmp").Any(),"locked destination failure preserved old file and removed exact new stage");
            Console.WriteLine("NEXORA_NOTE_STAGE_CLEANUP=actual_windows_locked_destination");
            string hard=Path.Combine(dir,"owned-hardlink.json");Check(CleanupFixtureNative.CreateHardLinkW(hard,path,IntPtr.Zero),"create real snapshot hardlink fixture");
            Check(store.ReadForLayout(layout).Status==DesktopNoteStatus.Unavailable,"hardlink exposed text");Refuse(()=>store.Publish(layout,Sample,10000,3000));Refuse(store.Revoke);
            Check(File.ReadAllBytes(hard).SequenceEqual(bytes),"hardlink target changed");File.Delete(hard);
            string layoutHard=Path.Combine(dir,"owned-layout-hardlink.json"),layoutPath=Path.Combine(dir,DesktopWidgetRollback.LayoutName);
            Check(CleanupFixtureNative.CreateHardLinkW(layoutHard,layoutPath,IntPtr.Zero),"create real layout hardlink fixture");
            Refuse(()=>store.Publish(layout,Sample,10000,3000));Check(store.ReadForLayout(layout).Status==DesktopNoteStatus.Unavailable,"linked layout accepted");File.Delete(layoutHard);
            Console.WriteLine("NEXORA_NOTE_NATIVE_IDENTITY=actual_windows_collision_and_hardlink");
        }
        else Console.WriteLine("NEXORA_NOTE_NATIVE_IDENTITY=NOT_RUN_non_windows");
        string target=Path.Combine(dir,"owned-other.json");File.Move(path,target);
        bool linked=false;
        try{File.CreateSymbolicLink(path,target);linked=true;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {Console.WriteLine("NEXORA_NOTE_REPARSE=NOT_RUN_link_privilege_or_support");}
        if(linked)
        {
            Check(store.ReadForLayout(layout).Status==DesktopNoteStatus.Unavailable,"reparse snapshot exposed");Refuse(()=>store.Publish(layout,Sample,10000,3000));Refuse(store.Revoke);
            Check(File.ReadAllBytes(target).SequenceEqual(bytes),"reparse target changed");File.Delete(path);
            string actualLayout=Path.Combine(dir,DesktopWidgetRollback.LayoutName),otherLayout=Path.Combine(dir,"owned-other-layout.json");File.Move(actualLayout,otherLayout);
            File.CreateSymbolicLink(actualLayout,otherLayout);Refuse(()=>store.Publish(layout,Sample,10000,3000));
            Check(File.ReadAllBytes(otherLayout).SequenceEqual(layout),"reparse layout target changed");File.Delete(actualLayout);
            Console.WriteLine("NEXORA_NOTE_REPARSE=actual_link_denied");
        }
    }
}
