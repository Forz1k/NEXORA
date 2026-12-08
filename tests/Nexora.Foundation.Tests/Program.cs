using Nexora.Core;

var tests = new (string Name, Action<string> Run)[]
{
    ("Local mode snapshot does not invent battery or fullscreen signals", _ =>
    {
        Check(ModeConditionSnapshot.FromWindowsPower(new(14, 30), true, 0, 1).SuggestedMode?.Name == "Работа",
            "confirmed battery status did not suggest Work");
        Check(ModeConditionSnapshot.FromWindowsPower(new(23, 45), true, 0, 1).SuggestedMode?.Name == "Ночь",
            "observed overnight time lost priority");
        Check(ModeConditionSnapshot.FromWindowsPower(new(14, 30), true, 1, 128).OnBattery == false,
            "confirmed AC status lost");
        Check(ModeConditionSnapshot.FromWindowsPower(new(14, 30), true, 0, 128).SuggestedMode is null &&
            ModeConditionSnapshot.FromWindowsPower(new(14, 30), true, 0, 255).OnBattery is null &&
            ModeConditionSnapshot.FromWindowsPower(new(14, 30), true, 0, 8).OnBattery is null &&
            ModeConditionSnapshot.FromWindowsPower(new(14, 30), true, 255, 1).OnBattery is null &&
            ModeConditionSnapshot.FromWindowsPower(new(14, 30), false, 0, 1).OnBattery is null,
            "contradictory power flags invented battery use");
    }),
    ("Profile files are bounded, local and never overwrite an existing export", directory =>
    {
        var path = Path.Combine(directory, "test-profile.json");
        var profile = ModePresetCatalog.Find("night")!;
        Check(ModeProfileFiles.ExportNew(path, profile) && ModeProfileFiles.Import(path) == profile, "file profile did not round-trip");
        Check(!ModeProfileFiles.ExportNew(path, ModePresetCatalog.Find("games")!) && ModeProfileFiles.Import(path) == profile,
            "export overwrote another file");
        var wrong = Path.Combine(directory, "wrong.txt");
        Check(!ModeProfileFiles.ExportNew(wrong, profile) && !File.Exists(wrong), "wrong file extension was accepted");
        File.WriteAllBytes(Path.Combine(directory, "oversize.json"), new byte[ModeProfileDocument.MaximumBytes + 1]);
        Check(ModeProfileFiles.Import(Path.Combine(directory, "oversize.json")) is null &&
            ModeProfileFiles.Import("relative.json") is null &&
            !Directory.EnumerateFiles(directory, ".nexora-profile-*.tmp").Any(), "invalid path, data or temp leak");
    }),
    ("Applying and undoing a profile preserves concurrent and failed local changes", directory =>
    {
        var store = new SettingsStore(directory);
        var original = new Preferences();
        var night = ModePresetCatalog.Find("night")!;
        Check(ModeProfileTransaction.Apply(night, original, store.SaveIfUnchanged, out var undo) == ModeWriteStatus.Saved &&
            undo is not null && store.Load().Value == undo.Applied, "initial profile was not saved");
        var saved = undo ?? throw new Exception("missing undo receipt");
        Check(ModeProfileTransaction.Undo(saved, saved.Applied, store.SaveIfUnchanged) == ModeWriteStatus.Saved &&
            store.Load().Value == original, "undo failed to restore original preferences");
        var other = original with { Accent = "#123456" };
        store.Save(other);
        Check(ModeProfileTransaction.Apply(night, original, store.SaveIfUnchanged, out var blocked) == ModeWriteStatus.Conflict &&
            blocked is null && store.Load().Value == other, "stale apply replaced another change");
        Check(ModeProfileTransaction.Undo(saved, saved.Applied, store.SaveIfUnchanged) == ModeWriteStatus.Conflict &&
            store.Load().Value == other, "stale undo replaced another change");
        Check(ModeProfileTransaction.Apply(night, other, (_, _) => throw new UnauthorizedAccessException(), out var failed) ==
            ModeWriteStatus.Unavailable && failed is null && store.Load().Value == other, "failed persistence created an undo record");
    }),
    ("Built-in mode preview always maps to a valid appearance profile", _ =>
    {
        Check(new[] { "games", "work", "stream", "night", "music" }.All(id => ModeProfile.IsValid(ModePresetCatalog.Find(id))) &&
            ModePresetCatalog.Find("untrusted") is null, "unexpected built-in profiles");
        Check(ModePresetCatalog.Simulate(new(true, true, new(23, 0)))?.Name == "Игра" &&
            ModePresetCatalog.Simulate(new(null, true, new(3, 0)))?.Name == "Ночь" &&
            ModePresetCatalog.Simulate(new(null, true, new(15, 0)))?.Name == "Работа" &&
            ModePresetCatalog.Simulate(new(null, null, null)) is null,
            "simple examples did not correspond to their priorities");
    }),
    ("Portable profiles validate scope, version and duplicate JSON", _ =>
    {
        var before = new Preferences { Theme = "System", Accent = "#9D87FF" };
        var profile = new ModeProfile { Name = "Ночной", Theme = "Dark", Accent = "#FFE0AA", ReduceMotion = true };
        var bytes = ModeProfileDocument.Write(profile);
        Check(bytes is not null && ModeProfileDocument.Read(bytes) == profile, "profile did not round-trip");
        var preview = profile.PreviewOn(before);
        Check(preview is { Theme: "Dark", Accent: "#FFE0AA", ReduceMotion: true } && before.Theme == "System",
            "preview mutated the original preferences");
        static ModeProfile? Read(string json) => ModeProfileDocument.Read(System.Text.Encoding.UTF8.GetBytes(json));
        Check(Read("""{"schema":1,"name":"X","theme":"Dark","accent":"#000000","reduceMotion":false,"startup":true}""") is null &&
            Read("""{"schema":1,"name":"X","theme":"Dark","theme":"Light","accent":"#000000","reduceMotion":false}""") is null &&
            Read("""{"schema":2,"name":"X","theme":"Dark","accent":"#000000","reduceMotion":false}""") is null &&
            Read("""{"schema":1,"name":"X","theme":"Dark","accent":"#000000"}""") is null,
            "unsafe, ambiguous, newer or incomplete document was accepted");
        Check(ModeProfileDocument.Read(new byte[ModeProfileDocument.MaximumBytes + 1]) is null &&
            ModeProfileDocument.Write(profile with { Name = " x " }) is null, "document limits were not enforced");
    }),
    ("Smart mode preview is deterministic, handles midnight and does not infer unavailable facts", _ =>
    {
        var night = new ModePreviewRule("night", ModeTrigger.LocalTime, 20, new(22, 0), new(6, 0));
        var game = new ModePreviewRule("games", ModeTrigger.Fullscreen, 80);
        var work = new ModePreviewRule("work", ModeTrigger.OnBattery, 80);
        Check(ModeRulePreview.Select([night], new(null, null, new(23, 45))) == "night" &&
            ModeRulePreview.Select([night], new(null, null, new(5, 59))) == "night" &&
            ModeRulePreview.Select([night], new(null, null, new(6, 0))) is null,
            "midnight or exclusive end was handled incorrectly");
        Check(ModeRulePreview.Select([night, work, game], new(true, true, new(23, 0))) == "games" &&
            ModeRulePreview.Select([game, work], new(null, null, null)) is null,
            "conflicting or unknown input was mishandled");
        Check(ModeRulePreview.Select([game, work with { ProfileId = "launch-shell" }], new(true, true, null)) is null &&
            ModeRulePreview.Select([night with { EndsAt = new(22, 0) }], new(null, null, new(22, 0))) is null,
            "unsafe or ambiguous rule set was not rejected");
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
