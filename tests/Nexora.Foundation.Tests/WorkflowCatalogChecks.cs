using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nexora.Core;

internal static class WorkflowCatalogChecks
{
    internal static readonly (string Name,Action<string> Run)[] All=[
        ("Durable workflows save reopen replace remove without consent or legacy profile/schema writes",Lifecycle),
        ("Durable workflows reject normalized duplicate, stale ABA, cross-profile and concurrent CAS",Conflicts),
        ("Durable workflows fail closed on hostile or oversized schema/data",InvalidDocuments),
        ("Durable workflows deny occupied, locked, linked and substituted file identity",FileIdentity),
        ("Durable workflows preserve guarded old/new bytes on uncertain publication and restart",Recovery)
    ];
    private static readonly string[] Artifacts=[WorkflowCatalog.PendingName,WorkflowCatalog.BackupName,WorkflowCatalog.RecoveryName];
    private static void Check(bool ok,string detail){if(!ok)throw new InvalidOperationException(detail);}
    private static LocalWorkflow Make(string name,params WorkflowStep[] steps)=>LocalWorkflow.Create(name,WorkflowPower.Any,steps.Length>0?steps:[WorkflowStep.Overview])!;
    private static string PathFor(string dir)=>Path.Combine(dir,WorkflowCatalog.FileName);
    private static WorkflowCatalogSnapshot Read(WorkflowCatalog catalog)=>catalog.Inspect().Snapshot??throw new InvalidOperationException("Catalog not available.");
    private static WorkflowCatalogSnapshot Saved(CatalogStoreResult<WorkflowCatalogSnapshot> result)=>result is {Outcome:CatalogOutcome.Saved,Snapshot:{ } snap}?snap:throw new InvalidOperationException("Save failed: "+result.Outcome);
    private static bool NoArtifacts(string dir)=>Artifacts.All(name=>!File.Exists(Path.Combine(dir,name)));
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));

    private static void Lifecycle(string dir)
    {
        var profile=new SettingsStore(dir);profile.Save(new Preferences{Theme="Light",Accent="#001122"});
        var appearance=new AppearanceSequenceCatalog(profile);
        var appearanceSave=appearance.SaveNew(appearance.Load()!,AppearanceSequence.Create("Existing",[AppearanceStep.Parse("theme","Dark")])!);
        Check(appearanceSave.Outcome==CatalogOutcome.Saved,"existing appearance fixture");
        byte[] settings=File.ReadAllBytes(profile.FilePath),legacy=File.ReadAllBytes(Path.Combine(dir,AppearanceSequenceCatalog.FileName));
        var catalog=new WorkflowCatalog(profile);
        var file=PathFor(dir);var empty=Read(catalog);
        Check(empty.Entries.Count==0&&empty.Revision==Guid.Empty&&!File.Exists(file),"read created data");
        var first=Make("  Мой\u00a0  УтрО ",WorkflowStep.Overview,WorkflowStep.Wait3,WorkflowStep.Notepad,WorkflowStep.PreviewNight);
        var a=Saved(catalog.Save(empty,first));
        catalog=new WorkflowCatalog(new SettingsStore(dir));
        var disk=Read(catalog);
        Check(disk.Revision==a.Revision&&disk.Revision!=Guid.Empty&&catalog.IsCurrent(a)&&
            disk.Match("мой утро")?.ExportText()==first.ExportText()&&disk.Match("мой утро!")==null&&disk.Match("мой\tутро")==null,"reopen and exact normalized phrase");
        byte[] bytes=File.ReadAllBytes(file);
        using var doc=JsonDocument.Parse(bytes);
        Check(doc.RootElement.EnumerateObject().Select(x=>x.Name).SequenceEqual(["schema","revision","entries"])&&
            doc.RootElement.GetProperty("entries")[0].EnumerateObject().Select(x=>x.Name).SequenceEqual(["schema","phrase","power","steps"]),"persistent consent or state");
        Check(catalog.Save(disk,first,disk.Entries[0]).Outcome==CatalogOutcome.Unchanged&&File.ReadAllBytes(file).SequenceEqual(bytes),"no-op write");
        var revised=Make("Вечер",WorkflowStep.Appearance);var b=Saved(catalog.Save(disk,revised,disk.Entries[0]));
        Check(b.Revision!=a.Revision&&b.Entries.Count==1&&b.Match("вечер")?.Steps.Single()==WorkflowStep.Appearance,"replace wrong entry");
        var c=Saved(catalog.Remove(b,b.Entries[0]));
        Check(c.Entries.Count==0&&File.Exists(file)&&c.Revision!=Guid.Empty&&NoArtifacts(dir),"empty loses durable revision");
        Check(File.ReadAllBytes(profile.FilePath).SequenceEqual(settings)&&File.ReadAllBytes(Path.Combine(dir,AppearanceSequenceCatalog.FileName)).SequenceEqual(legacy),"other profile altered");
        string absent=Path.Combine(dir,"absent","nested");
        var secondary=new WorkflowCatalog(new SettingsStore(absent));
        var snapshot=Read(secondary);Check(!Directory.Exists(absent)&&snapshot.Entries.Count==0,"read created profile");
        Check(Saved(secondary.Save(snapshot,Make("Test"))).Entries.Count==1,"explicit first save missing root");
    }

    private static void Conflicts(string dir)
    {
        var catalog=new WorkflowCatalog(new SettingsStore(dir));var empty=Read(catalog);
        var recipe=Make("Café");var a=Saved(catalog.Save(empty,recipe));
        byte[] original=File.ReadAllBytes(PathFor(dir));
        Check(catalog.Save(a,Make("CAFÉ")).Outcome==CatalogOutcome.DuplicateName&&catalog.Save(a,Make("Cafe\u0301")).Outcome==CatalogOutcome.DuplicateName&&
            File.ReadAllBytes(PathFor(dir)).SequenceEqual(original),"duplicate wrote data");
        var b=Saved(catalog.Save(a,Make("changed"),a.Entries[0]));var latest=Saved(catalog.Save(b,recipe,b.Entries[0]));
        Check(latest.Revision!=a.Revision&&!catalog.IsCurrent(a)&&catalog.Remove(a,a.Entries[0]).Outcome==CatalogOutcome.Conflict&&
            catalog.Save(empty,Make("stale")).Outcome==CatalogOutcome.Conflict&&catalog.Remove(latest,a.Entries[0]).Outcome==CatalogOutcome.Invalid,"stale/ABA permitted");
        var other=new WorkflowCatalog(new SettingsStore(Path.Combine(dir,"foreign")));
        Check(other.Save(latest,recipe).Outcome==CatalogOutcome.Conflict&&!Directory.Exists(Path.Combine(dir,"foreign")),"cross-profile write");
        using var go=new ManualResetEventSlim(false);
        var one=Task.Run(()=>{go.Wait();return catalog.Save(latest,Make("one"));});
        var two=Task.Run(()=>{go.Wait();return new WorkflowCatalog(new SettingsStore(dir)).Save(latest,Make("two"));});
        go.Set();Task.WaitAll(one,two);
        var outcomes=new[]{one.Result.Outcome,two.Result.Outcome};
        Check(outcomes.Count(x=>x==CatalogOutcome.Saved)==1&&outcomes.Count(x=>x is CatalogOutcome.Conflict or CatalogOutcome.Unavailable)==1,"concurrent CAS");
        var basis=Read(catalog);for(int i=basis.Entries.Count;i<WorkflowCatalog.MaximumEntries;i++)basis=Saved(catalog.Save(basis,Make("fixture "+i)));
        bytesUnchanged(basis);
        void bytesUnchanged(WorkflowCatalogSnapshot full)
        {
            byte[] raw=File.ReadAllBytes(PathFor(dir));
            Check(catalog.Save(full,Make("overflow")).Outcome==CatalogOutcome.Full&&File.ReadAllBytes(PathFor(dir)).SequenceEqual(raw)&&NoArtifacts(dir),"full catalog modified");
        }
    }

    private static void InvalidDocuments(string dir)
    {
        var catalog=new WorkflowCatalog(new SettingsStore(dir));var a=Saved(catalog.Save(Read(catalog),Make("test",WorkflowStep.Notepad,WorkflowStep.PreviewNight)));
        string file=PathFor(dir),valid=File.ReadAllText(file);using var doc=JsonDocument.Parse(valid);
        string row=doc.RootElement.GetProperty("entries")[0].GetRawText();
        string[] hostile=["","{","null","[]","{}",valid.Replace("\"schema\":1","\"schema\":9"),
            valid.Replace("\"schema\":1","\"schema\":1,\"schema\":1"),valid.Replace("\"schema\":1","\"schema\":1,\"consent\":true"),
            valid.Replace("\"Notepad\"","\"shell\""),valid.Replace("\"Notepad\"","6"),
            valid.Replace("\"Notepad\"","{\"action\":\"Notepad\",\"args\":\"bad\"}"),
            valid.Replace(row,row+","+row),valid.Replace(row,"null"),valid.Replace(row,string.Join(",",Enumerable.Repeat(row,9))),
            valid.Replace(a.Revision.ToString(),Guid.Empty.ToString()),new string(' ',WorkflowCatalog.MaximumBytes+1)];
        foreach(var bytes in hostile.Select(x=>Encoding.UTF8.GetBytes(x)).Append([0xff,0xff]))
        {
            File.WriteAllBytes(file,bytes);
            Check(catalog.Inspect().Outcome==CatalogOutcome.Unavailable&&!catalog.IsCurrent(a)&&catalog.Save(a,Make("No")).Outcome==CatalogOutcome.Unavailable&&
                catalog.Remove(a,a.Entries[0]).Outcome==CatalogOutcome.Unavailable&&File.ReadAllBytes(file).SequenceEqual(bytes)&&NoArtifacts(dir),"hostile data rewritten");
        }
    }

    private static void FileIdentity(string dir)
    {
        string file=PathFor(dir);var catalog=new WorkflowCatalog(new SettingsStore(dir));var empty=Read(catalog);
        Directory.CreateDirectory(file);Check(catalog.Inspect().Snapshot is null&&catalog.Save(empty,Make("blocked")).Outcome==CatalogOutcome.Unavailable,"directory leaf accepted");Directory.Delete(file);
        var basis=Saved(catalog.Save(empty,Make("locked")));
        byte[] bytes=File.ReadAllBytes(file);
        using(var lease=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            Check(catalog.Inspect().Snapshot is null&&!catalog.IsCurrent(basis)&&catalog.Remove(basis,basis.Entries[0]).Outcome==CatalogOutcome.Unavailable,"lock ignored");
        string sibling=Path.Combine(dir,"link.json");if(OperatingSystem.IsWindows())
        {
            Check(CleanupFixtureNative.CreateHardLinkW(sibling,file,IntPtr.Zero),"owned hardlink fixture");
            Check(catalog.Inspect().Snapshot is null&&catalog.Remove(basis,basis.Entries[0]).Outcome==CatalogOutcome.Unavailable&&File.ReadAllBytes(sibling).SequenceEqual(bytes),"hardlink read or modified");
            File.Delete(sibling);File.Move(file,sibling);File.WriteAllBytes(file,bytes);
            Check(!catalog.IsCurrent(basis)&&catalog.Remove(basis,basis.Entries[0]).Outcome==CatalogOutcome.Conflict,"same-byte NTFS replacement accepted");
            File.Delete(file);File.Move(sibling,file);
        }
        // Real symlink check when supported, never substitute a fake attribute.
        File.Move(file,sibling);bool linked=false;
        try{File.CreateSymbolicLink(file,sibling);linked=true;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException){Console.WriteLine("SKIP workflow file symlink: privilege/support");}
        if(linked)
        {
            Check(catalog.Inspect().Snapshot is null&&catalog.Save(empty,Make("redirect")).Outcome==CatalogOutcome.Unavailable,"redirected file accepted");File.Delete(file);
            string real=Path.Combine(dir,"real"),alias=Path.Combine(dir,"alias");Directory.CreateDirectory(real);
            try
            {
                Directory.CreateSymbolicLink(alias,real);var redirected=new WorkflowCatalog(new SettingsStore(alias));
                Check(redirected.Inspect().Snapshot is null&&!File.Exists(PathFor(real)),"redirected profile accepted");Directory.Delete(alias);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException){Console.WriteLine("SKIP workflow directory symlink: privilege/support");}
        }
        Check(File.ReadAllBytes(sibling).SequenceEqual(bytes)&&NoArtifacts(dir),"unowned target modified");
    }

    private static void Recovery(string dir)
    {
        foreach(string phase in new[]{"before","after","first-before","first-after"})
        {
            string own=Path.Combine(dir,phase);Directory.CreateDirectory(own);
            var profile=new SettingsStore(own);var normal=new WorkflowCatalog(profile);var basis=Read(normal);
            bool initial=phase.StartsWith("first",StringComparison.Ordinal);
            if(!initial)basis=Saved(normal.Save(basis,Make("before")));
            string file=PathFor(own);byte[]? old=initial?null:File.ReadAllBytes(file);byte[]? next=null;
            var faulty=new WorkflowCatalog(profile,(stage,destination,backup)=>
            {
                Check(stage==Path.Combine(own,WorkflowCatalog.PendingName)&&destination==file&&
                    backup==(initial?null:Path.Combine(own,WorkflowCatalog.BackupName)),"unexpected publication scope");
                next=File.ReadAllBytes(stage);
                if(phase.EndsWith("after",StringComparison.Ordinal))
                {if(backup is null)File.Move(stage,destination);else File.Replace(stage,destination,backup);}
                throw new IOException("Synthetic uncertain publication");
            });
            Check(faulty.Save(basis,Make("next")).Outcome==CatalogOutcome.RecoveryRequired&&next is not null,"uncertainty discarded");
            string recovery=Path.Combine(own,WorkflowCatalog.RecoveryName);byte[] marker=File.ReadAllBytes(recovery);
            using var guard=JsonDocument.Parse(marker);
            Check(guard.RootElement.GetProperty("beforeSha256").GetString()==(old is null?null:Hash(old))&&
                guard.RootElement.GetProperty("afterSha256").GetString()==Hash(next!)&&
                guard.RootElement.GetProperty("afterBytes").GetBytesFromBase64().SequenceEqual(next!)&&
                (old is null?guard.RootElement.GetProperty("beforeBytes").ValueKind==JsonValueKind.Null:guard.RootElement.GetProperty("beforeBytes").GetBytesFromBase64().SequenceEqual(old)),"recovery lost original/replacement bytes");
            var restart=new WorkflowCatalog(profile);
            Check(restart.Inspect().Outcome==CatalogOutcome.RecoveryRequired&&restart.Save(basis,Make("no retry")).Outcome==CatalogOutcome.RecoveryRequired&&
                File.ReadAllBytes(recovery).SequenceEqual(marker),"restart overwrote uncertain state");
            Check(!File.Exists(profile.FilePath),"unrelated settings initialized");
        }
        foreach(string name in Artifacts)
        {
            string own=Path.Combine(dir,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(own);
            string artifact=Path.Combine(own,name);File.WriteAllText(artifact,"stranded");
            var catalog=new WorkflowCatalog(new SettingsStore(own));
            Check(catalog.Inspect().Outcome==CatalogOutcome.RecoveryRequired&&!File.Exists(PathFor(own))&&File.ReadAllText(artifact)=="stranded","stranded artifact initialized absent catalog");
        }
    }
}
