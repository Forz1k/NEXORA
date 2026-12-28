using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Nexora.Core;

internal static class DesktopWidgetPositionChecks
{
    private const string Display = @"\\.\DISPLAY2";
    private static readonly string Token = new('A', 64);
    private static readonly string OtherToken = new('B', 64);
    private static readonly DesktopWidgetPlacement Clock = new("clock", Display, 10, 20);
    private static readonly DesktopWidgetPlacement LockedCopy = new("clock", Display, 90, 90, Locked: true, Slot: 1);
    private static readonly DesktopWidgetPlacement Cpu = new("cpu", Display, 40, 50, Panel: 2, Font: 1);
    private static readonly DesktopWidgetPlacement[] Board = [Clock, LockedCopy, Cpu];
    private static void Check(bool yes, string reason) { if (!yes) throw new InvalidOperationException(reason); }
    private static DesktopWidgetFileStamp Stamp(char c, ulong id) => new(new(c,64), new(1,id)); // pure synthetic codec facts only
    private static void Invalid(Action a)
    {
        try { a(); }
        catch (Exception e) when (e is InvalidDataException or JsonException) { return; }
        throw new InvalidOperationException("Malformed position document accepted.");
    }
    internal static readonly (string Name, Action<string> Run)[] All =
    [
        ("Desktop position-only policy preserves lock, scope, public cards and geometry without authority", _ => Policy()),
        ("Desktop position store refuses native writes off Windows x64; Windows exact identity and CAS flow", WindowsStore),
    ];
    private static void Policy()
    {
        var b = new DesktopWidgetPositionBase(Board.ToImmutableArray(), new(Stamp('A',1), Stamp('B',2), true));
        var doc = new DesktopWidgetPositionDocument(1, Guid.NewGuid(), 0, b.Stamp.Layout, b.Stamp.Marker!, true,
            [new("clock",0,Display,Token,42,75)]);
        var bytes = DesktopWidgetPositionPolicy.Encode(doc);
        var decoded = DesktopWidgetPositionPolicy.Decode(bytes);
        Check(decoded.Entries.SequenceEqual(doc.Entries) && decoded.Generation == doc.Generation, "exact codec");
        var snap = DesktopWidgetPositionPolicy.Project(decoded,b,Stamp('C',3))!;
        Check(snap is not null && snap.CanDrag("clock",0,Display,Token) && !snap.CanDrag("clock",1,Display,Token) &&
            !snap.CanDrag("clock",0,@"\\.\DISPLAY1",Token) && !snap.CanDrag("clock",0,Display,OtherToken), "explicit exact clock target");
        Check(snap!.EffectiveLayout.SequenceEqual(new[]{Clock with { X=42,Y=75 },LockedCopy,Cpu}), "position-only projection");
        foreach (var disable in new[]{doc with{Interactive=false},doc})
        {
            var source = disable.Interactive ? b with { Stamp=b.Stamp with { WorkerEnabled=false, Marker=null } } : b;
            var preserved = DesktopWidgetPositionPolicy.Project(disable, source, Stamp('D',4));
            Check(preserved is not null && !preserved.CanDrag("clock",0,Display,Token) && preserved.EffectiveLayout.SequenceEqual(snap.EffectiveLayout), "revoke/disabled must preserve coordinates");
        }
        Check(DesktopWidgetPositionPolicy.Project(doc,b with { Stamp=b.Stamp with { Layout=Stamp('A',7) } },Stamp('C',3)) is null,"same byte hash/new base identity rejected");
        Check(DesktopWidgetPositionPolicy.Project(doc,b with{Rows=[Clock with {Locked=true},LockedCopy,Cpu]},Stamp('C',3)) is null,"locked base is authoritative");
        Check(DesktopWidgetPositionPolicy.Project(doc,b with{Rows=[Clock with {Display=@"\\.\DISPLAY1"},LockedCopy,Cpu]},Stamp('C',3)) is null,"changed display rejected");
        foreach(var kind in new[]{"note","photo","tasks"})
            Check(DesktopWidgetPositionPolicy.Project(doc,b with{Rows=[Clock,new(kind,Display,5,5)]},Stamp('C',3)) is null,"private board rejected without payload access");
        foreach(var bad in new[]{doc with{Generation=Guid.Empty},doc with{Schema=99},doc with{Entries=[]},
            doc with{Entries=[doc.Entries[0] with{Kind="cpu"}]},doc with{Entries=[doc.Entries[0] with{X=-1}]},
            doc with{Entries=[doc.Entries[0] with{Y=101}]},doc with{Entries=[doc.Entries[0] with{Display="not a monitor"}]},
            doc with{Entries=[doc.Entries[0] with{TargetToken="wrong"}]},doc with{Entries=[doc.Entries[0],doc.Entries[0]]},
            doc with{Entries=[doc.Entries[0],doc.Entries[0] with{Slot=1,TargetToken=OtherToken}]},
            doc with{Base=Stamp('A',0)}}) Invalid(()=>DesktopWidgetPositionPolicy.Encode(bad));
        Invalid(()=>DesktopWidgetPositionPolicy.Decode([..bytes, (byte)' '])); // canonical document only
        Invalid(()=>DesktopWidgetPositionPolicy.Decode(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("\"Schema\":1","\"Schema\":1,\"Other\":0"))));
        Invalid(()=>DesktopWidgetPositionPolicy.Decode(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("\"Schema\":1","\"Schema\":1,\"Schema\":1"))));
        Invalid(()=>DesktopWidgetPositionPolicy.Decode(new byte[DesktopWidgetPositionPolicy.MaximumBytes+1]));
        Console.WriteLine("DESKTOP_POSITION_POLICY=PASS;clock_only;private_board_refused;exact_display_token;disabled_geometry_preserved;strict_codec");
    }
    private static byte[] Layout(DesktopWidgetPlacement[] rows)=>JsonSerializer.SerializeToUtf8Bytes(rows,DesktopWidgetLayout.Json);
    private static byte[] Marker(byte[] layout)=>Encoding.ASCII.GetBytes("NEXORA-WIDGETS-V19:"+DesktopWidgetPositionPolicy.Sha(layout));
    private static void Seed(string root,DesktopWidgetPlacement[] rows)
    {
        var bytes=Layout(rows);File.WriteAllBytes(Path.Combine(root,DesktopWidgetRollback.LayoutName),bytes);
        File.WriteAllBytes(Path.Combine(root,DesktopWidgetPositionStore.MarkerName),Marker(bytes));
    }
    private static DesktopWidgetPositionStore.WriterLease Lease(DesktopWidgetPositionStore store)=>store.TryAcquireWriter()??throw new InvalidOperationException("Expected exact owned fixture position lease.");
    private static readonly DesktopWidgetEditTarget[] ClockTarget=[new("clock",0,Display,Token)];
    private static DesktopWidgetPositionSnapshot Configure(DesktopWidgetPositionStore store)
    {
        using var lease=Lease(store);var view=store.Inspect(lease);
        return store.TryConfigure(lease,view.Base?.Stamp??throw new InvalidOperationException("base missing"),view.SidecarFile,ClockTarget)
            ??throw new InvalidOperationException("position opt-in failed");
    }
    private static void ReplaceExact(string path,byte[] bytes)
    { string temp=path+".owned-fixture";File.WriteAllBytes(temp,bytes);File.Move(temp,path,true); }
    private static void WindowsStore(string fixture)
    {
        string root=Directory.CreateDirectory(Path.Combine(fixture,"positions")).FullName;
        Seed(root,Board);
        string layout=Path.Combine(root,DesktopWidgetRollback.LayoutName), marker=Path.Combine(root,DesktopWidgetPositionStore.MarkerName), sidecar=Path.Combine(root,DesktopWidgetPositionStore.FileName);
        byte[] baseBytes=File.ReadAllBytes(layout),markerBytes=File.ReadAllBytes(marker);
        var store=new DesktopWidgetPositionStore(root);
        if(!OperatingSystem.IsWindows()||RuntimeInformation.ProcessArchitecture!=Architecture.X64)
        {
            Check(store.TryAcquireWriter() is null && store.Inspect().Status==DesktopWidgetPositionStatus.Unavailable && !File.Exists(sidecar),"unavailable identity never enables writes");
            if(!OperatingSystem.IsWindows())
            {
                Check(store.ProbeSupport()==DesktopWidgetPositionSupport.NotSupportedAbsent,"known unsupported local plain profile with absent leaf");
                File.WriteAllBytes(sidecar,"invalid synthetic"u8.ToArray());
                Check(store.ProbeSupport()==DesktopWidgetPositionSupport.Unavailable,"existing malformed sidecar never permits fallback");File.Delete(sidecar);
                string other=Path.Combine(fixture,"owned-alias-target");File.WriteAllBytes(other, "fixture"u8.ToArray());
                File.CreateSymbolicLink(sidecar,other);
                Check(store.ProbeSupport()==DesktopWidgetPositionSupport.Unavailable,"redirected sidecar never counts as absent");File.Delete(sidecar);
            }
            Console.WriteLine("DESKTOP_POSITION_NATIVE_STORE=NOT_RUN_NON_WINDOWS_X64;production_fail_closed=PASS");
            return;
        }
        Check(store.ProbeSupport()==DesktopWidgetPositionSupport.Supported,"exact hosted local NTFS support");
        // A preexisting standalone legacy marker must be inspectable even
        // without any saved base. It is not consent, but Studio needs its
        // exact receipt before creating a first bound layout.
        string markerOnlyRoot=Directory.CreateDirectory(Path.Combine(fixture,"positions-marker-only")).FullName;
        string markerOnly=Path.Combine(markerOnlyRoot,DesktopWidgetPositionStore.MarkerName);
        var markerOnlyStore=new DesktopWidgetPositionStore(markerOnlyRoot);
        using(var lease=Lease(markerOnlyStore))
        {
            var absent=markerOnlyStore.Inspect(lease);
            Check(absent.Status==DesktopWidgetPositionStatus.Missing&&absent.Base is null&&absent.MarkerFile is null,"verified empty first layout/marker receipt");
            File.WriteAllBytes(markerOnly,"disabled"u8.ToArray());
            var existing=markerOnlyStore.Inspect(lease);
            Check(existing.Status==DesktopWidgetPositionStatus.Missing&&existing.Base is null&&existing.MarkerFile is { } receipt&&
                receipt.Sha256==DesktopWidgetPositionPolicy.Sha("disabled"u8),"standalone legacy marker receipt without base");
            using(var pinned=WindowsCatalogFile.OpenOwnedRead(markerOnly))
                Check(WindowsCatalogFile.ReadIdentity(pinned,markerOnly,true)==existing.MarkerFile!.Identity,"standalone marker actual same-handle FileID");
            ReplaceExact(markerOnly,"disabled"u8.ToArray());
            var replacement=markerOnlyStore.Inspect(lease);
            Check(replacement.Base is null&&replacement.MarkerFile is not null&&replacement.MarkerFile!=existing.MarkerFile&&
                replacement.MarkerFile.Sha256==existing.MarkerFile!.Sha256,"same-byte standalone marker replacement detected");
        }
        Check(markerOnlyStore.Read() is null&&!File.Exists(Path.Combine(markerOnlyRoot,DesktopWidgetPositionStore.FileName)),"standalone marker cannot activate positions");

        Check(new DesktopWidgetPositionStore(Path.Combine(fixture,"not-created")).ProbeSupport()==DesktopWidgetPositionSupport.Unavailable,"missing root is not legacy authorization");
        Check(store.Inspect().Status==DesktopWidgetPositionStatus.Missing&&store.Read() is null&&!File.Exists(sidecar),"legacy no sidecar off");
        using(var lease=Lease(store))
        {
            var other=new DesktopWidgetPositionStore(root);
            Check(Task.Run(()=> {using var competitor=other.TryAcquireWriter();return competitor is null;}).GetAwaiter().GetResult(),"actual nonblocking cross-thread named writer contention");
            var normalizedAlias=new DesktopWidgetPositionStore(Path.Combine(root,"."));
            Check(Task.Run(()=> {using var competitor=normalizedAlias.TryAcquireWriter();return competitor is null;}).GetAwaiter().GetResult(),"same directory alias cannot obtain different writer lease");
            Check(other.Inspect(lease).Status==DesktopWidgetPositionStatus.Unavailable,"lease cannot be reused by wrong store");
            Check(store.Inspect(lease).Base?.Stamp.WorkerEnabled==true,"active original base only");
        }
        // Deliberately abandon a test-owned mutex from a terminating thread,
        // without creating an alternate store or modifying any profile file.
        WindowsCatalogFile.Identity identity;
        using(var pins=new WorkflowProfilePins(root,create:false))
        using(var directory=WindowsCatalogFile.PinWorkflowDirectory(root))
            identity=WindowsCatalogFile.ReadPinnedProfileDirectoryIdentity(directory,root);
        using(var abandoned=new Mutex(false,DesktopWidgetPositionStore.WriterMutexName(identity),
            new NamedWaitHandleOptions{CurrentUserOnly=true,CurrentSessionOnly=false}))
        {
            bool acquired=false;var dead=new Thread(()=>acquired=abandoned.WaitOne(0)){IsBackground=true};
            dead.Start();Check(dead.Join(TimeSpan.FromSeconds(5))&&acquired,"fixture named writer abandoned");
            Check(store.TryAcquireWriter() is null,"abandoned writer fails closed instead of writing");
            using var after=Lease(store);Check(store.Inspect(after).Status==DesktopWidgetPositionStatus.Missing,"subsequent explicit lease without implicit recovery");
        }
        var first=Configure(store);Check(first.Interactive&&first.AuthorityCurrent&&first.CanDrag("clock",0,Display,Token),"explicit configuration");
        Check(first.EffectiveLayout.SequenceEqual(Board)&&first.Stamp.Revision==0,"initial position exactly base");
        byte[] published=File.ReadAllBytes(sidecar);
        Check(store.TryMove(first.Stamp,"clock",1,Display,Token,50,51) is null && store.TryMove(first.Stamp,"cpu",0,Display,Token,50,51) is null &&
            store.TryMove(first.Stamp,"clock",0,@"\\.\DISPLAY1",Token,50,51) is null && store.TryMove(first.Stamp,"clock",0,Display,OtherToken,50,51) is null &&
            store.TryMove(first.Stamp,"clock",0,Display,Token,-1,51) is null && File.ReadAllBytes(sidecar).SequenceEqual(published),"ineligible moves inert");
        var moved=store.TryMove(first.Stamp,"clock",0,Display,Token,42,75)??throw new InvalidOperationException("move commit failed");
        Check(moved.Stamp.Generation==first.Stamp.Generation&&moved.Stamp.Revision==1&&moved.EffectiveLayout.SequenceEqual(new[]{Clock with{X=42,Y=75},LockedCopy,Cpu}),"atomic position-only update");
        Check(new DesktopWidgetPositionStore(root).Read()?.Stamp==moved.Stamp && File.ReadAllBytes(layout).SequenceEqual(baseBytes)&&File.ReadAllBytes(marker).SequenceEqual(markerBytes),"reopen and base/marker unchanged");
        Check(store.TryMove(first.Stamp,"clock",0,Display,Token,1,1) is null && store.TryMove(moved.Stamp,"clock",0,Display,Token,42,75)?.Stamp==moved.Stamp,"stale and no-op do not write");
        // Two independent cooperating writer instances compete from the same
        // exact revision. Actual threads rendezvous, only one may commit.
        var shared=moved.Stamp;
        using(var rendezvous=new Barrier(2))
        {
            Task<DesktopWidgetPositionSnapshot?> Attempt(int x)=>Task.Factory.StartNew(()=>
            {
                Check(rendezvous.SignalAndWait(TimeSpan.FromSeconds(5)), "writer rendezvous timed out");
                return new DesktopWidgetPositionStore(root).TryMove(shared,"clock",0,Display,Token,x,60);
            },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            var winners=Task.WhenAll(Attempt(31),Attempt(32)).GetAwaiter().GetResult().Where(x=>x is not null).ToArray();
            Check(winners.Length==1,"exact revision allowed two writers or neither");moved=winners[0]!;
            Check(moved.Stamp.Revision==2&&store.Read()?.Stamp==moved.Stamp && moved.EffectiveLayout[0].X is 31 or 32 && moved.EffectiveLayout[0].Y==60,"one exact durable winner");
        }
        // A separate owned read pin denies replacement of the prior target.
        // Failure may not claim success or truncate the effective geometry.
        var priorBytes=File.ReadAllBytes(sidecar);
        using(var denyReplace=new FileStream(sidecar,FileMode.Open,FileAccess.Read,FileShare.Read))
            Check(store.TryMove(moved.Stamp,"clock",0,Display,Token,99,99) is null,"locked position file reported saved");
        Check(File.ReadAllBytes(sidecar).SequenceEqual(priorBytes)&&store.Read()?.Stamp==moved.Stamp,"failed native rename left old geometry intact");
        ReplaceExact(marker,markerBytes); // same bytes, different underlying file identity
        var revoked=store.Read()!;
        Check(revoked is not null && !revoked.AuthorityCurrent&&!revoked.CanDrag("clock",0,Display,Token)&& revoked.EffectiveLayout.SequenceEqual(moved.EffectiveLayout),"same-byte marker ABA revokes authority, retains positions");
        Check(store.TryMove(moved.Stamp,"clock",0,Display,Token,20,20) is null,"old marker cannot authorize release");
        DesktopWidgetPositionSnapshot disabled;
        using(var lease=Lease(store))
        {
            disabled=store.TryDisable(lease,moved.Stamp)??throw new InvalidOperationException("disable failed");
            Check(!disabled.Interactive&&disabled.Stamp.Generation!=moved.Stamp.Generation&&disabled.EffectiveLayout.SequenceEqual(moved.EffectiveLayout),"disable generation preserves position");
            var state=store.Inspect(lease);
            Check(store.TryConfigure(lease,state.Base!.Stamp,state.SidecarFile,ClockTarget) is null,"cannot reenable by losing unmerged effective coordinates");
        }
        File.WriteAllBytes(marker,"disabled"u8.ToArray());
        Check(store.Read()?.EffectiveLayout.SequenceEqual(moved.EffectiveLayout)==true&&!store.Read()!.CanDrag("clock",0,Display,Token),"marker disabled still restores geometry but never edit");
        // Simulate Studio's explicit merge/lock and ordinary exact marker save.
        using(var lease=Lease(store))
        {
            var merged=disabled.EffectiveLayout.Select(p=>p.Kind=="clock"&&p.Slot==0?p with{Locked=true}:p).ToArray();
            ReplaceExact(layout,Layout(merged));ReplaceExact(marker,Marker(Layout(merged)));
            var state=store.Inspect(lease);Check(state.Status==DesktopWidgetPositionStatus.Stale&&state.Base!.Rows.SequenceEqual(merged)&&store.TryConfigure(lease,state.Base.Stamp,state.SidecarFile,ClockTarget) is null,"merged locked base persists effective coordinates; old epoch cannot reenable");
        }
        Check(store.TryMove(disabled.Stamp,"clock",0,Display,Token,10,10) is null,"stale after lock");
        // Same bytes/new layout identity is stale; exact prior sidecar can be
        // replaced only by explicit opt-in after the new base/marker exist.
        ReplaceExact(layout,baseBytes);ReplaceExact(marker,markerBytes);
        Check(store.Inspect().Status==DesktopWidgetPositionStatus.Stale,"same bytes/new base identity stale");
        var again=Configure(store);Check(again.Stamp.Generation!=disabled.Stamp.Generation,"fresh Studio generation");
        var link=Path.Combine(root,"owned-position-hardlink");
        var linked=File.ReadAllBytes(sidecar);
        foreach(var file in new[]{sidecar,layout,marker})
        {
            Check(CleanupFixtureNative.CreateHardLinkW(link,file,IntPtr.Zero),"actual NTFS hardlink fixture");
            try { Check(store.Inspect().Status==DesktopWidgetPositionStatus.Unavailable&&store.TryMove(again.Stamp,"clock",0,Display,Token,20,20) is null&&File.ReadAllBytes(sidecar).SequenceEqual(linked),"hardlinked authority or sidecar refuses write"); }
            finally { File.Delete(link); }
        }
        string redirect=Path.Combine(root,"owned-position-target");File.Move(sidecar,redirect);bool linkedSymbol=false;
        try
        {
            try { File.CreateSymbolicLink(sidecar,redirect);linkedSymbol=true; }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { Console.WriteLine("DESKTOP_POSITION_REPARSE_FIXTURE=NOT_RUN_OS_REFUSED"); }
            if(linkedSymbol) Check(store.Inspect().Status==DesktopWidgetPositionStatus.Unavailable&&store.TryMove(again.Stamp,"clock",0,Display,Token,20,20) is null&&File.ReadAllBytes(redirect).SequenceEqual(linked),"redirected sidecar refuses write");
        }
        finally {if(linkedSymbol)File.Delete(sidecar);File.Move(redirect,sidecar);}
        // Bounded revision refuses overflow and even an explicitly invoked
        // configure path cannot silently replace a malformed existing sidecar.
        var saturated=DesktopWidgetPositionPolicy.Encode(DesktopWidgetPositionPolicy.Decode(File.ReadAllBytes(sidecar)) with {Revision=ulong.MaxValue});
        ReplaceExact(sidecar,saturated);var last=store.Read()!;
        Check(last.Stamp.Revision==ulong.MaxValue&&store.TryMove(last.Stamp,"clock",0,Display,Token,99,1) is null&&File.ReadAllBytes(sidecar).SequenceEqual(saturated),"revision overflow refuses write");
        var stableBase=store.Inspect().Base!.Stamp;
        ReplaceExact(sidecar,"invalid synthetic JSON"u8.ToArray());var malformed=File.ReadAllBytes(sidecar);
        using(var lease=Lease(store)) Check(store.Inspect(lease).Status==DesktopWidgetPositionStatus.Unavailable&&
            store.TryConfigure(lease,stableBase,last.Stamp.Sidecar,ClockTarget) is null&&File.ReadAllBytes(sidecar).SequenceEqual(malformed),"corrupt sidecar not overwritten");
        var profileAlias=Path.Combine(fixture,"owned-profile-alias");bool aliasCreated=false;
        try
        {
            try{Directory.CreateSymbolicLink(profileAlias,root);aliasCreated=true;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){Console.WriteLine("DESKTOP_POSITION_PROFILE_ALIAS=NOT_RUN_OS_REFUSED");}
            if(aliasCreated)
            {
                var aliasStore=new DesktopWidgetPositionStore(profileAlias);
                Check(aliasStore.TryAcquireWriter() is null&&aliasStore.Inspect().Status==DesktopWidgetPositionStatus.Unavailable&&aliasStore.ProbeSupport()==DesktopWidgetPositionSupport.Unavailable,"redirected profile alias refuses lease and fallback");
            }
        }
        finally{if(aliasCreated)Directory.Delete(profileAlias);}
        var privateRoot=Directory.CreateDirectory(Path.Combine(fixture,"positions-private-board")).FullName;
        Seed(privateRoot,[Clock,new("note",Display,4,5)]);var privateStore=new DesktopWidgetPositionStore(privateRoot);
        using(var lease=Lease(privateStore))
        {var v=privateStore.Inspect(lease);Check(privateStore.TryConfigure(lease,v.Base!.Stamp,v.SidecarFile,ClockTarget) is null&&!File.Exists(Path.Combine(privateRoot,DesktopWidgetPositionStore.FileName)),"no position edit on any private board");}
        Console.WriteLine("DESKTOP_POSITION_NATIVE_STORE=PASS;same_handle_NTFS;identity_scoped_lock_contention;standalone_marker_receipt;abandoned_lease_refused;one_concurrent_revision_winner;failed_rename_preserves_prior;position_only;marker_ABA;base_identity;disabled_geometry;locked_merge;hardlink_refusal;overflow_and_corrupt_refusal;private_board_refused");
    }
}
