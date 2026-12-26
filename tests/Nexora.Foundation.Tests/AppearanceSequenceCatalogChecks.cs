using System.Text;
using System.Text.Json;
using Nexora.Core;

internal static class AppearanceSequenceCatalogChecks
{
    internal static readonly (string Name, Action<string> Run)[] All =
    [
        ("Named appearance catalog persists typed entries, stable IDs, rename and removal without applying", Lifecycle),
        ("Catalog denies duplicate names including Unicode normalization and respects the entry bound", NamesAndLimit),
        ("Catalog CAS rejects stale, ABA, cross-profile and concurrent writes without retry", Conflicts),
        ("Catalog preserves corrupt, future, partial, hostile and over-limit documents", InvalidDocuments),
        ("Catalog fails closed for occupied, locked and redirected app-owned paths", StoragePaths),
        ("Catalog retains exact old and new copies across uncertain replacement and restart without retry", RecoveryFailures),
        ("Any stranded catalog artifact blocks absent live initialization", StrandedArtifacts)
    ];

    private static void Lifecycle(string dir)
    {
        SettingsStore profile = new(dir);
        var baseline = new Preferences { Theme = "Light", Accent = "#123456", ReduceMotion = true };
        profile.Save(baseline);
        byte[] settings = File.ReadAllBytes(profile.FilePath);
        var c = new AppearanceSequenceCatalog(profile);
        string file = Path.Combine(dir, AppearanceSequenceCatalog.FileName);
        var empty = c.Load()!;
        Check(empty.Entries.Count == 0 && !File.Exists(file), "read created catalog");
        var first = Named("Утро");
        var a = c.SaveNew(empty, first);
        Check(a is { Outcome: CatalogOutcome.Saved, EntryId: not null }, "first save failed");
        Guid id = a.EntryId!.Value;
        var b = c.SaveNew(a.Snapshot!, Named("Вечер"));
        Check(b.Outcome == CatalogOutcome.Saved, "second save failed");
        c = new AppearanceSequenceCatalog(new SettingsStore(dir));
        var reloaded = c.Load()!;
        Check(reloaded.Entries.Count == 2 && reloaded.Entries[0].Id == id &&
            reloaded.Entries[0].Sequence.Export().SequenceEqual(first.Export()), "disk reload changed typed entry");
        var opened = c.Open(reloaded, id);
        Check(opened.Outcome == CatalogOutcome.Opened && opened.EntryId == id &&
            opened.Snapshot!.Entries[0].Sequence.Preview(baseline).After.Theme == "Dark", "load changed sequence");
        byte[] beforeRename = File.ReadAllBytes(file);
        var renamed = c.Rename(reloaded, id, "Утро 2");
        Check(renamed is { Outcome: CatalogOutcome.Saved, EntryId: not null } &&
            renamed.EntryId == id && renamed.Snapshot!.Entries[0].Sequence.Name == "Утро 2" &&
            renamed.Snapshot.Entries[0].Sequence.Steps.Select(s => (s.Kind,s.Value)).SequenceEqual(first.Steps.Select(s => (s.Kind,s.Value))) &&
            !File.ReadAllBytes(file).SequenceEqual(beforeRename), "rename lost identity or steps");
        var removed = c.Remove(renamed.Snapshot!, id);
        Check(removed.Outcome == CatalogOutcome.Saved && removed.Snapshot!.Entries.Count == 1 &&
            removed.Snapshot.Entries[0].Id == b.EntryId, "remove affected wrong record");
        var final = c.Remove(removed.Snapshot!, b.EntryId!.Value);
        Check(final.Outcome == CatalogOutcome.Saved && c.Load()!.Entries.Count == 0 && File.Exists(file),
            "empty catalog lost version identity");
        Check(File.ReadAllBytes(profile.FilePath).SequenceEqual(settings) && !File.Exists(profile.FilePath+".bak") &&
            NoArtifacts(dir), "appearance or staging changed");
        // Legacy standalone profile and sequence formats are untouched.
        string old = Path.Combine(dir, "legacy.json");
        var mode = ModePresetCatalog.Find("night")!;
        Check(ModeProfileFiles.ExportNew(old, mode) && ModeProfileFiles.Import(old) == mode, "legacy ModeProfile changed");
        string standalone = Path.Combine(dir, "legacy" + AppearanceSequenceFiles.Extension);
        Check(AppearanceSequenceFiles.ExportNew(standalone,first) &&
            AppearanceSequenceFiles.Import(standalone)!.Export().SequenceEqual(first.Export()), "legacy sequence changed");
    }

    private static void NamesAndLimit(string dir)
    {
        var c = new AppearanceSequenceCatalog(new SettingsStore(dir));
        string path = Path.Combine(dir, AppearanceSequenceCatalog.FileName);
        var a = c.SaveNew(c.Load()!, Named("Café"));
        Check(a.Outcome == CatalogOutcome.Saved, "first");
        byte[] before = File.ReadAllBytes(path);
        foreach (string duplicate in new[] { "CAFÉ", "Cafe\u0301" })
            Check(c.SaveNew(a.Snapshot!, Named(duplicate)).Outcome == CatalogOutcome.DuplicateName, "duplicate accepted");
        Check(c.Rename(a.Snapshot!, a.EntryId!.Value, " padded ").Outcome == CatalogOutcome.Invalid, "invalid rename");
        Check(c.Rename(a.Snapshot!, a.EntryId!.Value, "Café").Outcome == CatalogOutcome.Unchanged, "no-op rename");
        Check(c.Remove(a.Snapshot!, Guid.NewGuid()).Outcome == CatalogOutcome.Invalid, "unknown removal");
        Check(File.ReadAllBytes(path).SequenceEqual(before), "failed mutation wrote bytes");
        var current = a.Snapshot!;
        for (int i=1;i<AppearanceSequenceCatalog.MaximumEntries;i++)
        {
            var next = c.SaveNew(current, Named($"Fixture {i}"));
            Check(next.Outcome == CatalogOutcome.Saved, "entry before cap rejected");
            current = next.Snapshot!;
        }
        byte[] full = File.ReadAllBytes(path);
        Check(c.SaveNew(current,Named("Over cap")).Outcome == CatalogOutcome.Full &&
            c.Rename(current,a.EntryId!.Value,"fixture 1").Outcome == CatalogOutcome.DuplicateName &&
            File.ReadAllBytes(path).SequenceEqual(full), "full/collision altered valid catalog");
    }

    private static void Conflicts(string dir)
    {
        var c = new AppearanceSequenceCatalog(new SettingsStore(dir));
        string file = Path.Combine(dir, AppearanceSequenceCatalog.FileName);
        var empty = c.Load()!;
        var a = c.SaveNew(empty,Named("First"));
        var latest = c.Rename(a.Snapshot!,a.EntryId!.Value,"Renamed");
        latest = c.Rename(latest.Snapshot!,a.EntryId.Value,"First");
        byte[] bytes = File.ReadAllBytes(file);
        Check(a.Snapshot!.Stamp != latest.Snapshot!.Stamp, "revision ABA");
        Check(c.Open(a.Snapshot,a.EntryId.Value).Outcome == CatalogOutcome.Conflict &&
            c.Remove(a.Snapshot,a.EntryId.Value).Outcome == CatalogOutcome.Conflict &&
            c.Rename(a.Snapshot,a.EntryId.Value,"Stale").Outcome == CatalogOutcome.Conflict &&
            c.SaveNew(empty,Named("Stale")).Outcome == CatalogOutcome.Conflict &&
            File.ReadAllBytes(file).SequenceEqual(bytes), "stale catalog modified newer data");
        var other = new AppearanceSequenceCatalog(new SettingsStore(Path.Combine(dir,"other-profile")));
        Check(other.SaveNew(latest.Snapshot,Named("Foreign")).Outcome == CatalogOutcome.Conflict &&
            !Directory.Exists(Path.Combine(dir,"other-profile")), "foreign snapshot touched another profile");

        var basis = c.Load()!;
        using var start = new ManualResetEventSlim(false);
        var one=Task.Run(()=> { start.Wait(); return c.SaveNew(basis,Named("Concurrent 1")); });
        var two=Task.Run(()=> { start.Wait(); return new AppearanceSequenceCatalog(new SettingsStore(dir)).SaveNew(basis,Named("Concurrent 2")); });
        start.Set();
        Task.WaitAll(one,two);
        var outcomes = new[] {one.Result.Outcome,two.Result.Outcome};
        Check(outcomes.Count(o=>o==CatalogOutcome.Saved)==1 && outcomes.Count(o=>o is CatalogOutcome.Conflict or CatalogOutcome.Unavailable)==1 &&
            c.Load()!.Entries.Count==2 && NoArtifacts(dir), "same-snapshot competing writes");
    }

    private static void InvalidDocuments(string dir)
    {
        var c = new AppearanceSequenceCatalog(new SettingsStore(dir));
        string path = Path.Combine(dir, AppearanceSequenceCatalog.FileName);
        var a = c.SaveNew(c.Load()!,Named("Fixture"));
        var snapshot = a.Snapshot!;
        string valid = File.ReadAllText(path);
        using var document = JsonDocument.Parse(valid);
        string entry=document.RootElement.GetProperty("entries")[0].GetRawText();
        string revision=document.RootElement.GetProperty("revision").GetRawText();
        string Doc(string entries) => "{\"schema\":1,\"revision\":"+revision+",\"entries\":"+entries+"}";
        string[] invalid =
        [
            "", "{", "null", "[]", "{}", valid.Replace("\"schema\":1","\"schema\":2",StringComparison.Ordinal),
            valid.Replace("\"schema\":1","\"schema\":1,\"schema\":1",StringComparison.Ordinal),
            valid.Replace("\"schema\":1","\"schema\":1,\"autorun\":true",StringComparison.Ordinal),
            valid.Replace("\"kind\":\"theme\"","\"kind\":\"shell\"",StringComparison.Ordinal),
            valid.Replace("\"kind\":\"theme\"","\"kind\":\"theme\",\"kind\":\"theme\"",StringComparison.Ordinal),
            Doc("["+entry+","+entry+"]"), Doc("[null]"),
            Doc("["+entry+","+entry.Replace(a.EntryId!.Value.ToString(),Guid.NewGuid().ToString(),StringComparison.Ordinal)+"]"),
            Doc("["+string.Join(",",Enumerable.Repeat(entry,AppearanceSequenceCatalog.MaximumEntries+1))+"]"),
            valid.Replace(revision,"\"00000000-0000-0000-0000-000000000000\"",StringComparison.Ordinal),
            new string(' ',AppearanceSequenceCatalog.MaximumBytes+1)
        ];
        foreach (var bytes in invalid.Select(s=>Encoding.UTF8.GetBytes(s)).Append([0xff,0xff]))
        {
            File.WriteAllBytes(path,bytes);
            Check(c.Load() is null && c.SaveNew(snapshot,Named("Do not write")).Outcome==CatalogOutcome.Unavailable &&
                c.Rename(snapshot,a.EntryId!.Value,"Do not rename").Outcome==CatalogOutcome.Unavailable &&
                c.Remove(snapshot,a.EntryId.Value).Outcome==CatalogOutcome.Unavailable &&
                File.ReadAllBytes(path).SequenceEqual(bytes), "malformed catalog accepted or rewritten");
        }
        Check(NoArtifacts(dir), "invalid catalog staged a write");
    }

    private static void StoragePaths(string dir)
    {
        // No real user files: every target and link points within this own fixture.
        var c = new AppearanceSequenceCatalog(new SettingsStore(dir));
        string path = Path.Combine(dir, AppearanceSequenceCatalog.FileName);
        var empty = c.Load()!;
        Directory.CreateDirectory(path);
        Check(c.Load() is null && c.SaveNew(empty,Named("Blocked")).Outcome==CatalogOutcome.Unavailable &&
            Directory.Exists(path), "directory treated as empty file");
        Directory.Delete(path);
        var a=c.SaveNew(empty,Named("Locked"));
        byte[] bytes=File.ReadAllBytes(path);
        using (var locked=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            Check(c.Load() is null && c.Remove(a.Snapshot!,a.EntryId!.Value).Outcome==CatalogOutcome.Unavailable,"locked file overwritten");
        }
        Check(File.ReadAllBytes(path).SequenceEqual(bytes), "write under lock");
        if (OperatingSystem.IsWindows())
        {
            string sibling=Path.Combine(dir,"hard-link.json");
            Check(CleanupFixtureNative.CreateHardLinkW(sibling,path,IntPtr.Zero), "owned catalog hard link fixture");
            Check(c.Load() is null && c.Remove(a.Snapshot!,a.EntryId!.Value).Outcome==CatalogOutcome.Unavailable &&
                File.ReadAllBytes(sibling).SequenceEqual(bytes), "multi-link catalog accepted");
            File.Delete(sibling);
            Check(c.Load() is not null, "ordinary catalog after removing fixture link");
        }
        // Windows CI may not grant symlink creation. Run the real linked-path
        // counterexample where supported; never claim it when the OS denies it.
        string target=Path.Combine(dir,"other.json");
        File.Move(path,target);
        bool linked = false;
        try { File.CreateSymbolicLink(path,target); linked=true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        { Console.WriteLine("SKIP catalog symlink fixture: OS privilege or support unavailable"); }
        if (linked)
        {
            Check(c.Load() is null && c.SaveNew(empty,Named("Redirected")).Outcome==CatalogOutcome.Unavailable &&
                File.ReadAllBytes(target).SequenceEqual(bytes), "redirected catalog accepted");
            File.Delete(path);
            string real = Path.Combine(dir,"real"), alias=Path.Combine(dir,"alias");
            Directory.CreateDirectory(real);
            try
            {
                Directory.CreateSymbolicLink(alias,real);
                var redirected = new AppearanceSequenceCatalog(new SettingsStore(alias));
                Check(redirected.Load() is null && !File.Exists(Path.Combine(real,AppearanceSequenceCatalog.FileName)),
                    "linked profile directory accepted");
                Directory.Delete(alias);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            { Console.WriteLine("SKIP catalog directory-link fixture: OS privilege or support unavailable"); }
        }
        Check(File.ReadAllBytes(target).SequenceEqual(bytes), "unrelated target changed");
    }

    private static readonly string[] Artifacts = [AppearanceSequenceCatalog.PendingName,
        AppearanceSequenceCatalog.BackupName, AppearanceSequenceCatalog.RecoveryName];
    private static bool NoArtifacts(string dir) => Artifacts.All(name => !File.Exists(Path.Combine(dir,name))) &&
        !Directory.EnumerateFiles(dir,".nexora-sequences-*.tmp").Any();

    private static void RecoveryFailures(string dir)
    {
        foreach (string mode in new[] { "1176", "1177", "after-replace", "wrong-backup", "wrong-live", "missing-live", "first-save", "first-save-after-move" })
        {
            string own = Path.Combine(dir,mode);
            Directory.CreateDirectory(own);
            var profile = new SettingsStore(own);
            profile.Save(new Preferences {Theme="Light",Accent="#001122"});
            byte[] settings = File.ReadAllBytes(profile.FilePath);
            string path=Path.Combine(own,AppearanceSequenceCatalog.FileName);
            string stageName=Path.Combine(own,AppearanceSequenceCatalog.PendingName);
            string backupName=Path.Combine(own,AppearanceSequenceCatalog.BackupName);
            string guardName=Path.Combine(own,AppearanceSequenceCatalog.RecoveryName);
            var normal=new AppearanceSequenceCatalog(profile);
            var empty=normal.Load()!;
            var first=mode.StartsWith("first-save",StringComparison.Ordinal) ? null : normal.SaveNew(empty,Named("Before"));
            byte[]? old=first is null ? null : File.ReadAllBytes(path);
            int publishes=0; byte[]? next=null;
            // Deliberate, controlled fixture states documented by ReplaceFileW;
            // except the successful-then-throw branches this is NOT an OS fault injection.
            var faulty=new AppearanceSequenceCatalog(profile,(pending,destination,backup)=>
            {
                publishes++;
                Check(pending==stageName && destination==path && backup==(old is null?null:backupName)
                    && File.Exists(guardName), "recovery guard/paths not established before publication");
                next=File.ReadAllBytes(pending);
                if (mode=="1176") throw new IOException("Synthetic 1176",unchecked((int)0x80070498));
                if (mode=="1177")
                {
                    File.Move(destination,backup!);
                    throw new IOException("Synthetic 1177",unchecked((int)0x80070499));
                }
                if (mode=="missing-live") { File.Move(destination,backup!); return; }
                if (mode=="first-save") throw new IOException("Synthetic interrupted first move");
                if (mode=="first-save-after-move")
                {
                    File.Move(pending,destination);
                    throw new IOException("Synthetic receipt lost after first move");
                }
                File.Replace(pending,destination,backup);
                if (mode=="after-replace") throw new IOException("Synthetic uncertain receipt following successful replacement");
                if (mode=="wrong-backup") File.WriteAllBytes(backup!,[9,8,7]);
                if (mode=="wrong-live") File.WriteAllBytes(destination,[4,5,6]);
            });
            var expected=first?.Snapshot??empty;
            var failure=faulty.SaveNew(expected,Named("After"));
            Check(failure.Outcome==CatalogOutcome.RecoveryRequired && failure.Snapshot is null && publishes==1 && next is not null,
                "uncertain publication claimed success or retried: "+mode);
            using (var guard=JsonDocument.Parse(File.ReadAllBytes(guardName)))
            {
                var payload=guard.RootElement;
                Check(payload.GetProperty("schema").GetInt32()==1 &&
                    payload.GetProperty("afterBytes").GetBytesFromBase64().SequenceEqual(next!) &&
                    payload.GetProperty("afterSha256").GetString()==Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(next!)),
                    "recovery marker lost exact new bytes: "+mode);
                Check(old is null ? payload.GetProperty("beforeBytes").ValueKind==JsonValueKind.Null :
                    payload.GetProperty("beforeBytes").GetBytesFromBase64().SequenceEqual(old) &&
                    payload.GetProperty("beforeSha256").GetString()==Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(old)),
                    "recovery marker lost exact prior bytes: "+mode);
            }
            if (mode is "1176" or "1177" or "missing-live" or "first-save")
                Check(File.ReadAllBytes(stageName).SequenceEqual(next!), "surviving new stage discarded: "+mode);
            if (mode=="1176") Check(File.ReadAllBytes(path).SequenceEqual(old!), "old live lost");
            if (mode is "1177" or "missing-live")
                Check(!File.Exists(path) && File.ReadAllBytes(backupName).SequenceEqual(old!), "prior backup lost");
            if (mode=="after-replace") Check(File.ReadAllBytes(path).SequenceEqual(next!) &&
                File.ReadAllBytes(backupName).SequenceEqual(old!), "post-call receipt lost publication copies");
            if (mode=="wrong-backup") Check(File.ReadAllBytes(path).SequenceEqual(next!) &&
                File.ReadAllBytes(backupName).SequenceEqual(new byte[] {9,8,7}), "unverified backup deleted");
            if (mode=="wrong-live") Check(File.ReadAllBytes(path).SequenceEqual(new byte[] {4,5,6}) &&
                File.ReadAllBytes(backupName).SequenceEqual(old!), "old backup deleted before committed live verification");
            if (mode=="first-save-after-move") Check(File.ReadAllBytes(path).SequenceEqual(next!) &&
                !File.Exists(backupName) && !File.Exists(stageName), "uncertain first publication copies changed");
            var retained=Directory.GetFiles(own).ToDictionary(f=>f,File.ReadAllBytes);
            var restarted=new AppearanceSequenceCatalog(new SettingsStore(own),(_,_,_)=>throw new InvalidOperationException("unexpected retry"));
            Check(restarted.Inspect().Outcome==CatalogOutcome.RecoveryRequired && restarted.Load() is null &&
                restarted.SaveNew(empty,Named("No restart overwrite")).Outcome==CatalogOutcome.RecoveryRequired,
                "restart treated uncertain absence as empty: "+mode);
            if (first?.EntryId is Guid id)
                Check(restarted.Open(expected,id).Outcome==CatalogOutcome.RecoveryRequired &&
                    restarted.Rename(expected,id,"No rename").Outcome==CatalogOutcome.RecoveryRequired &&
                    restarted.Remove(expected,id).Outcome==CatalogOutcome.RecoveryRequired, "uncertain open/write enabled: "+mode);
            Check(retained.Count==Directory.GetFiles(own).Length && retained.All(pair=>File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                File.ReadAllBytes(profile.FilePath).SequenceEqual(settings), "recovery or appearance bytes changed on refresh/retry: "+mode);
        }
    }

    private static void StrandedArtifacts(string dir)
    {
        foreach (string name in Artifacts)
        {
            string own=Path.Combine(dir,Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(own);
            var profile=new SettingsStore(own);
            var c=new AppearanceSequenceCatalog(profile);
            var empty=c.Load()!;
            string artifact=Path.Combine(own,name);
            File.WriteAllBytes(artifact,[1,7,9]); // even partial/corrupt artifacts block recovery
            Check(c.Inspect().Outcome==CatalogOutcome.RecoveryRequired && c.Load() is null &&
                c.SaveNew(empty,Named("Do not initialize")).Outcome==CatalogOutcome.RecoveryRequired &&
                !File.Exists(Path.Combine(own,AppearanceSequenceCatalog.FileName)) &&
                File.ReadAllBytes(artifact).SequenceEqual(new byte[] {1,7,9}),
                "stranded artifact did not block absent catalog: "+name);
        }
    }

    private static AppearanceSequence Named(string name) =>
        AppearanceSequence.Create(name,[AppearanceStep.Parse("theme","Dark"),AppearanceStep.Parse("accent","#456789")])!;
    private static void Check(bool success, string reason) { if (!success) throw new InvalidOperationException(reason); }
}
