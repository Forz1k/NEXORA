using Nexora.Core;

internal static class PriorityLeaseChecks
{
    internal static void Run(string root)
    {
        static void Check(bool yes,string message) { if (!yes) throw new Exception(message); }
        static void Refuses<T>(Action action) where T:Exception
        { try { action(); } catch (T) { return; } throw new Exception("Expected "+typeof(T).Name); }
        static PriorityTicket Prepare(PriorityLeaseLedger ledger,int pid,long born,string app)
        { using var lease=ledger.Acquire(pid,born,app); return lease.Ticket; }
        using (var commands=new StringReader("apply\r\nstop\n"))
        {
            Check(PriorityLeaseControl.ReadBoundedLine(commands)=="apply","CRLF command not supported");
            Check(PriorityLeaseControl.ReadBoundedLine(commands)=="stop","LF command not supported");
            Check(PriorityLeaseControl.ReadBoundedLine(commands) is null,"Control pipe EOF not recognized");
        }
        foreach (var invalid in new[]{"apply","apply\rbroken\n","\u0000apply\n","применить\n",new string('x',97)+"\n"})
        {
            using var refused=new StringReader(invalid);
            Check(PriorityLeaseControl.ReadBoundedLine(refused) is null,"Malformed control line accepted");
        }
        using (var bounded=new StringReader(new string('x',96)+"\n"))
            Check(PriorityLeaseControl.ReadBoundedLine(bounded)?.Length==96,"Exact control limit was not permitted");
        var independent=new PriorityRestoreEvidence();
        Check(independent.Sample(258,16384) && !independent.Sample(258,32) &&
            !independent.Sample(258,16384) && independent.Outcome==5,"Observed ABA authorized a restore");
        var unreadable=new PriorityRestoreEvidence();
        Check(!unreadable.Sample(258,0) && !unreadable.Sample(258,16384) && unreadable.Outcome==4,"Failed priority query authorized a restore");
        Check(!new PriorityRestoreEvidence().Sample(uint.MaxValue,16384),"Failed wait authorized a restore");
        Check(!new PriorityRestoreEvidence().Sample(0,16384),"Ended target authorized a restore");
        Check(PriorityLeaseLedger.ExpectedPublisher("msedge","Microsoft Corporation") &&
            PriorityLeaseLedger.ExpectedPublisher("chrome","Google LLC") &&
            !PriorityLeaseLedger.ExpectedPublisher("chrome","Microsoft Corporation") &&
            !PriorityLeaseLedger.ExpectedPublisher("firefox","Mozilla Corporation Test") &&
            !PriorityLeaseLedger.ExpectedPublisher("unknown","Microsoft Corporation"),
            "A different publisher or application was accepted");
        var profile=new GameProfile("One",Path.Combine(root,"engine.exe"),true,Path.Combine(root,"alternate.exe"));
        var store=new GameLibraryStore(Path.Combine(root,"two-exe"));
        var library=new GameLibraryData([profile],[]); store.Save(library);
        Check(store.Load() is {} loaded && loaded.Games.Single()==profile &&
            loaded.ContainsExecutable(profile.AlternateExecutable!.ToUpperInvariant()) &&
            !loaded.ContainsExecutable(Path.Combine(root,"unapproved.exe")),"Alternate identity was not persisted or overmatched");
        Refuses<InvalidDataException>(()=>store.Save(library.Put(new("Two",profile.AlternateExecutable!))));
        Refuses<InvalidDataException>(()=>store.Save(library.Put(profile with { AlternateExecutable=profile.Executable })));
        Check(store.Load()?.Games.Single()==profile,"Rejected profile change damaged prior data");
        store.Save(library.Put(profile with { AlternateExecutable=null }));
        Check(store.Load() is {} after && !after.ContainsExecutable(profile.AlternateExecutable!), "Removed alternate EXE remains armed");
        var dir=Path.Combine(root,"external-priority");
        var ledger=new PriorityLeaseLedger(dir);
        Check(ledger.Snapshot().Length==0 && !Directory.Exists(dir),"Read-only startup created a directory");
        Refuses<ArgumentException>(()=>Prepare(ledger,1,1,"not-allowed"));
        PriorityTicket a;
        using (var held=ledger.Acquire(120,1,"chrome"))
        {
            a=held.Ticket; int reads=0;
            new PriorityLeaseLedger(dir).Reconcile(a.Operation,_=>{ ++reads; return PriorityObservation.Original; });
            Check(reads==0 && ledger.Snapshot().Single().Phase==PriorityPhase.Intent,"Restart reconciled a still-owned intent");
        }
        Check(new PriorityLeaseLedger(dir).Snapshot().Single().Phase==PriorityPhase.Intent,"Unflushed pre-change intent");
        var b=Prepare(ledger,121,1,"brave"); var c=Prepare(ledger,122,1,"firefox"); var d=Prepare(ledger,123,1,"code");
        Refuses<InvalidOperationException>(()=>Prepare(ledger,124,1,"msedge"));
        ledger.Receipt(a.Operation,PriorityPhase.Active); ledger.Receipt(b.Operation,PriorityPhase.Active);
        ledger.Receipt(c.Operation,PriorityPhase.NotApplied);
        Refuses<InvalidOperationException>(()=>Prepare(ledger,120,1,"chrome"));
        // Killing both observers between apply and receipt: a matching current value cannot prove ownership.
        var restart=new PriorityLeaseLedger(dir); restart.Reconcile(a.Operation,_=>PriorityObservation.Requested);
        restart.Reconcile(b.Operation,_=>PriorityObservation.Independent); restart.Reconcile(d.Operation,_=>PriorityObservation.Unknown);
        Check(restart.Snapshot().Count(t=>t.Pending)==2,"Batch error leaked across independent targets");
        Check(restart.Snapshot().Single(t=>t.Operation==b.Operation).Phase==PriorityPhase.ExternalChange,"Independent edit forgotten");
        // PID reused by new target must not make the old ticket actionable.
        restart.Reconcile(a.Operation,_=>PriorityObservation.TargetGone);
        var replacement=Prepare(restart,120,2,"chrome"); restart.Receipt(a.Operation,PriorityPhase.Active);
        Check(!restart.Snapshot().Single(t=>t.Operation==a.Operation).Pending &&
            restart.Snapshot().Single(t=>t.Operation==replacement.Operation).Phase==PriorityPhase.Intent,"Stale receipt reopened old lease");
        restart.Reconcile(replacement.Operation,_=>PriorityObservation.Original);
        var concurrent = Prepare(restart,121,3,"brave");
        restart.Reconcile(concurrent.Operation, _ =>
        {
            // A writer completes a newer observed transition while the reconciliation callback is running.
            new PriorityLeaseLedger(dir).Receipt(concurrent.Operation,PriorityPhase.Active);
            return PriorityObservation.Original;
        });
        Check(restart.Snapshot().Single(t=>t.Operation==concurrent.Operation).Phase==PriorityPhase.Active,
            "An old observational snapshot overwrote a newer guard receipt");
        restart.Reconcile(concurrent.Operation,_=>PriorityObservation.Original);
        Check(restart.Snapshot().Single(t=>t.Operation==concurrent.Operation).Phase==PriorityPhase.OriginalObserved,
            "A fresh authoritative observation could not resolve the same pending action");
        for (int i=0;i<40;i++) { var t=Prepare(ledger,1000+i,i+5,"msedge"); ledger.Receipt(t.Operation,PriorityPhase.Restored); }
        Check(ledger.Snapshot().Length==25 && ledger.Snapshot().Single(t=>t.Pending).Operation==d.Operation,"History evicted pending intent");
        using (var locked=new FileStream(Path.Combine(dir,"priority-leases-v1.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            Refuses<IOException>(()=>Prepare(ledger,155,2,"code"));
        var f=Path.Combine(dir,"priority-leases-v1.json"); var bytes=File.ReadAllText(f);
        File.WriteAllText(f,bytes.Replace("\"Schema\":1","\"Schema\":2")); Refuses<InvalidDataException>(()=>Prepare(ledger,1,2,"code"));
        File.WriteAllText(f,bytes.Replace("\"RequestedClass\":16384","\"RequestedClass\":256"));
        Refuses<InvalidDataException>(()=>ledger.Snapshot()); Check(File.ReadAllText(f).Contains("256"),"Invalid file overwritten");
    }
}
