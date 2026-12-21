using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Nexora.Core;

internal static class FixtureQa
{
    internal static readonly string[] Names = ["care","gaming","recovery","wallpaper","widgets","performance"];
    internal static int Run(string root, Contract.BuildIdentity source,string selected)
    {
        Console.WriteLine("Only new isolated fixtures in a sibling results folder will be used. No personal data, Explorer, games, priorities or system settings. Type RUN.");
        if(Console.ReadLine()!="RUN")return 2;
        var folder=Path.Join(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(root))!,"NEXORA-QA-V3-"+Guid.NewGuid().ToString("N"));
        if(File.Exists(folder)||Directory.Exists(folder))return 2;
        Directory.CreateDirectory(folder);
        var results=new List<object>();bool failed=false;
        using var cancel=new CancellationTokenSource();
        ConsoleCancelEventHandler handler=(_,e)=>{e.Cancel=true;cancel.Cancel();};
        Console.CancelKeyPress+=handler;
        try
        {
            foreach(var name in Names.Where(x=>selected=="fixtures" || x==selected))
            {
                if(cancel.IsCancellationRequested)break;
                var dir=Path.Join(folder,name);Directory.CreateDirectory(dir);
                string status="PASS", reason="fixture_verified";
                object? details=null;
                try {details=name switch
                {
                    "care"=>Care(dir,root,cancel.Token),"gaming"=>Gaming(dir,root),"recovery"=>Recovery(dir),
                    "wallpaper"=>Wallpaper(dir,root,cancel.Token),"widgets"=>Widgets(dir),"performance"=>Performance(cancel.Token),
                    _=>throw new NotSupportedException()
                };}
                catch(OperationCanceledException) when(cancel.IsCancellationRequested){status="CANCELLED";reason="user_cancelled";}
                catch(Exception ex) when(ex is IOException or InvalidOperationException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
                {status="FAIL";reason=ex.GetType().Name;failed=true;}
                results.Add(new {scenario=name,status,reason,details});
                Console.WriteLine(name+": "+status+" "+reason);
            }
        }
        finally
        {
            Console.CancelKeyPress-=handler;
            Contract.WriteAtomic(Path.Combine(folder,"fixtures.v3.json"),new {schema="nexora.isolated.productfixtures",
                schema_version=3,source,started_scenarios=results.Count,outcome=cancel.IsCancellationRequested?"CANCELLED":failed?"FAIL":"PASS",
                results,scope="disposable profile and current runner process only; no external game or Windows setting changes"});
            Console.WriteLine(folder);
        }
        return !failed&&!cancel.IsCancellationRequested?0:1;
    }
    static void Check(bool ok){if(!ok)throw new InvalidDataException("Fixture verification failed.");}
    static object Care(string dir,string root,CancellationToken cancel)
    {
        var src=Path.Join(root,Contract.Clips[0].Name);
        string stale=Mp4PreviewCache.Create(dir,src);long bytes=new FileInfo(stale).Length;
        File.SetLastWriteTimeUtc(stale,DateTime.UtcNow.AddDays(-12));
        string marker=Path.Join(Path.GetDirectoryName(stale)!,"leave-me.txt");
        using(var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){file.WriteByte(42);}
        var cleaner=new PreviewCleanup(dir);var plan=cleaner.Prepare(cancel);
        Check(plan.Count==1 && plan.LogicalBytes==bytes && plan.Files[0].Id==Path.GetFileName(stale));
        var disk=new DriveInfo(Path.GetPathRoot(stale)!);
        long before=disk.AvailableFreeSpace;
        var r=plan.Apply(cancel);
        long after=disk.AvailableFreeSpace;
        Check(r.Removed==1 && r.Skipped==0 && r.LogicalBytes==bytes && !File.Exists(stale) && File.ReadAllBytes(marker).SequenceEqual(new byte[]{42}) && cleaner.Prepare(cancel).Count==0);
        return new {r.Removed,r.Skipped,r.LogicalBytes,net_volume_free_change=after-before,scope="single generated NEXORA preview; concurrent volume activity can affect the free-space delta"};
    }
    static object Gaming(string dir,string root)
    {
        var store=new GameLibraryStore(dir);
        var candidate=new GameProfile("Synthetic profile", Path.Join(root,"dotnet.exe"), false);
        var saved=new GameLibraryData([],[]).Put(candidate);
        store.Save(saved);
        var reopened=new GameLibraryStore(dir).Load(); Check(reopened?.Games.Single()==candidate);
        store.Save(reopened!.Remove(candidate.Executable)); Check(new GameLibraryStore(dir).Load()!.Games.Length==0);
        return new {scope="game profile save/reopen/remove only",external_priorities_changed=false};
    }
    static object Recovery(string dir)
    {
        var store=new SettingsStore(dir);var original=new Preferences{Theme="Light"};store.Save(original);
        var mode=new ModeProfile{Name="Fixture",Theme="Dark",ReduceMotion=true};
        Check(ModeProfileTransaction.Apply(mode,original,store.SaveIfUnchanged,out var receipt)==ModeWriteStatus.Saved && receipt!=null);
        var reopened=new SettingsStore(dir);var applied=reopened.Load().Value;
        Check(ModeProfileTransaction.Undo(receipt!,applied,reopened.SaveIfUnchanged)==ModeWriteStatus.Saved && reopened.Load().Value==original);
        Check(ModeProfileTransaction.Apply(mode,original,reopened.SaveIfUnchanged,out receipt)==ModeWriteStatus.Saved);
        var independent=applied with {Accent="#112233"};reopened.Save(independent);
        Check(ModeProfileTransaction.Undo(receipt!,independent,reopened.SaveIfUnchanged)==ModeWriteStatus.Conflict && reopened.Load().Value==independent);
        return new {scope="application preferences restore with independent-write conflict; not OS priority or reboot recovery"};
    }
    static object Wallpaper(string dir,string root,CancellationToken cancel)
    {
        var lib=new WallpaperProjects(dir);
        var fixture=Path.Join(root,Contract.Clips[0].Name);lib.ImportVideo(fixture,cancel);
        var entry=lib.List().Single();Check(File.Exists(entry.Path) && new FileInfo(entry.Path).Length==new FileInfo(fixture).Length);
        lib.ImportVideo(fixture,cancel);Check(new WallpaperProjects(dir).List().Length==1);
        return new {scope="local video import and deduplication; no desktop mutation",imported_bytes=new FileInfo(entry.Path).Length};
    }
    static object Widgets(string dir)
    {
        var store=new WidgetBoardStore(dir);
        var tile=new WidgetTile(Guid.NewGuid(),"clock",0,0,3,2);
        store.Save(new(1,[tile]));Check(new WidgetBoardStore(dir).Load().Tiles.Single()==tile);
        var moved=tile with { Column=4,Row=2,Width=5,Height=3 };store.Save(new(1,[moved]));
        bool rejected=false;try {store.Save(new(1,[moved,moved with {Id=Guid.NewGuid()}]));}
        catch(InvalidDataException){rejected=true;}
        Check(rejected && store.Load().Tiles.Single()==moved);
        return new {scope="persistent grid layout, resize and overlap rejection; not visual placement behind Explorer"};
    }
    static object Performance(CancellationToken cancel)
    {
        using var p=Process.GetCurrentProcess();var cpu=p.TotalProcessorTime;long t=Stopwatch.GetTimestamp();
        if(cancel.WaitHandle.WaitOne(1200))cancel.ThrowIfCancellationRequested();
        p.Refresh();var elapsed=Stopwatch.GetElapsedTime(t);
        var usage=ProcessCpuRate.FromSamples(cpu,p.TotalProcessorTime,elapsed,Environment.ProcessorCount);
        Check(usage!=null && p.WorkingSet64>0);
        return new {scope="current idle QA process, not NEXORA or game FPS",seconds=elapsed.TotalSeconds,
            cpu_percent_logical_capacity=usage,working_set_bytes=p.WorkingSet64,private_bytes=p.PrivateMemorySize64};
    }
}
