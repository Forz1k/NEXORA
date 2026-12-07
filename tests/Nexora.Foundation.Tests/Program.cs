using Nexora.Core;

var tests = new (string Name, Action<string> Run)[]
{
    ("Customizer links open only fixed documented Windows Settings routes", _ =>
    {
        var links = WindowsAppearanceLinks.All;
        Check(links.Count == 5 && links.Select(l => l.Id).Distinct().Count() == 5, "invalid navigation list");
        Check(WindowsAppearanceLinks.Find("taskbar")?.Uri == "ms-settings:taskbar" &&
            WindowsAppearanceLinks.Find("start")?.Uri == "ms-settings:personalization-start" &&
            WindowsAppearanceLinks.Find("colors")?.Uri == "ms-settings:colors" &&
            WindowsAppearanceLinks.Find("background")?.Uri == "ms-settings:personalization-background" &&
            WindowsAppearanceLinks.Find("pointer")?.Uri == "ms-settings:easeofaccess-mousepointer", "incorrect documented route");
        Check(WindowsAppearanceLinks.Find("TASKBAR") is null &&
            WindowsAppearanceLinks.Find("ms-settings:windowsupdate") is null &&
            WindowsAppearanceLinks.Find("start?x=y") is null, "unapproved route was accepted");
    }),
    ("Dock waits through transient display loss and closes after a bounded outage", _ =>
    {
        var recovery = new DockDisplayRecovery();
        Check(recovery.Observe(false, 5000) == DockDisplayAction.WaitHidden &&
            recovery.Observe(false, 6199) == DockDisplayAction.WaitHidden, "transient display event closed the dock");
        Check(recovery.Observe(true, 6200) == DockDisplayAction.Keep, "original display did not recover");
        Check(recovery.Observe(false, 6250) == DockDisplayAction.WaitHidden &&
            recovery.Observe(false, 7450) == DockDisplayAction.Close, "permanent absence kept a hidden dock");
        recovery.Reset();
        Check(recovery.Observe(false, 7500) == DockDisplayAction.WaitHidden, "old timeout leaked into the next panel");
    }),
    ("Pointer preview records the original before applying and a new instance restores it", dir =>
    {
        string profile = Path.Combine(dir, "trail");
        string journal = Path.Combine(profile, "pointer-trail-preview-v1.txt");
        int current = 0;
        int writes = 0;
        var preview = new PointerTrailPreview(profile, () => current, value =>
        {
            Check(File.Exists(journal), "native write without a snapshot");
            writes++;
            current = value;
            return true;
        });
        Check(preview.Begin() == PointerTrailResult.Active && current == 4 && writes == 1, "preview not applied");
        var reopened = new PointerTrailPreview(profile, () => current, value => { current = value; return true; });
        Check(reopened.Restore() == PointerTrailResult.Restored && current == 0 && !File.Exists(journal), "restart did not restore");
        Check(reopened.Restore() == PointerTrailResult.NoChange, "cleanup was not idempotent");
    }),
    ("Pointer preview leaves outside changes alone and keeps failed recovery", dir =>
    {
        string profile = Path.Combine(dir, "trail-external");
        string journal = Path.Combine(profile, "pointer-trail-preview-v1.txt");
        int current = 2;
        bool rejectRestore = true;
        var preview = new PointerTrailPreview(profile, () => current, value =>
        {
            if (value == 2 && rejectRestore) return false;
            current = value;
            return true;
        });
        Check(preview.Begin() == PointerTrailResult.Active, "initial preview failed");
        Check(preview.Restore() == PointerTrailResult.Unavailable && File.Exists(journal), "recovery data was lost");
        current = 6;
        rejectRestore = false;
        Check(preview.Restore() == PointerTrailResult.ExternalChange && current == 6 && !File.Exists(journal), "outside change overwritten");
        File.WriteAllText(journal, "v2:2");
        Check(preview.Begin() == PointerTrailResult.Unavailable && File.ReadAllText(journal) == "v2:2", "unknown snapshot was touched");
    }),
    ("Launcher order moves one item and search respects the new order", _ =>
    {
        var before = DockCatalog.DefaultOrder();
        var moved = DockCatalog.Move(before, "note", -1);
        Check(before[0] == "files" && moved[0] == "note" && moved[1] == "files", "wrong move");
        Check(DockCatalog.Search("", moved).Select(e => e.Id).SequenceEqual(moved), "unfiltered order did not change");
        Check(DockCatalog.Search("notepad", moved).Single().Id == "note", "filter broke");
        Check(DockCatalog.Move(moved, "note", -1).SequenceEqual(moved) &&
            DockCatalog.Move(moved, "no-such-item", 1).SequenceEqual(moved), "edge move changed order");
    }),
    ("Launcher order saves only all known unique entries and preserves future files", dir =>
    {
        var profile = Path.Combine(dir, "dock-order");
        var store = new DockOrderStore(profile);
        Check(store.Load().SequenceEqual(DockCatalog.DefaultOrder()) && !Directory.Exists(profile), "default touched disk");
        var moved = DockCatalog.Move(store.Load(), "note", -1);
        store.Save(moved);
        Check(new DockOrderStore(profile).Load().SequenceEqual(moved), "preferences did not round-trip");
        bool duplicateRefused = false;
        try { store.Save(["note", "note", "paint", "files"]); }
        catch (InvalidDataException) { duplicateRefused = true; }
        Check(duplicateRefused && store.Load().SequenceEqual(moved), "duplicate entries were saved");
        var file = Path.Combine(profile, "dock-order-v1.txt");
        const string future = "v2\nfiles\nnote\npaint\ncalculator";
        File.WriteAllText(file, future);
        bool refused = false;
        try { store.Save(DockCatalog.DefaultOrder()); }
        catch (InvalidDataException) { refused = true; }
        Check(refused && File.ReadAllText(file) == future, "future file was replaced");
    }),
    ("Dock keyboard layout fallback preserves literal results and user order", _ =>
    {
        Check(DockCatalog.Search("c").Select(e => e.Id).SequenceEqual(["calculator"]),
            "Literal English query mixed in fallback matches.");
        string[] order = ["paint", "calculator", "files", "note"];
        // The Russian letter 'ф' is on the English A key. Paint, Calculator, and Notepad match A.
        Check(DockCatalog.Search("ф", order).Select(e => e.Id).SequenceEqual(["paint", "calculator", "note"]),
            "Fallback ignored the saved result order.");
    }),
    ("Launcher search is local and never interprets commands", _ =>
    {
        Check(DockCatalog.Search(",KJRYJN").Single().Id == "note", "Russian title typed on English keyboard.");
        Check(DockCatalog.Search("тщеузфв").Single().Id == "note", "English alias typed on Russian keyboard.");
        Check(DockCatalog.Search(",kjryjn /foo").Length == 0, "Invalid command text was transformed.");
        Check(DockCatalog.Search("фa").Length == 0, "Mixed scripts were transformed.");
        Check(DockCatalog.Search(" ").Length == 4, "catalog not complete");
        Check(DockCatalog.Search(" notepad ").Single().Id == "note", "English search failed");
        Check(DockCatalog.Search("КАЛЬКУЛЯТОР").Single().Id == "calculator", "Russian search failed");
        Check(DockCatalog.Search("notepad.exe /foo").Length == 0 &&
            DockCatalog.Find("../notepad.exe") is null && DockCatalog.Find("https://example.com") is null,
            "free-form commands or URLs must not become launch targets");
        Check(DockCatalog.Find("files") is { FileName: "explorer.exe", InSystemDirectory: false }, "unexpected Explorer route");
    }),
    ("Launcher stays above the taskbar on negative-coordinate screens", _ =>
    {
        Check(DockCatalog.Position(-1440, -20, 0, 900, 480, 228, 12) == (-960, 660), "wrong bottom center");
        Check(DockCatalog.Position(0, 0, 500, 300, 480, 228, 12) is null, "too-small work area accepted");
        Check(DockCatalog.Position(10, 0, 0, 1000, 480, 228, 12) is null, "inverted work area accepted");
    }),
    ("Dock compacts for high scaling without losing margins or its minimum viewport", _ =>
    {
        Check(DockCatalog.FitPanel(0, 0, 1920, 1040, 480, 228, 280, 140, 12) ==
            (720, 800, 480, 228), "normal placement changed");
        // Effective 200% sizing when the usable screen is only 800 x 430 physical pixels.
        Check(DockCatalog.FitPanel(-800, -70, 0, 360, 960, 456, 560, 280, 12) ==
            (-788, -58, 776, 406), "compact panel violated work-area margins");
        Check(DockCatalog.FitPanel(0, 0, 584, 304, 960, 456, 560, 280, 12) ==
            (12, 12, 560, 280), "minimum viewport rejected at the exact boundary");
        Check(DockCatalog.FitPanel(0, 0, 583, 304, 960, 456, 560, 280, 12) is null &&
            DockCatalog.FitPanel(0, 0, 584, 303, 960, 456, 560, 280, 12) is null &&
            DockCatalog.FitPanel(10, 0, 0, 300, 480, 228, 280, 140, 12) is null &&
            DockCatalog.FitPanel(0, 0, 800, 600, 480, 228, 280, 140, int.MaxValue) is null,
            "unusable, inverted or overflowing work area was accepted");
    }),
    ("Fresh settings use safe defaults", dir =>
    {
        var settings = new SettingsStore(dir).Load();
        Check(settings.Status == SettingsStatus.Default, settings.Status.ToString());
        Check(settings.Value.Schema == 1, "Fresh settings schema must be 1.");
        Check(settings.Value.Theme == "System", "Fresh settings should follow the system theme.");
    }),
    ("Settings round-trip independently of store instance", dir =>
    {
        var expected = new Preferences { Theme = "Dark", Accent = "#9D87FF", ReduceMotion = true };
        new SettingsStore(dir).Save(expected);
        var actual = new SettingsStore(dir).Load();
        Check(actual.Status == SettingsStatus.Loaded, actual.Status.ToString());
        Check(expected == actual.Value, "Preferences changed across instances.");
    }),
    ("Corrupt primary recovers the previous valid settings", dir =>
    {
        var store = new SettingsStore(dir);
        var previous = new Preferences { Theme = "Light", Accent = "#593AC4" };
        store.Save(previous);
        store.Save(new Preferences { Theme = "Dark" });
        File.WriteAllText(store.FilePath, "{truncated");
        var recovered = new SettingsStore(dir).Load();
        Check(recovered.Status == SettingsStatus.RestoredBackup, recovered.Status.ToString());
        Check(previous == recovered.Value, "Recovery did not return the previous valid settings.");
    }),
    ("Corrupt settings without a backup are reported", dir =>
    {
        var store = new SettingsStore(dir);
        store.Save(new Preferences());
        File.WriteAllText(store.FilePath, "{truncated");
        var recovered = new SettingsStore(dir).Load();
        Check(recovered.Status == SettingsStatus.Invalid, recovered.Status.ToString());
        Check(recovered.Value.Theme == "System", "Invalid settings must fall back to default.");
    }),
    ("Future schema is detected and not overwritten by reading", dir =>
    {
        var store = new SettingsStore(dir);
        store.Save(new Preferences());
        const string future = """{"schema":999,"theme":"Dark","accent":"#9D87FF"}""";
        File.WriteAllText(store.FilePath, future);
        var result = new SettingsStore(dir).Load();
        Check(result.Status == SettingsStatus.NewerVersion, result.Status.ToString());
        Throws<InvalidOperationException>(() => store.Save(new Preferences()));
        Check(File.ReadAllText(store.FilePath) == future, "A downgraded write changed an unsupported schema.");
    }),
    ("Future backup blocks writes without changing either file", dir =>
    {
        var store = new SettingsStore(dir);
        store.Save(new Preferences { Theme = "Light" });
        store.Save(new Preferences { Theme = "Dark" });
        var before = File.ReadAllText(store.FilePath);
        var backup = store.FilePath + ".bak";
        const string future = """{"schema":999}""";
        File.WriteAllText(backup, future);
        Throws<InvalidOperationException>(() => store.Save(new Preferences()));
        Check(File.ReadAllText(store.FilePath) == before, "Blocked write changed the primary.");
        Check(File.ReadAllText(backup) == future, "Blocked write changed the future backup.");
    }),
    ("Replacing corrupt primary preserves the valid backup", dir =>
    {
        var store = new SettingsStore(dir);
        store.Save(new Preferences { Theme = "Light" });
        store.Save(new Preferences { Theme = "Dark" });
        var backup = store.FilePath + ".bak";
        var before = File.ReadAllText(backup);
        const string damaged = "{damaged";
        File.WriteAllText(store.FilePath, damaged);
        store.Save(new Preferences { Theme = "Dark", ReduceMotion = true });
        Check(new SettingsStore(dir).Load().Value.ReduceMotion, "New preferences were not saved.");
        Check(File.ReadAllText(backup) == before, "Known-good backup was overwritten with damaged primary.");
        Check(File.ReadAllText(store.FilePath + ".damaged") == damaged, "Damaged file was not preserved.");
    }),
    ("Oversized input is rejected before use", dir =>
    {
        var store = new SettingsStore(dir);
        store.Save(new Preferences { Theme = "Dark" });
        File.AppendAllText(store.FilePath, new string(' ', 17000));
        var result = store.Load();
        Check(result.Status == SettingsStatus.Invalid, result.Status.ToString());
        Check(result.Value.Theme == "System", "Oversized preferences were applied.");
    }),
    ("Invalid settings are rejected before creating a file", dir =>
    {
        var store = new SettingsStore(dir);
        Throws<ArgumentException>(() => store.Save(new Preferences { Accent = "#XZY123" }));
        Check(!File.Exists(store.FilePath), "Validation happened after writing settings.");
    }),
    ("Logger creates a local event record", dir =>
    {
        const string eventName = "foundation-test-event";
        new LocalLog(dir).Write(eventName);
        Check(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Any(file => File.ReadAllText(file).Contains(eventName, StringComparison.Ordinal)),
            "Expected event was not recorded.");
    })
};

var sandbox = Path.Combine(Path.GetTempPath(), "nexora-foundation-tests", Guid.NewGuid().ToString("N"));
var failures = 0;
try
{
    for (var index = 0; index < tests.Length; index++)
    {
        var test = tests[index];
        var dir = Path.Combine(sandbox, index.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);
        try
        {
            test.Run(dir);
            Console.WriteLine($"PASS {test.Name}");
        }
        catch (Exception exception)
        {
            failures++;
            Console.Error.WriteLine($"FAIL {test.Name}: {exception}");
        }
    }
}
finally
{
    if (Directory.Exists(sandbox)) Directory.Delete(sandbox, recursive: true);
}
Console.WriteLine($"{tests.Length - failures}/{tests.Length} foundation checks passed.");
return failures == 0 ? 0 : 1;

static void Check(bool success, string failure)
{
    if (!success) throw new InvalidOperationException(failure);
}

static void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}
