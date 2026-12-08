using Nexora.Core;

var tests = new (string Name, Action<string> Run)[]
{
    ("Wallpaper preview navigation is limited to visible matches and wraps safely", _ =>
    {
        WallpaperEntry a = new("a.png", "Лес", 1), b = new("b.png", "Город", 1), c = new("c.png", "Снег", 1);
        Check(WallpaperLibrary.StepPreview([], a, true) is null, "empty list returned an entry");
        Check(WallpaperLibrary.StepPreview([b], b, true) is null, "one-item list repeated its selection");
        Check(WallpaperLibrary.StepPreview([a, c], b, true) == a &&
              WallpaperLibrary.StepPreview([a, c], b, false) == c, "filtered-out selection did not fall back");
        Check(WallpaperLibrary.StepPreview([a, c], c, true) == a &&
              WallpaperLibrary.StepPreview([a, c], a, false) == c, "preview did not wrap");
        Check(WallpaperLibrary.StepPreview([a, b, c], a, true) == b &&
              WallpaperLibrary.StepPreview([a, b, c], c, false) == b, "preview skipped a visible item");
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
    ("Wallpaper target bounds must exactly match independently observed screens", _ =>
    {
        PlaybackBounds left = new(-1280, 0, 0, 800), right = new(0, 0, 1920, 1080), moved = new(0, 20, 1920, 1100);
        Check(WallpaperPreviewLayout.MatchesInteractiveDesktop([left, right], [right, left]), "Equivalent reversed monitor order was rejected.");
        Check(!WallpaperPreviewLayout.MatchesInteractiveDesktop([left], [left, right]), "A live monitor missing from the wallpaper provider was accepted.");
        Check(!WallpaperPreviewLayout.MatchesInteractiveDesktop([left, moved], [left, right]), "A changed monitor layout was accepted.");
        Check(!WallpaperPreviewLayout.MatchesInteractiveDesktop([left, left], [left, left]), "An ambiguous mirror was accepted.");
        Check(!WallpaperPreviewLayout.MatchesInteractiveDesktop([left, right], [left, left]), "A duplicated active bound was accepted.");
        Check(!WallpaperPreviewLayout.MatchesInteractiveDesktop([], []), "An unavailable desktop was accepted.");
    }),
    ("Wallpaper title filter is case-insensitive, ordered and does not search storage filenames", _ =>
    {
        var forest = new WallpaperEntry("file-secret-1.png", "Лес ночью", 10);
        var city = new WallpaperEntry("file-secret-2.png", "City at Night", 20);
        var mountain = new WallpaperEntry("file-secret-3.png", "Лес у гор", 30);
        WallpaperEntry[] entries = [forest, city, mountain];
        Check(WallpaperLibrary.FilterTitles(entries, "  ЛЕС  ").SequenceEqual(new[] { forest, mountain }), "Cyrillic filter changed order");
        Check(WallpaperLibrary.FilterTitles(entries, "night").SequenceEqual(new[] { city }), "Latin filter failed");
        Check(WallpaperLibrary.FilterTitles(entries, " ").SequenceEqual(entries), "empty filter hid entries");
        Check(WallpaperLibrary.FilterTitles(entries, "file-secret").Length == 0, "storage filename became searchable");
    }),
    ("Wallpaper imports a valid still PNG and never moves its source", dir =>
    {
        string source = Path.Combine(dir, "Закат.png");
        byte[] bytes = MakePng();
        File.WriteAllBytes(source, bytes);
        var library = new WallpaperLibrary(Path.Combine(dir, "library"));
        var image = WallpaperLibrary.ReadPng(source);
        Check(image.Width == 1 && image.Height == 1, "PNG dimensions were not read.");
        var first = library.Import(source, image);
        var entry = first.Entry;
        Check(first.Added && entry.Title == "Закат" && library.List().Length == 1, "Library list is incorrect.");
        Check(library.Read(entry).Bytes.SequenceEqual(bytes), "Stored copy changed.");
        var duplicate = library.Import("second name.png", image);
        Check(!duplicate.Added && duplicate.Entry == entry && library.List().Length == 1, "Duplicate bytes created another entry.");
        library.Remove(entry);
        Check(library.List().Length == 0 && File.ReadAllBytes(source).SequenceEqual(bytes), "Removing a copy changed the source.");
    }),
    ("Wallpaper rejects wrong signatures, corrupted CRC and data after IEND", dir =>
    {
        string source = Path.Combine(dir, "bad.png");
        var bad = MakePng();
        bad[0] = 0;
        File.WriteAllBytes(source, bad);
        Throws<InvalidDataException>(() => WallpaperLibrary.ReadPng(source));
        bad = MakePng();
        bad[^1] ^= 0x80;
        File.WriteAllBytes(source, bad);
        Throws<InvalidDataException>(() => WallpaperLibrary.ReadPng(source));
        File.WriteAllBytes(source, [.. MakePng(), 1]);
        Throws<InvalidDataException>(() => WallpaperLibrary.ReadPng(source));
    }),
    ("Wallpaper rejects excessive dimensions and animated PNG before preview", dir =>
    {
        string source = Path.Combine(dir, "bad.png");
        File.WriteAllBytes(source, MakePng(width: 8192, height: 8192));
        Throws<InvalidDataException>(() => WallpaperLibrary.ReadPng(source));
        File.WriteAllBytes(source, MakePng(animated: true));
        Throws<InvalidDataException>(() => WallpaperLibrary.ReadPng(source));
    }),
    ("Wallpaper rejects oversize files and entry paths outside the library", dir =>
    {
        string source = Path.Combine(dir, "big.png");
        using (var stream = File.Create(source)) stream.SetLength(WallpaperLibrary.MaxFileBytes + 1);
        Throws<InvalidDataException>(() => WallpaperLibrary.ReadPng(source));
        var library = new WallpaperLibrary(Path.Combine(dir, "library"));
        var outsider = new WallpaperEntry("../big.png", "Outsider", 1);
        Throws<InvalidDataException>(() => library.Read(outsider));
        Throws<InvalidDataException>(() => library.Remove(outsider));
        Check(File.Exists(source), "Outside file was modified.");
    }),
    ("Wallpaper detects a valid PNG that has replaced a managed copy", dir =>
    {
        string source = Path.Combine(dir, "original.png");
        string libraryPath = Path.Combine(dir, "library");
        File.WriteAllBytes(source, MakePng());
        var library = new WallpaperLibrary(libraryPath);
        var entry = library.Add(source, WallpaperLibrary.ReadPng(source));
        File.WriteAllBytes(Path.Combine(libraryPath, entry.FileName), MakePng(red: 42));
        Throws<InvalidDataException>(() => library.Read(entry));
        library.Remove(entry);
        Check(File.Exists(source), "Original was removed.");
    }),
    ("Wallpaper enforces its file count and cleans partial imports", dir =>
    {
        string source = Path.Combine(dir, "image.png");
        string root = Path.Combine(dir, "library");
        var library = new WallpaperLibrary(root);
        for (byte i = 0; i < WallpaperLibrary.MaxEntries; i++)
        {
            File.WriteAllBytes(source, MakePng(red: i));
            library.Add(source, WallpaperLibrary.ReadPng(source));
        }
        Check(library.List().Length == WallpaperLibrary.MaxEntries, "Entry limit was not exercised.");
        File.WriteAllBytes(source, MakePng(red: 254));
        Throws<InvalidDataException>(() => library.Add(source, WallpaperLibrary.ReadPng(source)));
        Check(!Directory.EnumerateFiles(root, "*.tmp").Any(), "Incomplete import left a temporary file.");
    }),
    ("Wallpaper preview fits exact landscape and portrait monitor ratios", _ =>
    {
        var landscape = WallpaperPreviewLayout.FitFrame(1920, 1080, 400, 250);
        var portrait = WallpaperPreviewLayout.FitFrame(900, 1600, 400, 250);
        Check(Math.Abs(landscape.Width - 400) < 0.001 && Math.Abs(landscape.Height - 225) < 0.001, "Landscape frame cropped.");
        Check(Math.Abs(portrait.Width - 140.625) < 0.001 && Math.Abs(portrait.Height - 250) < 0.001, "Portrait frame cropped.");
        Check(WallpaperPreviewLayout.FitFrame(0, 1080, 400, 250) == (0d, 0d) &&
              WallpaperPreviewLayout.FitFrame(1920, 1080, double.NaN, 250) == (0d, 0d), "Invalid view bounds were not rejected.");
    }),
    ("Wallpaper saves a durable rollback before applying and restores the original", dir =>
    {
        string previous = Path.Combine(dir, "current.png"), intended = Path.Combine(dir, "new.png");
        File.WriteAllBytes(previous, MakePng());
        File.WriteAllBytes(intended, MakePng(red: 72));
        var undo = new WallpaperUndoStore(Path.Combine(dir, "rollback"));
        var desktop = new WallpaperDesktopFixture(previous, undo);
        var transaction = new WallpaperTransaction(desktop, undo);
        Check(transaction.Apply(desktop.State, intended) == WallpaperOperation.Applied, "Apply did not confirm.");
        Check(desktop.Writes == 1 && desktop.BackupExistedBeforeWrite && undo.Read() is not null, "Wallpaper changed before durable backup.");
        Check(transaction.Restore() == WallpaperOperation.Restored && desktop.State.Path == previous && undo.Read() is null, "Restore did not complete.");
    }),
    ("Wallpaper does not apply or restore over another actor's change", dir =>
    {
        string first = Path.Combine(dir, "first.png"), other = Path.Combine(dir, "other.png"), intended = Path.Combine(dir, "new.png");
        File.WriteAllBytes(first, MakePng());
        File.WriteAllBytes(other, MakePng(red: 43));
        File.WriteAllBytes(intended, MakePng(red: 72));
        var undo = new WallpaperUndoStore(Path.Combine(dir, "rollback"));
        var desktop = new WallpaperDesktopFixture(first, undo);
        var transaction = new WallpaperTransaction(desktop, undo);
        var old = desktop.State;
        desktop.State = desktop.State with { Path=other };
        Check(transaction.Apply(old, intended) == WallpaperOperation.Stale && desktop.Writes == 0, "Stale request was applied.");
        Check(transaction.Apply(desktop.State, intended) == WallpaperOperation.Applied, "Regular apply did not confirm.");
        desktop.State = desktop.State with { Path=first };
        Check(transaction.Restore() == WallpaperOperation.ExternalChange && desktop.Writes == 1 && undo.Read() is not null,
            "An external change was overwritten or its backup was lost.");
    }),
    ("Wallpaper treats an in-place replacement as external and keeps the backup", dir =>
    {
        string previous = Path.Combine(dir, "current.png"), intended = Path.Combine(dir, "applied.png");
        File.WriteAllBytes(previous, MakePng());
        File.WriteAllBytes(intended, MakePng(red: 72));
        var undo = new WallpaperUndoStore(Path.Combine(dir, "rollback"));
        var desktop = new WallpaperDesktopFixture(previous, undo);
        var transaction = new WallpaperTransaction(desktop, undo);
        Check(transaction.Apply(desktop.State, intended) == WallpaperOperation.Applied, "Setup did not apply.");
        var replacement = MakePng(red: 73);
        File.WriteAllBytes(intended, replacement);
        Check(transaction.Restore() == WallpaperOperation.ExternalChange && desktop.Writes == 1 &&
            desktop.State.Path == intended && undo.Read() is not null && File.ReadAllBytes(intended).SequenceEqual(replacement),
            "An in-place replacement was overwritten or its rollback was lost.");
        Check(transaction.RestoreAfterConfirmation(desktop.State) == WallpaperOperation.Restored &&
            desktop.State.Path == previous && undo.Read() is null, "Explicit restore could not use the snapshot.");
    }),
    ("Legacy wallpaper journals support explicit but not automatic restore", dir =>
    {
        string previous = Path.Combine(dir, "current.png"), intended = Path.Combine(dir, "applied.png");
        File.WriteAllBytes(previous, MakePng());
        File.WriteAllBytes(intended, MakePng(red: 72));
        string recovery = Path.Combine(dir, "rollback");
        var undo = new WallpaperUndoStore(recovery);
        var desktop = new WallpaperDesktopFixture(previous, undo);
        var transaction = new WallpaperTransaction(desktop, undo);
        Check(transaction.Apply(desktop.State, intended) == WallpaperOperation.Applied, "Setup did not apply.");
        var old = undo.Read() ?? throw new InvalidOperationException("The undo journal is missing.");
        File.WriteAllText(Path.Combine(recovery, "wallpaper-undo.json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            Version = 1, old.DisplayId, old.PreviousPath, old.PreviousSha256, old.BackupName, old.AppliedPath
        }));
        Check(transaction.Restore() == WallpaperOperation.ExternalChange && desktop.Writes == 1 && undo.Read()?.Version == 1,
            "An unverified legacy image triggered an automatic write.");
        Check(transaction.RestoreAfterConfirmation(desktop.State) == WallpaperOperation.Restored &&
            desktop.State.Path == previous && undo.Read() is null, "Legacy snapshot was not recoverable.");
    }),
    ("Wallpaper restores the independent backup if the original disappeared", dir =>
    {
        string first = Path.Combine(dir, "first.png"), intended = Path.Combine(dir, "new.png");
        File.WriteAllBytes(first, MakePng());
        File.WriteAllBytes(intended, MakePng(red: 72));
        var undo = new WallpaperUndoStore(Path.Combine(dir, "rollback"));
        var desktop = new WallpaperDesktopFixture(first, undo);
        var transaction = new WallpaperTransaction(desktop, undo);
        Check(transaction.Apply(desktop.State, intended) == WallpaperOperation.Applied, "Apply did not confirm.");
        File.Delete(first);
        Check(transaction.Restore() == WallpaperOperation.Restored && undo.Read() is null, "Fallback restore did not confirm.");
        Check(desktop.State.Path != first && desktop.State.Path is not null && File.Exists(desktop.State.Path) &&
            File.ReadAllBytes(desktop.State.Path).SequenceEqual(MakePng()), "The active backup image was deleted or altered.");
    }),
    ("Wallpaper keeps its journal if the system fails after changing the desktop", dir =>
    {
        string first = Path.Combine(dir, "first.png"), intended = Path.Combine(dir, "new.png");
        File.WriteAllBytes(first, MakePng());
        File.WriteAllBytes(intended, MakePng(red: 72));
        var undo = new WallpaperUndoStore(Path.Combine(dir, "rollback"));
        var desktop = new WallpaperDesktopFixture(first, undo) { FailAfterWrite = true };
        var transaction = new WallpaperTransaction(desktop, undo);
        Throws<InvalidOperationException>(() => transaction.Apply(desktop.State, intended));
        Check(undo.Read() is not null && desktop.State.Path == intended, "A partial write lost its journal.");
        desktop.FailAfterWrite = false;
        Check(transaction.Restore() == WallpaperOperation.Restored && desktop.State.Path == first, "A partial write was not recoverable.");
    }),
    ("Wallpaper refuses a baseline that cannot be captured without making writes", dir =>
    {
        string first = Path.Combine(dir, "first.png"), intended = Path.Combine(dir, "new.png");
        File.WriteAllText(first, "not a static format");
        File.WriteAllBytes(intended, MakePng());
        var undo = new WallpaperUndoStore(Path.Combine(dir, "rollback"));
        var desktop = new WallpaperDesktopFixture(first, undo);
        var transaction = new WallpaperTransaction(desktop, undo);
        Throws<InvalidDataException>(() => transaction.Apply(desktop.State, intended));
        Check(desktop.Writes == 0 && undo.Read() is null, "An unsupported baseline wrote state.");
    }),
    ("GIF timeline samples source time under a display cap", _ =>
    {
        var bytes = MakeGif(2);
        bytes[23] = 2; // first graphic control delay, in hundredths of a second
        var delays = GifPreviewProbe.Parse(bytes).FrameMilliseconds;
        Check(delays.SequenceEqual([20, 34]), "Source delay was lost.");
        var timeline = new GifTimeline(delays);
        Check(timeline.Sample(0, 60) == (0, 20), "Fast preview schedule.");
        Check(timeline.Sample(20, 60) == (1, 34), "Frame boundary.");
        Check(timeline.Sample(54, 30) == (0, 34), "Loop boundary.");
        Check(timeline.Sample(1000, 15) == (1, 67), "Late tick must skip elapsed frames.");
    }),
    ("GIF preflight detects two frames and bounds fast delays", dir =>
    {
        string path = Path.Combine(dir, "test.gif");
        File.WriteAllBytes(path, MakeGif(2));
        var input = GifPreviewProbe.Read(path);
        Check(input.Width == 1 && input.Height == 1 && input.FrameMilliseconds.SequenceEqual([34, 34]), "GIF timing was not bounded.");
    }),
    ("GIF preflight rejects truncated, oversized and out-of-canvas frames", dir =>
    {
        var complete = MakeGif(2);
        Throws<InvalidDataException>(() => GifPreviewProbe.Parse(complete[..^1]));
        var outside = MakeGif(1);
        outside[28] = 1;
        Throws<InvalidDataException>(() => GifPreviewProbe.Parse(outside));
        var huge = MakeGif(1);
        huge[7] = 128;
        Throws<InvalidDataException>(() => GifPreviewProbe.Parse(huge));
        string path = Path.Combine(dir, "huge.gif");
        using (var stream = File.Create(path)) stream.SetLength(8 * 1024 * 1024 + 1);
        Throws<InvalidDataException>(() => GifPreviewProbe.Read(path));
    }),
    ("GIF enforces a finite frame budget", _ =>
    {
        Check(GifPreviewProbe.Parse(MakeGif(120)).FrameMilliseconds.Length == 120, "Valid boundary was rejected.");
        Throws<InvalidDataException>(() => GifPreviewProbe.Parse(MakeGif(121)));
    }),
    ("MP4 preflight recognizes bounded local AVC structure and makes a separate preview copy", dir =>
    {
        string source = Path.Combine(dir, "test.mp4");
        byte[] fixture = MakeMp4Structure();
        File.WriteAllBytes(source, fixture);
        var clip = Mp4PreviewProbe.Read(source);
        Check(clip.Width == 640 && clip.Height == 360 && clip.Seconds == 1 && clip.AverageFps == 30, "MP4 geometry or timing mismatch.");
        File.WriteAllBytes(source, fixture);
        string temporary = Mp4PreviewCache.Create(dir, clip);
        Check(temporary != source && File.ReadAllBytes(temporary).SequenceEqual(fixture), "Local playback copy changed the fixture.");
        File.Delete(temporary);
        Check(File.ReadAllBytes(source).SequenceEqual(fixture), "Removing a copy changed the source.");
    }),
    ("MP4 preflight rejects external references, orphaned chunks and high FPS", _ =>
    {
        Throws<InvalidDataException>(() => Mp4PreviewProbe.Parse(MakeMp4Structure(external: true)));
        Throws<InvalidDataException>(() => Mp4PreviewProbe.Parse(MakeMp4Structure(wrongOffset: true)));
        Throws<InvalidDataException>(() => Mp4PreviewProbe.Parse(MakeMp4Structure(delta: 500)));
        Throws<InvalidDataException>(() => Mp4PreviewProbe.Parse(MakeMp4Structure()[..^1]));
    }),
    ("Playback window handles midnight, exact boundaries and invalid times", unusedDirectory =>
    {
        Check(PlaybackWindow.TryParse("22:00", "07:00", out var overnight), "Overnight rule did not parse.");
        var window = overnight ?? throw new InvalidOperationException("No parsed rule.");
        Check(window.Contains(new TimeOnly(22, 0)) && window.Contains(new TimeOnly(0, 0)) &&
              !window.Contains(new TimeOnly(7, 0)) && !window.Contains(new TimeOnly(13, 0)), "Overnight range inverts its boundaries.");
        Check(!PlaybackWindow.TryParse("07:00", "07:00", out _) && !PlaybackWindow.TryParse("7:00", "20:00", out _), "Ambiguous clock values were accepted.");
    }),
    ("Playback pauses for hidden, out-of-window and other fullscreen states", _ =>
    {
        var monitor = new PlaybackBounds(-1920, 0, 0, 1080);
        Check(PlaybackGuard.CoversMonitor(new(-1919, 0, -1, 1080), monitor), "Fullscreen on a negative-coordinate screen was missed.");
        Check(!PlaybackGuard.CoversMonitor(new(-1920, 0, 0, 1040), monitor), "A taskbar-sized gap was detected as fullscreen.");
        var time = new TimeOnly(12, 0);
        var window = new PlaybackWindow(new TimeOnly(18, 0), new TimeOnly(23, 0));
        Check(PlaybackGuard.Evaluate(false, true, true, window, time) == PlaybackHold.Hidden, "Hidden preview remains active.");
        Check(PlaybackGuard.Evaluate(true, true, false, window, time) == PlaybackHold.OutsideWindow, "Playback ignored its schedule.");
        Check(PlaybackGuard.Evaluate(true, false, true, null, time) == PlaybackHold.FullScreen, "Other fullscreen window did not pause playback.");
        Check(PlaybackGuard.Evaluate(true, true, false, null, time) == PlaybackHold.None, "Foreground preview was incorrectly blocked.");
    }),
    ("Wallpaper span uses union of active screen rectangles including negative origins", _ =>
    {
        var a = new PlaybackBounds(-1920, 0, 0, 1080);
        var b = new PlaybackBounds(0, -160, 900, 1440);
        Check(WallpaperPreviewLayout.Span([a,b]) == new PlaybackBounds(-1920,-160,900,1440), "Span bounds do not contain both monitors.");
        Check(WallpaperPreviewLayout.Span([a]) is null && WallpaperPreviewLayout.Span([a,default]) is null, "Invalid devices produced a span.");
        Check(WallpaperPreviewLayout.Span([new(int.MinValue,0,0,9),new(0,0,int.MaxValue,9)]) is null, "Span overflow was not rejected.");
    }),
    ("Playback hours persist separately and can be disabled", dir =>
    {
        var store = new PlaybackWindowStore(dir);
        Check(store.Load() is null, "A fresh profile should have no schedule.");
        var overnight = new PlaybackWindow(new TimeOnly(22, 0), new TimeOnly(7, 0));
        store.Save(overnight);
        Check(new PlaybackWindowStore(dir).Load() == overnight, "Overnight rule was not preserved.");
        store.Save(null);
        Check(new PlaybackWindowStore(dir).Load() is null, "Disabled rule became active again.");
    }),
    ("Playback hours do not overwrite a future rule file", dir =>
    {
        string path = Path.Combine(dir, "preview-hours.json");
        const string future = """{"Schema":999,"Enabled":true,"StartMinute":60,"EndMinute":500}""";
        File.WriteAllText(path, future);
        var store = new PlaybackWindowStore(dir);
        Throws<InvalidDataException>(() => store.Load());
        Throws<InvalidDataException>(() => store.Save(null));
        Check(File.ReadAllText(path) == future, "Future playback schedule was overwritten.");
    }),
    ("Wallpaper only replaces a different background after a separate current-state confirmation", dir =>
    {
        string previous = Path.Combine(dir, "current.png"), intended = Path.Combine(dir, "applied.png");
        string other = Path.Combine(dir, "different.png"), newer = Path.Combine(dir, "newer.png");
        File.WriteAllBytes(previous, MakePng());
        File.WriteAllBytes(intended, MakePng(red: 72));
        File.WriteAllBytes(other, MakePng(red: 50));
        File.WriteAllBytes(newer, MakePng(red: 63));
        var undo = new WallpaperUndoStore(Path.Combine(dir, "rollback"));
        var desktop = new WallpaperDesktopFixture(previous, undo);
        var transaction = new WallpaperTransaction(desktop, undo);
        Check(transaction.Apply(desktop.State, intended) == WallpaperOperation.Applied, "Setup did not apply.");
        desktop.State = desktop.State with { Path=other };
        var firstConfirmation = desktop.State;
        Check(transaction.Restore() == WallpaperOperation.ExternalChange && desktop.Writes == 1, "The default command ignored another background.");
        desktop.State = desktop.State with { Path=newer };
        Check(transaction.RestoreAfterConfirmation(firstConfirmation) == WallpaperOperation.Stale && desktop.Writes == 1,
            "An old confirmation overwrote a newer background.");
        Check(transaction.RestoreAfterConfirmation(desktop.State) == WallpaperOperation.Restored && desktop.State.Path == previous &&
            desktop.Writes == 2 && undo.Read() is null, "Explicit confirmed snapshot restore failed.");
    }),
    ("Wallpaper draft assignments stay tied to display identity rather than list order", dir =>
    {
        string first = "wall-one--" + new string('a',64) + ".png";
        string second = "wall-two--" + new string('b',64) + ".png";
        var store = new WallpaperAssignmentStore(dir);
        store.Set("display-B", second);
        store.Set("display-A", first);
        var saved = new WallpaperAssignmentStore(dir).Load();
        Check(saved.Single(x => x.DisplayId == "display-A").FileName == first && saved.Single(x => x.DisplayId == "display-B").FileName == second,
            "Plan assigned images according to enumeration order.");
        Throws<InvalidDataException>(() => store.Set("@nexora-span", first));
        Throws<InvalidDataException>(() => store.Set("display-C", "../photo.png"));
        Throws<InvalidDataException>(() => store.RemoveDetached(Array.Empty<string>()));
        Check(store.Load().Length == 2, "Invalid command damaged the plan.");
        store.RemoveDetached(["display-B"]);
        Check(store.Load() is [{ DisplayId:"display-B" }], "Explicit removal did not retain the active display.");
    }),
    ("Wallpaper draft preserves unsupported schemas and refuses to overwrite", dir =>
    {
        string path = Path.Combine(dir, "wallpaper-plan.json");
        const string future = """{"Schema":999,"Assignments":[]}""";
        File.WriteAllText(path, future);
        var store = new WallpaperAssignmentStore(dir);
        Throws<InvalidDataException>(() => store.Set("display-A", null));
        Check(File.ReadAllText(path) == future, "Future wallpaper plan changed.");
    }),
    ("Multi-screen wallpaper saves every changed baseline before the first write", dir =>
    {
        var (native, store, targets) = BatchFixture(dir);
        var operation = new WallpaperBatchTransaction(native, store);
        Check(operation.Apply(targets) == WallpaperBatchStatus.Applied, "Batch did not apply.");
        Check(native.Writes.Count == 2 && native.AllReadyBeforeFirstWrite && store.Read() is not null,
            "A display was written before all baselines were durable.");
        var result = operation.RestoreAvailable();
        Check(result == new WallpaperBatchRecovery(2, 0) && store.Read() is null, "Both wallpapers were not restored.");
        Check(targets.All(t => native.Read(t.Existing.DisplayId)?.Path == t.Existing.Path), "Restored images did not match their source screens.");
    }),
    ("Multi-screen wallpaper preserves the journal after a partial native failure and restores connected screens", dir =>
    {
        var (native, store, targets) = BatchFixture(dir);
        native.FailAfterDisplay = "screen-A";
        var operation = new WallpaperBatchTransaction(native, store);
        Throws<InvalidOperationException>(() => operation.Apply(targets));
        Check(native.Writes.Count == 1 && native.AllReadyBeforeFirstWrite && store.Read() is not null,
            "Failed write discarded a required snapshot or wrote another display.");
        native.FailAfterDisplay = null;
        native.Detached.Add("screen-B");
        var first = operation.RestoreAvailable();
        Check(first == new WallpaperBatchRecovery(1, 1) && store.Read() is not null, "Detached screen's state was discarded.");
        native.Detached.Clear();
        var last = operation.RestoreAvailable();
        Check(last == new WallpaperBatchRecovery(1, 0) && store.Read() is null, "Reattached display could not finish recovery.");
    }),
    ("Multi-screen wallpaper does not start with stale topology and does not overwrite external edits", dir =>
    {
        var (native, store, targets) = BatchFixture(dir);
        var operation = new WallpaperBatchTransaction(native, store);
        native.Detached.Add("screen-B");
        Check(operation.Apply(targets) == WallpaperBatchStatus.Stale && native.Writes.Count == 0 && store.Read() is null,
            "A stale topology changed the desktop.");
        native.Detached.Clear();
        Check(operation.Apply(targets) == WallpaperBatchStatus.Applied, "Could not apply the refreshed plan.");
        string extra = Path.Combine(dir, "outside-change.png");
        File.WriteAllBytes(extra, MakePng(red: 99));
        native.States["screen-A"] = new("screen-A", extra, true);
        var attempt = operation.RestoreAvailable();
        Check(attempt == new WallpaperBatchRecovery(1, 1) && native.Read("screen-A")?.Path == extra &&
            native.Writes.Count == 3 && store.Read() is not null, "Recovery overwrote a third-party change.");
    }),
    ("Multi-screen restore keeps an in-place replacement and restores the other screen", dir =>
    {
        var (native, store, targets) = BatchFixture(dir);
        var operation = new WallpaperBatchTransaction(native, store);
        Check(operation.Apply(targets) == WallpaperBatchStatus.Applied, "Setup did not apply.");
        string modified = targets[0].ProposedPath;
        var replacement = MakePng(red: 177);
        File.WriteAllBytes(modified, replacement);
        Check(operation.RestoreAvailable() == new WallpaperBatchRecovery(1, 1) &&
            native.States["screen-A"].Path == modified && File.ReadAllBytes(modified).SequenceEqual(replacement) &&
            native.States["screen-B"].Path == targets[1].Existing.Path && native.Writes.Count == 3 && store.Read() is not null,
            "An in-place replacement prevented the other screen restoring or lost its own snapshot.");
    }),
    ("Multi-screen wallpaper preparation failure never changes the desktop", dir =>
    {
        var (native, store, targets) = BatchFixture(dir);
        File.WriteAllText(targets[1].Existing.Path!, "not a supported image");
        Throws<InvalidDataException>(() => new WallpaperBatchTransaction(native, store).Apply(targets));
        Check(native.Writes.Count == 0 && store.Read() is null, "A failed baseline changed the desktop or left a staged marker.");
    }),
    ("Multi-screen explicit recovery writes only the freshly acknowledged display", dir =>
    {
        var (native, store, targets) = BatchFixture(dir);
        var operation = new WallpaperBatchTransaction(native, store);
        Check(operation.Apply(targets) == WallpaperBatchStatus.Applied, "Setup did not apply.");
        string one = Path.Combine(dir, "manual-first.png"), two = Path.Combine(dir, "manual-second.png");
        File.WriteAllBytes(one, MakePng(red: 87));
        File.WriteAllBytes(two, MakePng(red: 88));
        native.States["screen-A"] = new("screen-A", one, true);
        var stale = native.States["screen-A"];
        native.States["screen-A"] = new("screen-A", two, true);
        string? otherDisplay = native.Read("screen-B")?.Path;
        Check(operation.RestoreConfirmedDisplay(stale) == WallpaperOperation.Stale && native.Writes.Count == 2,
            "An old confirmation overwrote a newer wallpaper.");
        Check(operation.RestoreConfirmedDisplay(native.States["screen-A"]) == WallpaperOperation.Restored &&
            native.States["screen-A"].Path == targets[0].Existing.Path && native.Read("screen-B")?.Path == otherDisplay &&
            store.Read() is not null, "Manual recovery affected another display or discarded its snapshot.");
        Check(operation.RestoreAvailable() == new WallpaperBatchRecovery(1, 0), "Remaining snapshot could not finish normally.");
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

static byte[] MakePng(int width = 1, int height = 1, bool animated = false, byte red = 73)
{
    using var file = new MemoryStream();
    file.Write([137, 80, 78, 71, 13, 10, 26, 10]);
    var header = new byte[13];
    System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, width);
    System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
    header[8] = 8;
    header[9] = 6;
    WritePngChunk(file, "IHDR"u8, header);
    if (animated) WritePngChunk(file, "acTL"u8, [0, 0, 0, 2, 0, 0, 0, 0]);
    using var compressed = new MemoryStream();
    using (var deflate = new System.IO.Compression.ZLibStream(compressed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        deflate.Write([0, red, 81, 93, 255]);
    WritePngChunk(file, "IDAT"u8, compressed.ToArray());
    WritePngChunk(file, "IEND"u8, []);
    return file.ToArray();
}

static void WritePngChunk(Stream stream, ReadOnlySpan<byte> kind, byte[] payload)
{
    Span<byte> word = stackalloc byte[4];
    System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(word, payload.Length);
    stream.Write(word);
    stream.Write(kind);
    stream.Write(payload);
    uint check = uint.MaxValue;
    foreach (byte value in kind.ToArray().Concat(payload))
    {
        check ^= value;
        for (int bit = 0; bit < 8; bit++)
            check = (check >> 1) ^ ((check & 1) == 1 ? 0xedb88320u : 0u);
    }
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(word, ~check);
    stream.Write(word);
}

static byte[] MakeGif(int frames)
{
    byte[] header = [71, 73, 70, 56, 57, 97, 1, 0, 1, 0, 128, 0, 0, 0, 0, 0, 255, 255, 255];
    byte[] frame = [33, 249, 4, 0, 0, 0, 0, 0, 44, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 68, 1, 0];
    using var file = new MemoryStream();
    file.Write(header);
    for (int i = 0; i < frames; i++) file.Write(frame);
    file.WriteByte(59);
    return file.ToArray();
}

// Structural fixture, deliberately not a decodable H.264 video.
static byte[] MakeMp4Structure(uint delta = 1000, bool external = false, bool wrongOffset = false)
{
    byte[] ftyp = Box("ftyp", "isom"u8.ToArray(), Word(0), "isom"u8.ToArray());
    byte[] mdat = Box("mdat", new byte[60]);
    uint offset = wrongOffset ? 3u : (uint)ftyp.Length + 8;
    var description = new byte[78];
    description[7] = 1;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(description.AsSpan(24), 640);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(description.AsSpan(26), 360);
    byte[] video = Box("avc1", description, Box("avcC", [1, 100, 0, 31, 255, 225, 0]));
    byte[] reference = external ? Box("url ", Word(0), "https://invalid.example/"u8.ToArray()) : Box("url ", Word(1));
    byte[] timing = Box("stts", Word(0), Word(1), Word(30), Word(delta));
    byte[] samples = Box("stbl", Box("stsd", Word(0), Word(1), video), timing,
        Box("stsz", Word(0), Word(2), Word(30)), Box("stco", Word(0), Word(1), Word(offset)),
        Box("stsc", Word(0), Word(1), Word(1), Word(30), Word(1)));
    byte[] minf = Box("minf", Box("dinf", Box("dref", Word(0), Word(1), reference)), samples);
    byte[] mdia = Box("mdia", Box("mdhd", new byte[12], Word(30000), Word(30000)),
        Box("hdlr", new byte[8], "vide"u8.ToArray()), minf);
    byte[] moov = Box("moov", Box("mvhd", new byte[12], Word(30000), Word(30000)), Box("trak", mdia));
    return [.. ftyp, .. mdat, .. moov];

    static byte[] Box(string type, params byte[][] pieces) => [
        .. Word((uint)(8 + pieces.Sum(x => x.Length))),
        .. System.Text.Encoding.ASCII.GetBytes(type),
        .. pieces.SelectMany(x => x)
    ];

    static byte[] Word(uint value)
    {
        var bytes = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }
}

static (BatchDesktopFixture Native, WallpaperBatchStore Store, WallpaperBatchTarget[] Targets) BatchFixture(string dir)
{
    var store = new WallpaperBatchStore(Path.Combine(dir, "batch"));
    var native = new BatchDesktopFixture(store);
    var targets = new List<WallpaperBatchTarget>();
    for (int i = 0; i < 2; i++)
    {
        string id = i == 0 ? "screen-A" : "screen-B";
        string before = Path.Combine(dir, $"before-{i}.png");
        string after = Path.Combine(dir, $"after-{i}.png");
        File.WriteAllBytes(before, MakePng(red: (byte)i));
        File.WriteAllBytes(after, MakePng(red: (byte)(100 + i)));
        var state = new DesktopWallpaperState(id, before, true);
        native.States.Add(id, state);
        targets.Add(new(state, after));
    }
    return (native, store, targets.ToArray());
}

sealed class BatchDesktopFixture(WallpaperBatchStore store) : IWallpaperBatchDesktop
{
    public Dictionary<string, DesktopWallpaperState> States { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Detached { get; } = new(StringComparer.Ordinal);
    public List<string> Writes { get; } = [];
    public string? FailAfterDisplay { get; set; }
    public bool AllReadyBeforeFirstWrite { get; private set; }

    public string[] ActiveDisplayIds() => States.Keys.Where(id => !Detached.Contains(id)).ToArray();
    public DesktopWallpaperState? Read(string displayId) =>
        !Detached.Contains(displayId) && States.TryGetValue(displayId, out var value) ? value : null;

    public void Set(string displayId, string localPath)
    {
        if (Writes.Count == 0)
        {
            var batch = store.Read();
            AllReadyBeforeFirstWrite = batch is { Displays.Length: 2 } &&
                batch.Displays.All(id => store.ForDisplay(batch, id).Read() is not null);
        }
        Writes.Add(displayId);
        States[displayId] = new(displayId, localPath, true);
        if (displayId == FailAfterDisplay) throw new InvalidOperationException("Synthetic failure after the first native write.");
    }
}

sealed class WallpaperDesktopFixture(string source, WallpaperUndoStore undo) : IWallpaperDesktop
{
    public DesktopWallpaperState State { get; set; } = new("display-fixture", source, true);
    public bool FailAfterWrite { get; set; }
    public bool BackupExistedBeforeWrite { get; private set; }
    public int Writes { get; private set; }

    public DesktopWallpaperState? Read(string displayId) => displayId == State.DisplayId ? State : null;

    public void Set(string displayId, string localPath)
    {
        Writes++;
        var record = undo.Read();
        BackupExistedBeforeWrite = record is not null && File.Exists(undo.GetVerifiedBackup(record));
        State = new(displayId, localPath, true);
        if (FailAfterWrite) throw new InvalidOperationException("Simulated failure after mutation.");
    }
}
