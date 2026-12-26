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
        ("Catalog fails closed for occupied, locked and redirected app-owned paths", StoragePaths)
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
            !Directory.EnumerateFiles(dir, ".nexora-sequences-*.tmp").Any(), "appearance or staging changed");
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
            c.Load()!.Entries.Count==2 && !Directory.EnumerateFiles(dir,".nexora-sequences-*.tmp").Any(), "same-snapshot competing writes");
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
        Check(!Directory.EnumerateFiles(dir,".nexora-sequences-*.tmp").Any(), "invalid catalog staged a write");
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

    private static AppearanceSequence Named(string name) =>
        AppearanceSequence.Create(name,[AppearanceStep.Parse("theme","Dark"),AppearanceStep.Parse("accent","#456789")])!;
    private static void Check(bool success, string reason) { if (!success) throw new InvalidOperationException(reason); }
}
