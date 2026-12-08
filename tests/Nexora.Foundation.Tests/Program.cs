using Nexora.Core;

var tests = new (string Name, Action<string> Run)[]
{
    ("Checklist stays separate, preserves Unicode, and refuses stale or future files", dir =>
    {
        var root = Path.Combine(dir, "checklist-case");
        var store = new WidgetChecklistStore(root);
        Check(store.Load().Length == 0 && !Directory.Exists(root), "reading created profile data");
        var item = new WidgetChecklistItem(Guid.NewGuid(), "Проверить сборку ☃", false);
        Check(store.TrySave([], [item]), "initial checklist did not save");
        Check(new WidgetChecklistStore(root).Load().SequenceEqual([item]), "Unicode task did not round-trip");
        Check(!store.TrySave([], []) && store.Load().SequenceEqual([item]), "stale snapshot replaced file");
        var done = item with { Done = true };
        Check(store.TrySave([item], [done]) && store.Load().SequenceEqual([done]), "completion did not persist");
        Check(!File.Exists(Path.Combine(root, "widget-board.json")), "checklist wrote widget geometry");
        var file = Path.Combine(root, "checklist-v1.json");
        const string future = """{"Schema":2,"Items":[]}""";
        File.WriteAllText(file, future);
        bool refused = false;
        try { _ = store.TrySave([done], []); }
        catch (InvalidDataException) { refused = true; }
        Check(refused && File.ReadAllText(file) == future, "future schema was overwritten");
    }),
    ("Checklist rejects duplicates, control characters, empty titles and oversized data", dir =>
    {
        var store = new WidgetChecklistStore(Path.Combine(dir, "checklist-limits"));
        var item = new WidgetChecklistItem(Guid.NewGuid(), "Valid task", false);
        Check(!WidgetChecklistStore.IsValidTitle("") && !WidgetChecklistStore.IsValidTitle(" new") &&
            !WidgetChecklistStore.IsValidTitle("multi\nline") &&
            !WidgetChecklistStore.IsValidTitle(new string('x', 97)) &&
            !WidgetChecklistStore.IsValidTitle("\ud800"), "invalid title accepted");
        void Reject(WidgetChecklistItem[] entries)
        {
            bool refused = false;
            try { _ = store.TrySave([], entries); }
            catch (InvalidDataException) { refused = true; }
            Check(refused, "invalid list accepted");
        }
        Reject([item, item]);
        Reject(Enumerable.Range(0, 17).Select(_ => item with { Id = Guid.NewGuid() }).ToArray());
        Check(store.Load().Length == 0, "rejected entries created state");
    }),
    ("Clock corners respect negative monitor coordinates and working-area margins", _ =>
    {
        (int X, int Y)? Fit(WidgetClockCorner corner) => WidgetClockPlacement.Fit(corner, -1600, -100, 0, 800, 260, 146, 12);
        Check(Fit(WidgetClockCorner.TopRight) == (-272, -88) && Fit(WidgetClockCorner.TopLeft) == (-1588, -88), "top corners wrong");
        Check(Fit(WidgetClockCorner.BottomRight) == (-272, 642) && Fit(WidgetClockCorner.BottomLeft) == (-1588, 642), "bottom corners wrong");
        Check(WidgetClockPlacement.Fit(WidgetClockCorner.TopLeft, 0, 0, 283, 170, 260, 146, 12) is null,
            "oversized window accepted");
        Check(Fit((WidgetClockCorner)99) is null, "unknown corner accepted");
    }),
    ("Clock corner preference round-trips and does not replace unknown data", dir =>
    {
        var root = Path.Combine(dir, "clock-corner-case");
        var store = new WidgetClockCornerStore(root);
        Check(store.Load() == WidgetClockCorner.TopRight && !Directory.Exists(root), "default wrote to disk");
        store.Save(WidgetClockCorner.BottomLeft);
        Check(new WidgetClockCornerStore(root).Load() == WidgetClockCorner.BottomLeft, "did not persist");
        var file = Path.Combine(root, "clock-corner-v1.txt");
        File.WriteAllText(file, "future-mode");
        bool refused = false;
        try { store.Save(WidgetClockCorner.TopLeft); }
        catch (InvalidDataException) { refused = true; }
        Check(refused && File.ReadAllText(file) == "future-mode", "unknown preference was replaced");
    }),
    ("System power labels distinguish charging, desktop and unavailable readings", _ =>
    {
        Check(WidgetPowerLabel.Format(1, 8, 63) == "63 % · заряжается", "charging status lost");
        Check(WidgetPowerLabel.Format(0, 0, 45) == "45 % · без сети", "known battery without high/low flags lost");
        Check(WidgetPowerLabel.Format(0, 4, 0) == "0 % · без сети", "valid zero percent was lost");
        Check(WidgetPowerLabel.Format(1, 128, 100) == "От сети · батарея не обнаружена", "no battery claimed full battery");
        Check(WidgetPowerLabel.Format(255, 255, 255) == WidgetPowerLabel.Unavailable, "unknown reported a charge");
        Check(WidgetPowerLabel.Format(1, 255, 100) == "От сети · заряд неизвестен", "unknown flags manufactured a battery state");
        Check(WidgetPowerLabel.Format(1, 0, 101) == "От сети · заряд неизвестен", "invalid charge sample accepted");
        Check(WidgetPowerLabel.Format(0, 8, 12) == "12 % · без сети", "inconsistent sample claimed charging");
    }),
    ("Disk available space uses binary units and honest unknown readings", _ =>
    {
        const long gib = 1024L * 1024 * 1024;
        Check(WidgetDiskLabel.Format(10 * gib, 5 * gib / 2) == "2,5 / 10,0 ГиБ", "incorrect values or culture");
        Check(WidgetDiskLabel.Format(10 * gib, 0) == "0,0 / 10,0 ГиБ", "zero available is valid");
        Check(WidgetDiskLabel.Format(gib, gib) == "1,0 / 1,0 ГиБ", "100 percent available is valid");
        Check(WidgetDiskLabel.Format(gib, -1) == WidgetDiskLabel.Unavailable &&
            WidgetDiskLabel.Format(0, 0) == WidgetDiskLabel.Unavailable &&
            WidgetDiskLabel.Format(gib, gib + 1) == WidgetDiskLabel.Unavailable, "invalid samples accepted");
    }),
    ("Widget countdown uses elapsed time across updates, pause and reset", _ =>
    {
        var c = new WidgetCountdown(1);
        c.Toggle(1000);
        Check(c.SecondsRemaining(1600) == 60, "fraction displayed early");
        c.Toggle(11000);
        Check(c.IsPaused && c.SecondsRemaining(500000) == 50, "paused countdown drifted");
        c.Toggle(600000);
        Check(c.SecondsRemaining(650000) == 0 && c.IsFinished, "elapsed time did not expire");
        c.Toggle(700000);
        Check(c.IsRunning && c.SecondsRemaining(700001) == 60, "finished countdown did not restart");
        c.Reset();
        c.SelectMinutes(25);
        Check(!c.IsRunning && c.SecondsRemaining(900000) == 1500, "preset did not reset");
    }),
    ("Custom timer duration rejects invalid input and protects active countdown", _ =>
    {
        var c = new WidgetCountdown();
        foreach (string invalid in new[] { "", "0", "121", "1.5", "+5", " 5", "0050" })
            Check(!c.TrySetCustomMinutes(invalid) && c.Minutes == 5, "invalid duration replaced preset");
        Check(c.TrySetCustomMinutes("120") && c.SecondsRemaining(999) == 7200 && !c.IsRunning,
            "custom maximum rejected or auto-started");
        c.Toggle(1000);
        Check(!c.TrySetCustomMinutes("10") && c.IsRunning && c.Minutes == 120,
            "custom duration interrupted running timer");
        c.Toggle(6000);
        Check(c.IsPaused && c.SecondsRemaining(12000) == 7195 && !c.TrySetCustomMinutes("1"),
            "custom duration interrupted paused timer");
        c.Reset();
        Check(c.TrySetCustomMinutes("1") && c.SecondsRemaining(13000) == 60, "custom minimum rejected");
    }),
    ("Optional timer never overwrites a full custom board", _ =>
    {
        var only = new WidgetTile(Guid.NewGuid(), "clock", 0, 0, 12, 64);
        var timer = new WidgetTile(Guid.NewGuid(), "timer", 6, 10, 6, 3);
        var result = WidgetLayout.Complete(new WidgetBoard(1, [only]), [only, timer], timer.Id);
        Check(result.Tiles.SequenceEqual(new[] { only }), "full layout overwritten or changed");
    }),
    ("CPU percentage uses interval deltas and excludes idle kernel ticks", _ =>
    {
        WidgetCpuSample before = new(100, 160, 50);
        Check(new WidgetCpuSample(150, 210, 100).UsageSince(before) == 50, "idle was included in usage");
        Check(new WidgetCpuSample(100, 170, 50).UsageSince(before) == 100, "full usage not returned");
        Check(new WidgetCpuSample(110, 170, 50).UsageSince(before) == 0, "idle usage not zero");
        Check(before.UsageSince(before) is null && new WidgetCpuSample(99, 200, 80).UsageSince(before) is null &&
            new WidgetCpuSample(120, 170, 80).UsageSince(before) is null, "invalid samples accepted");
    }),
    ("Clock labels follow the Russian widget UI even on English Windows", _ =>
    {
        var labels = WidgetClockLabel.Format(new DateTime(2026, 12, 7, 7, 4, 33));
        Check(labels == ("07:04", "понедельник, 7 декабря"), "unexpected Russian clock labels");
    }),
    ("Note privacy persists without touching the widget board and refuses corrupt files", dir =>
    {
        var store = new WidgetPrivacyStore(dir);
        var boardPath = Path.Combine(dir, "widget-board.json");
        var marker = Path.Combine(dir, "note-visibility-v1.txt");
        Check(!store.LoadHidden(), "existing profiles should start visible");
        Directory.CreateDirectory(dir);
        File.WriteAllText(boardPath, "untouched fixture");
        store.SaveHidden(true);
        Check(new WidgetPrivacyStore(dir).LoadHidden(), "hidden did not persist across instances");
        store.SaveHidden(false);
        Check(!store.LoadHidden() && File.ReadAllText(boardPath) == "untouched fixture", "visibility changed the board");
        File.WriteAllText(marker, "unknown");
        bool readRejected = false, writeRejected = false;
        try { _ = store.LoadHidden(); } catch (InvalidDataException) { readRejected = true; }
        try { store.SaveHidden(false); } catch (InvalidDataException) { writeRejected = true; }
        Check(readRejected && writeRejected && File.ReadAllText(marker) == "unknown", "unknown preference was accepted or overwritten");
    }),
    ("Widget surface persists only a validated local style", dir =>
    {
        var store = new WidgetSurfaceStore(dir);
        Check(store.Load() == "standard", "Default style must be standard.");
        store.Save("outline");
        Check(new WidgetSurfaceStore(dir).Load() == "outline", "Style did not reload.");
        Throws<InvalidDataException>(() => store.Save("invented"));
        Check(store.Load() == "outline", "Unknown style changed the stored value.");
        string path = Path.Combine(dir, "surface-v1.txt");
        File.WriteAllText(path, "invalid");
        Throws<InvalidDataException>(() => store.Save("minimal"));
        Check(File.ReadAllText(path) == "invalid", "Broken style was overwritten.");
    }),
    ("Widget templates preserve saved notes and can restore previous geometry", dir =>
    {
        var clock = new WidgetTile(Guid.NewGuid(), "clock", 0, 0, 6, 2);
        var note = new WidgetTile(Guid.NewGuid(), "note", 0, 2, 12, 4, "Keep private");
        var first = new WidgetBoard(1, [clock, note]);
        WidgetTile[] template = [clock, note with { Column = 6, Row = 0, Width = 6, Note = "Ignore this" }];
        var second = WidgetLayout.ApplyTemplate(first, template);
        Check(second.Tiles[1].Column == 6 && second.Tiles[1].Note == "Keep private", "Private text changed with geometry.");
        var edited = second with { Tiles = [second.Tiles[0], second.Tiles[1] with { Note = "Newly saved" }] };
        var restored = WidgetLayout.ApplyTemplate(edited, first.Tiles);
        Check(restored.Tiles[1].Row == 2 && restored.Tiles[1].Note == "Newly saved", "Undo discarded newly saved note.");
        Throws<InvalidDataException>(() => WidgetLayout.ApplyTemplate(first, [clock, template[1] with { Column = 1 }]));
    }),
    ("Widget memory uses available physical bytes and rejects invalid snapshots", dir =>
    {
        const ulong gib = 1024UL * 1024 * 1024;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        Check(WidgetMemoryLabel.Format(16 * gib, 10 * gib, culture) == "6.0 / 16.0 ГиБ", "Incorrect physical-memory usage.");
        Check(WidgetMemoryLabel.Format(0, 0) == WidgetMemoryLabel.Unavailable &&
            WidgetMemoryLabel.Format(gib, 2 * gib) == WidgetMemoryLabel.Unavailable, "Invalid native counters must not display a reading.");
    }),
    ("Widget board saves clock and private note independently of ordinary settings", dir =>
    {
        var card = new WidgetTile(Guid.NewGuid(), "note", 4, 2, 4, 3, "Local only\nLine two");
        var clock = new WidgetTile(Guid.NewGuid(), "clock", 0, 0, 4, 2);
        var board = new WidgetBoard(1, [clock, card]);
        var store = new WidgetBoardStore(dir);
        Check(store.Load().Tiles.Length == 0, "A fresh board must be empty.");
        store.Save(board);
        var loaded = new WidgetBoardStore(dir).Load();
        Check(loaded.Tiles.SequenceEqual(board.Tiles), "Local widgets did not round-trip.");
        Check(new SettingsStore(dir).Load().Status == SettingsStatus.Default, "Widget data changed ordinary settings.");
    }),
    ("Legacy note survives layout migration, movement and resize", dir =>
    {
        var clock = new WidgetTile(Guid.NewGuid(), "clock", 0, 0, 6, 2);
        var note = new WidgetTile(Guid.NewGuid(), "note", 0, 2, 12, 4, "legacy text");
        var calendar = new WidgetTile(Guid.NewGuid(), "calendar", 0, 2, 12, 4);
        var store = new WidgetBoardStore(dir);
        store.Save(new(1, [clock, note]));
        var board = WidgetLayout.Complete(store.Load(), [clock, note, calendar]);
        Check(board.Tiles[2].Row == 6, "Calendar overlapped a legacy note.");
        var moved = clock with { Column = 4, Width = 8 };
        Check(WidgetLayout.Fits(board.Tiles, moved), "Valid snapped placement rejected.");
        Check(!WidgetLayout.Fits(board.Tiles, moved with { Row = 2 }), "Overlap accepted.");
        Check(!WidgetLayout.Fits(board.Tiles, moved with { Width = 9 }), "Out-of-bounds resize accepted.");
        store.Save(board with { Tiles = [moved, note, board.Tiles[2]] });
        Check(new WidgetBoardStore(dir).Load().Tiles.SequenceEqual([moved, note, board.Tiles[2]]), "Layout or private note lost.");
    }),
    ("Invalid widget layouts do not replace the board", dir =>
    {
        var clock = new WidgetTile(Guid.NewGuid(), "clock", 0, 0, 4, 2);
        var store = new WidgetBoardStore(dir);
        store.Save(new(1, [clock]));
        foreach (var bad in new[]
        {
            clock with { Column = int.MaxValue },
            clock with { Id = Guid.NewGuid(), Column = 1 },
            clock with { Column = 5 },
            clock with { Id = Guid.NewGuid(), Column = 5, Kind = "html" },
            clock with { Id = Guid.NewGuid(), Column = 5, Note = "hidden on clock" },
            clock with { Id = Guid.NewGuid(), Column = 5, Kind = "note", Note = new string('a', WidgetBoardStore.MaxNoteLength + 1) },
            clock with { Id = Guid.NewGuid(), Column = 5, Kind = "note", Note = "bad\0text" }
        }) Throws<InvalidDataException>(() => store.Save(new(1, [clock, bad])));
        Check(store.Load().Tiles.SequenceEqual([clock]), "A rejected edit changed the existing board.");
    }),
    ("Unknown widget board versions are left intact", dir =>
    {
        string path = Path.Combine(dir, "widget-board.json");
        const string future = "{\"Schema\":2,\"Tiles\":[]}";
        File.WriteAllText(path, future);
        var store = new WidgetBoardStore(dir);
        Throws<InvalidDataException>(() => store.Save(new(1, [])));
        Check(File.ReadAllText(path) == future, "Future board was overwritten.");
    }),
    ("Network rates compare only a continuous set of counters and reject resets", _ =>
    {
        var before = new Dictionary<string, WidgetNetworkCounters> { ["a"] = new(100, 8), ["b"] = new(500, 60) };
        var after = new Dictionary<string, WidgetNetworkCounters> { ["b"] = new(3536, 250), ["a"] = new(1184, 18) };
        var rate = WidgetNetworkRate.Between(before, after, 4);
        Check(rate is { ReceiveBytesPerSecond: 1030, SendBytesPerSecond: 50 }, "total rate is wrong");
        Check(rate!.Value.Format() == "Приём 1 КиБ/с · Отправка 50 Б/с", "Russian units or directions differ");
        Check(WidgetNetworkRate.Between(after, after, 5) is { ReceiveBytesPerSecond: 0, SendBytesPerSecond: 0 },
            "valid idle interval did not report zero");
        Check(WidgetNetworkRate.Between(after, before, 4) is null && WidgetNetworkRate.Between(before, after, 0) is null &&
            WidgetNetworkRate.Between(before, after, 21) is null, "reset or stale interval accepted");
        after.Remove("a");
        after.Add("c", new(1184, 18));
        Check(WidgetNetworkRate.Between(before, after, 4) is null, "interface replacement counted as traffic");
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
