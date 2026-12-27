using Nexora.Connect;

// Real NTFS owned directory fixture, only explicitly selected by the hosted job.
// No arbitrary user directory, no personal file reads, and no global cleanup.
internal static class PublicationChecks
{
    internal static void BoundaryFilters(Action<bool,string> check)
    {
        check(typeof(InvalidDataException).BaseType==typeof(SystemException)&&
            !typeof(IOException).IsAssignableFrom(typeof(InvalidDataException))&&
            OwnedPublication.IsExpectedBoundaryFailure(new InvalidDataException()),
            "publication validation failure reaches explicit fail-closed boundary");
        check(OwnedPublication.IsExpectedBoundaryFailure(new IOException())&&
            OwnedPublication.IsExpectedBoundaryFailure(new UnauthorizedAccessException())&&
            !OwnedPublication.IsExpectedBoundaryFailure(new NullReferenceException()),
            "publication boundary does not swallow unrelated runtime errors");
    }
    internal static void Run()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("NEXORA_CONNECT_PUBLISH_HOSTED")!="1")
            throw new InvalidOperationException("Explicit hosted publication fixture required.");
        string runner=Path.GetFullPath(Environment.GetEnvironmentVariable("RUNNER_TEMP")!);
        void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("Owned publication QA: "+name);Console.WriteLine("PASS "+name);}
        string New(out string parent)
        {
            parent=Path.Combine(runner,"nexora-connect-receipt-"+Guid.NewGuid().ToString("N"));
            string dir=Path.Combine(parent,"receipt");Directory.CreateDirectory(dir);return dir;
        }
        byte[] fixture=SyntheticTransferLab.ForTestOnly();
        string dir=New(out string parent);
        var target=OwnedPublication.Enroll(dir,runner,TimeProvider.System);
        Check(target.Publish([1,2],()=>true)==OwnedPublication.Result.Denied&&!Directory.EnumerateFileSystemEntries(dir).Any(),
            "private publisher refuses nonfixture bytes");
        int calls=0;
        var canceled=target.Publish(fixture,()=>++calls<3);
        if(calls<3)Console.WriteLine("NEXORA_PUBLICATION_HANDLE_NOT_RUN=stage_create_or_verify_unavailable");
        Check(calls==3&&canceled==OwnedPublication.Result.Failed&&!Directory.EnumerateFileSystemEntries(dir).Any(),
            "abort after actual stage write deletes only the exact stage handle, no final file");
        Directory.Delete(dir);Directory.Delete(parent);

        // Fault injection at the final validation boundary, after real stage
        // write and verification: the scope's InvalidDataException must
        // fail cleanly and remove only that stage, not terminate the worker.
        dir=New(out parent);target=OwnedPublication.Enroll(dir,runner,TimeProvider.System);
        calls=0;
        var invalid=target.Publish(fixture,()=>{
            if(++calls==3)throw new InvalidDataException("Owned validation fault");
            return true;
        });
        Check(calls==3&&invalid==OwnedPublication.Result.Failed&&!Directory.EnumerateFileSystemEntries(dir).Any(),
            "validation exception after real stage produces failed result with exact cleanup");
        Directory.Delete(dir);Directory.Delete(parent);

        // Prove the positive operation on the exact native API before testing
        // collisions: exclusive owner stage, same-handle rename, readback and
        // one final entry. This would fail if rename always returned an error.
        dir=New(out parent);target=OwnedPublication.Enroll(dir,runner,TimeProvider.System);
        string positiveFinal=Path.Combine(dir,SyntheticTransferLab.Name);
        var published=target.Publish(fixture,()=>true);
        Console.WriteLine(target.LastDiagnostic.Line);
        Check(published==OwnedPublication.Result.Published&&
            target.LastDiagnostic is {Phase:OwnedPublication.Phase.Complete,NtStatus:0,IoStatus:0,Win32Code:0}&&
            Directory.EnumerateFileSystemEntries(dir).SequenceEqual([positiveFinal],StringComparer.OrdinalIgnoreCase)&&
            File.ReadAllBytes(positiveFinal).SequenceEqual(fixture),"actual positive same-directory source-handle rename and exact readback");
        Console.WriteLine("NEXORA_PUBLICATION_POSITIVE=PASS");
        File.Delete(positiveFinal);Directory.Delete(dir);Directory.Delete(parent);

        // Inject a preexisting final basename *after* initial emptiness checks
        // and after the complete stage has been verified, before handle rename.
        dir=New(out parent);target=OwnedPublication.Enroll(dir,runner,TimeProvider.System);
        string final=Path.Combine(dir,SyntheticTransferLab.Name);
        byte[] sentinel="owned unrelated sentinel"u8.ToArray();
        calls=0;bool inserted=false;
        var collision=target.Publish(fixture,()=>{
            if(++calls==3)
            {
                try{using var f=new FileStream(final,FileMode.CreateNew,FileAccess.Write,FileShare.None);f.Write(sentinel);f.Flush(true);inserted=true;}
                catch(IOException){return false;}
                catch(UnauthorizedAccessException){return false;}
            }
            return true;
        });
        Console.WriteLine(target.LastDiagnostic.Line);
        Check(calls==3&&collision==OwnedPublication.Result.Failed,"publication denied at final commit");
        if(inserted)
        {
            // Reject false PASS when the operation fails for an unrelated
            // reason (sharing/access/invalid parameter/etc.). This is the
            // documented STATUS_OBJECT_NAME_COLLISION, not any refusal.
            Check(target.LastDiagnostic is {Phase:OwnedPublication.Phase.Rename,NtStatus:unchecked((int)0xC0000035),CleanupWin32Code:null}&&
                File.ReadAllBytes(final).SequenceEqual(sentinel)&&Directory.EnumerateFileSystemEntries(dir).SequenceEqual([final],StringComparer.OrdinalIgnoreCase),
                "actual atomic target collision refused with STATUS_OBJECT_NAME_COLLISION; unrelated sentinel untouched and stage removed");
            File.Delete(final); // exact test-owned sentinel only
            Console.WriteLine("NEXORA_PUBLICATION_COLLISION=PASS");
        }
        else
        {
            Check(!Directory.EnumerateFileSystemEntries(dir).Any(),"exclusive pin prevented injected collision without stage residual");
            Console.WriteLine("NEXORA_PUBLICATION_COLLISION_NOT_RUN=pin_blocked_fixture_injection");
        }
        Directory.Delete(dir);Directory.Delete(parent);
        Console.WriteLine("NEXORA_PUBLICATION_HANDLE_FIXTURE=PASS;cancel_after_real_stage=true;physical=NOT_RUN");
    }
}
