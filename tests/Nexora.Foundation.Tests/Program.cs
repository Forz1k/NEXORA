using Nexora.Core;

var tests = new (string Name, Action<string> Run)[]
{
    ("Winter backdrop scales within a pixel budget and keeps snow alpha smooth", _ =>
    {
        Check(WinterBackdropBudget.PixelSize(450, 218, 1.5, 1.5) == (675, 327) &&
            WinterBackdropBudget.PixelSize(437.2, 218, 1.25, 1.25) == (547, 273), "DPI conversion lost pixel coverage");
        Check(WinterBackdropBudget.PixelSize(1200, 800, 2, 2) is null &&
            WinterBackdropBudget.PixelSize(1000, 1000, 2, 1) is null &&
            WinterBackdropBudget.PixelSize(1, 1, double.NaN, 1) is null, "cache exceeded a safe bound");
        Check(WinterBackdropBudget.OpacityIndex(-0.2) == 0 && WinterBackdropBudget.OpacityIndex(double.PositiveInfinity) == 0 &&
            WinterBackdropBudget.OpacityIndex(1) == 63 && WinterBackdropBudget.OpacityIndex(0.75) == 47,
            "snow opacity can escape its palette");
    }),
    ("Effect preview never animates while hidden, minimized, restricted or reduced-motion", _ =>
    {
        Check(EffectsPreviewMotion.Allows(true, false, false, true, false, false, false), "healthy visible preview refused");
        Check(!EffectsPreviewMotion.Allows(false, false, false, true, false, false, false) &&
            !EffectsPreviewMotion.Allows(true, true, false, true, false, false, false) &&
            !EffectsPreviewMotion.Allows(true, false, true, true, false, false, false) &&
            !EffectsPreviewMotion.Allows(true, false, false, false, false, false, false) &&
            !EffectsPreviewMotion.Allows(true, false, false, true, true, false, false) &&
            !EffectsPreviewMotion.Allows(true, false, false, true, false, true, false) &&
            !EffectsPreviewMotion.Allows(true, false, false, true, false, false, true), "guard did not stop movement");
    }),
    ("Gradient motion is deterministic, bounded and loops without jumping", _ =>
    {
        int cycle = EffectsPreviewMotion.CycleMilliseconds;
        Check(EffectsPreviewMotion.GradientCenter(0) == EffectsPreviewMotion.GradientCenter(-1) &&
            EffectsPreviewMotion.GradientCenter(cycle) == EffectsPreviewMotion.GradientCenter(0), "loop reset changed the center");
        Check(Math.Abs(EffectsPreviewMotion.GradientCenter(cycle / 4) - 0.66) < 0.0001 &&
            Math.Abs(EffectsPreviewMotion.GradientCenter(3 * cycle / 4) - 0.34) < 0.0001 &&
            EffectsPreviewMotion.GradientCenter(long.MaxValue) is > 0.33 and < 0.67 &&
            EffectsPreviewMotion.FrameIntervalMilliseconds == 50, "gradient traveled outside its expected range");
    }),
    ("Atmosphere particles stay bounded, deterministic and phase continuous", _ =>
    {
        for (int i = 0; i < EffectsAtmosphere.ParticleCount; i++)
        {
            var start = EffectsAtmosphere.Particle(i, 0);
            Check(start == EffectsAtmosphere.Particle(i, 24_000) && start == EffectsAtmosphere.Particle(i, -1), "particle loop jumped");
            var next = EffectsAtmosphere.Particle(i, 500);
            Check(start != next && start.Depth == i % 3, "particle did not preserve its depth while moving");
            var edge = EffectsAtmosphere.Particle(i, long.MaxValue);
            Check(edge.X is >= 0 and <= 1 && edge.Y is >= 0 and <= 1 && edge.Radius is > 0 and < 2, "particle exceeded its viewport");
        }
    }),
    ("Holiday snow wraps invisibly and garland never switches off", _ =>
    {
        Check(HolidayEffectsMotion.Snowflake(0, 0).Opacity == 0 &&
            HolidayEffectsMotion.Snowflake(0, 34_999).Opacity < 0.01 &&
            HolidayEffectsMotion.Snowflake(0, 35_000) == HolidayEffectsMotion.Snowflake(0, 0),
            "snow popped on wrap");
        for (int i = 0; i < HolidayEffectsMotion.SnowCount; i++)
        {
            var f = HolidayEffectsMotion.Snowflake(i, long.MaxValue);
            Check(f.X is >= 0 and <= 1 && f.Y is >= 0 and < 1 &&
                f.Opacity is >= 0 and <= 0.75, "snow exceeded its scene limits");
        }
        for (int i = 0; i < HolidayEffectsMotion.BulbCount; i++)
        {
            Check(HolidayEffectsMotion.GarlandGlow(i, 0) == HolidayEffectsMotion.GarlandGlow(i, 5_600), "garland loop jumped");
            for (int ms = 0; ms < 5_600; ms += 73)
                Check(HolidayEffectsMotion.GarlandGlow(i, ms) is >= 0.63 and <= 0.95, "garland flashed off or exceeded its range");
        }
    }),
    ("Effect parallax is local, bounded and returns to neutral", _ =>
    {
        var normalized = EffectsParallax.Pointer(80, 20, 100, 100);
        Check(Math.Abs(normalized.X - 0.6) < 0.0001 && Math.Abs(normalized.Y + 0.6) < 0.0001,
            "normalized pointer position was wrong");
        Check(EffectsParallax.Pointer(105, 50, 100, 100) == default &&
            EffectsParallax.Pointer(2, 1, 0, 0) == default &&
            EffectsParallax.Pointer(double.NaN, 1, 80, 100) == default, "outside or invalid position was accepted");
        var target = new EffectsOffset(1, -1);
        var frame = EffectsParallax.Step(default, target);
        Check(frame.X is > 0 and < 1 && frame.Y is < 0 and > -1, "initial response did not ease");
        for (int i = 0; i < 50; i++) frame = EffectsParallax.Step(frame, default);
        Check(frame == default && EffectsParallax.Amplitude(0) < EffectsParallax.Amplitude(2), "depth or return to center failed");
    }),
    ("Cursor glow ignores invalid points, bounds retention, fades and clears", _ =>
    {
        var trail = new EffectsCursorTrail();
        Span<EffectsTrailGlow> samples = stackalloc EffectsTrailGlow[EffectsCursorTrail.Capacity];
        trail.Add(-1, 1, 100, 100, 0);
        trail.Add(double.NaN, 1, 100, 100, 0);
        trail.Add(1, 1, double.PositiveInfinity, 100, 0);
        Check(trail.CopyVisible(0, samples) == 0, "accepted invalid pointer input");
        trail.Add(30, 50, 100, 100, 0);
        trail.Add(60, 50, 100, 100, 1);
        Check(trail.CopyVisible(210, samples) == 1 && samples[0] == new EffectsTrailGlow(0.3, 0.5, 0.25),
            "sampling or fading was incorrect");
        Check(trail.CopyVisible(420, samples) == 0, "expired point stayed visible");
        for (int i = 1; i <= 20; i++) trail.Add(i, 50, 100, 100, i * 30);
        Check(trail.CopyVisible(600, samples) == EffectsCursorTrail.Capacity && samples[^1] == new EffectsTrailGlow(0.2, 0.5, 1),
            "trail storage or point ordering was not bounded");
        Check(trail.CopyVisible(591, samples) == EffectsCursorTrail.Capacity - 1 &&
            trail.CopyVisible(600, samples) == EffectsCursorTrail.Capacity, "a prior render discarded a new point");
        trail.Clear();
        Check(trail.CopyVisible(600, samples) == 0, "clear kept pointer points");
    }),
    ("Audio glow smooths bounded peaks and returns to silence", _ =>
    {
        Check(EffectsAudioEnvelope.Step(0, 0.019, 100) == 0 &&
            EffectsAudioEnvelope.Step(double.NaN, double.PositiveInfinity, 100) == 0, "noise or invalid input caused glow");
        var fast = EffectsAudioEnvelope.Step(0, 1, 200);
        var split = EffectsAudioEnvelope.Step(EffectsAudioEnvelope.Step(0, 1, 125), 1, 75);
        Check(fast is > 0.8 and < 1 && Math.Abs(split - fast) < 0.00001, "attack depended on frame pacing");
        var silence = EffectsAudioEnvelope.Step(fast, -1, 100);
        Check(silence is > 0.5 and < 0.8, "release did not ease");
        for (int i = 0; i < 30; i++) silence = EffectsAudioEnvelope.Step(silence, 0, 80);
        Check(silence == 0, "silence left visible glow");
    }),
    ("Desktop effects honor shell interruption and require monitor-sized client coverage", _ =>
    {
        for (int state = 0; state <= 8; state++)
            Check(DesktopEffectGate.ShellPermitsEffects(0, state) == (state is 5 or 6 or 7), "unexpected shell state decision");
        Check(!DesktopEffectGate.ShellPermitsEffects(-1, 5), "failed shell query allowed effects");
        Check(DesktopEffectGate.Evaluate(true, true, 42, 42, true, interrupted: true) == DesktopEffectGateResult.Hidden &&
            DesktopEffectGate.Evaluate(true, true, 42, 42, false, interrupted: true) == DesktopEffectGateResult.Retire,
            "interruption did not hide the layer or overrode monitor loss");
        Check(DesktopEffectGate.ClientCoversMonitor(-1920, 0, 0, 1080, -1920, 0, 0, 1080) &&
            DesktopEffectGate.ClientCoversMonitor(-1920, 2, 0, 1081, -1920, 0, 0, 1080),
            "coverage missed a negative-origin monitor or pixel rounding");
        Check(!DesktopEffectGate.ClientCoversMonitor(0, 30, 1920, 1040, 0, 0, 1920, 1080) &&
            !DesktopEffectGate.ClientCoversMonitor(0, 0, 0, 0, 0, 0, 1920, 1080),
            "normal client area or empty rectangle was called fullscreen");
    }),
    ("Desktop effect anchors keep their original topology and handle negative coordinates", _ =>
    {
        var main = new DesktopMonitorLayout("main", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), true);
        var left = new DesktopMonitorLayout("left", new(-1600, -120, 0, 780), new(-1600, -120, 0, 740), false);
        var anchor = DesktopEffectDisplayAnchor.TryCreate("left", new[] { main, left }) ?? throw new Exception("no anchor");
        Check(anchor.Selected == left && anchor.Matches(new[] { left, main }), "enumeration reorder moved the anchor");
        Check(!anchor.Matches(new[] { main }) && !anchor.Matches(new[] { main, main }) &&
            !anchor.Matches(new[] { main, left with { WorkArea = left.WorkArea with { Bottom = 728 } } }),
            "missing, duplicate or resized work area kept the layer alive");
        Check(DesktopEffectDisplayAnchor.TryCreate("new", new[] { main, left }) is null &&
            DesktopEffectDisplayAnchor.TryCreate("left", new[] { main, left, left with { Name = "LEFT" } }) is null,
            "fallback or ambiguous display was admitted");
        Check(DesktopEffectDisplayAnchor.Placement(left.WorkArea) == new DesktopPixelRect(-440, 570, -20, 720) &&
            DesktopEffectDisplayAnchor.Placement(new(0, 0, 219, 180)) is null,
            "placement exceeded the intended work area or accepted a tiny display");
    }),
    ("Native focus witness requires a stable non-desktop window and separates Explorer UI", _ =>
    {
        var proof = new DesktopEffectFocusWitness();
        proof.Observe(0, true, false, false, false);
        proof.Observe(0, true, false, false, false);
        proof.Observe(9, false, false, false, false);
        proof.Observe(9, false, false, false, false);
        Check(!proof.StableNonDesktopObserved, "missing or unverified handles passed");
        proof.Observe(42, true, true, true, true);
        proof.Observe(43, true, false, true, false);
        proof.Observe(43, true, false, true, false);
        Check(proof.HiddenWithStableNonDesktop && !proof.HiddenWithStableApplication, "Explorer UI was counted as an app");
        proof.Observe(44, true, false, false, false);
        proof.Observe(45, true, false, false, true);
        proof.Observe(45, true, false, false, true);
        Check(proof.StableApplicationObserved && !proof.HiddenWithStableApplication, "a visible layer passed the switch test");
        proof.Observe(45, true, false, false, false);
        Check(proof.HiddenWithStableApplication, "stable app focus with a hidden layer was not recorded");
    }),
    ("CPU measurement never reports an uncorroborated zero as load", _ =>
    {
        var measured = EffectsCpuMeasurement.Evaluate(TimeSpan.TicksPerSecond, 123, 10, 4, true);
        Check(measured.Status == "process-time-and-cycle-progress" &&
            Math.Abs((measured.OneLogicalCorePercent ?? double.NaN) - 10) < 1e-8 &&
            Math.Abs((measured.AllLogicalCoresPercent ?? double.NaN) - 2.5) < 1e-8,
            "process load was misnormalized");
        var zero = EffectsCpuMeasurement.Evaluate(0, 123, 10, 4, true);
        Check(zero is { Status: "cycles-without-reported-time", AllLogicalCoresPercent: null }, "zero discarded cycle progress");
        Check(EffectsCpuMeasurement.Evaluate(0, 0, 10, 4, true).AllLogicalCoresPercent is null &&
            EffectsCpuMeasurement.Evaluate(TimeSpan.TicksPerSecond, 0, 10, 4, true).AllLogicalCoresPercent is null &&
            EffectsCpuMeasurement.Evaluate(TimeSpan.TicksPerSecond, null, 10, 4, true).Status == "process-time-only",
            "counter disagreement or absence was not marked");
        Check(EffectsCpuMeasurement.Evaluate(1, 0, 0, 4, true).Status == "unavailable" &&
            EffectsCpuMeasurement.Evaluate(TimeSpan.TicksPerSecond * 5, 1, 1, 4, true).Status == "counter-out-of-range",
            "impossible observations passed");
    }),
    ("Effect quality caps update rates and preserves bounded independent particle seeds", _ =>
    {
        var economy = EffectsQuality.FromSelection(0);
        var balanced = EffectsQuality.FromSelection(1);
        var smooth = EffectsQuality.FromSelection(2);
        Check(economy.UpdateLimit == 15 && balanced.UpdateLimit == 20 && smooth.UpdateLimit == 30, "unexpected update limits");
        Check(economy.Interval >= TimeSpan.FromSeconds(1d / 15) && smooth.Interval >= TimeSpan.FromSeconds(1d / 30),
            "interval exceeded the configured ceiling");
        Check(EffectsQuality.FromSelection(-1) == balanced && economy.Snowflakes == 27 && balanced.Snowflakes == 54 &&
            economy.AtmosphereParticles < balanced.AtmosphereParticles && smooth.AtmosphereParticles == balanced.AtmosphereParticles,
            "quality changed the intended density");
        var seeds = Enumerable.Range(0, economy.Snowflakes)
            .Select(i => EffectsQuality.SampleIndex(i, economy.Snowflakes, HolidayEffectsMotion.SnowCount)).ToArray();
        Check(seeds.Distinct().Count() == economy.Snowflakes && seeds[0] == 0 &&
            seeds[^1] >= 49 && seeds[^1] < HolidayEffectsMotion.SnowCount, "economy mode clustered or exceeded the seeds");
    }),
    ("Effect frame pacing compensates for late dispatcher ticks and never catches up in a burst", _ =>
    {
        foreach (int i in new[] { 0, 1, 2 })
        {
            var quality = EffectsQuality.FromSelection(i);
            var clock = new EffectsFrameClock();
            clock.Reset(TimeSpan.Zero, quality.Interval);
            int count = 0;
            for (int tick = 1; tick <= 384; tick++)
                if (clock.TryAdvance(TimeSpan.FromTicks(156250L * tick))) count++;
            Check(Math.Abs(count - 6 * quality.UpdateLimit) <= 1, "late dispatcher ticks accumulated drift");
        }
        var burst = new EffectsFrameClock();
        burst.Reset(TimeSpan.Zero, TimeSpan.FromMilliseconds(50));
        var delayed = TimeSpan.FromMilliseconds(165);
        Check(burst.TryAdvance(delayed) && !burst.TryAdvance(delayed) &&
            burst.DelayFrom(delayed) == TimeSpan.FromMilliseconds(35), "missed slots were replayed or moved");
        burst.Reset(delayed, TimeSpan.FromMilliseconds(25));
        Check(!burst.TryAdvance(TimeSpan.FromMilliseconds(189)) && burst.TryAdvance(TimeSpan.FromMilliseconds(190)),
            "quality change did not rebase its cadence");
    }),
    ("Effect daily schedule switches at local time boundaries with a winter fallback at midnight", _ =>
    {
        int[] hours = [0, 5, 6, 11, 12, 17, 18, 23, 0];
        int[] expected = [3, 3, 1, 1, 2, 2, 0, 0, 3];
        Check(hours.Select(EffectsDailySchedule.PresetForHour).SequenceEqual(expected), "daily scene switch failed");
        bool refused = false;
        try { EffectsDailySchedule.PresetForHour(24); }
        catch (ArgumentOutOfRangeException) { refused = true; }
        Check(refused, "invalid local hour was accepted");
    }),
    ("Rain drops and ripples are bounded and fade across their wraps", _ =>
    {
        var before = RainSceneMotion.Drop(0, 2_499);
        var after = RainSceneMotion.Drop(0, 2_500);
        Check(before.Opacity < 0.001 && after.Opacity == 0 &&
            Math.Abs(RainSceneMotion.Drop(0, 500).Y - RainSceneMotion.Drop(0, 200).Y) > 0.1, "drop wrapped or froze visibly");
        Check(RainSceneMotion.Ripple(0, 0).Opacity == 0 &&
            RainSceneMotion.Ripple(0, 3_599).Opacity < 0.001 &&
            RainSceneMotion.Ripple(0, 1_000).Radius > RainSceneMotion.Ripple(0, 500).Radius, "ripple did not expand and fade");
        for (int i = 0; i < RainSceneMotion.DropCount; i++)
        {
            var d = RainSceneMotion.Drop(i, long.MaxValue);
            Check(d.X is >= 0 and <= 1 && d.Y is >= -0.071 and <= 1 &&
                d.Length is > 0 and < 0.1 && d.Opacity is >= 0 and <= 0.46, "rain exceeded scene limits");
        }
    }),
    ("Desktop effects fail closed unless exact desktop foreground and original monitor agree", _ =>
    {
        Check(DesktopEffectGate.Evaluate(true, true, 10, 10, true) == DesktopEffectGateResult.Visible, "desktop gate failed");
        Check(DesktopEffectGate.Evaluate(true, true, 10, 11, true) == DesktopEffectGateResult.Hidden &&
            DesktopEffectGate.Evaluate(false, true, 10, 10, true) == DesktopEffectGateResult.Hidden &&
            DesktopEffectGate.Evaluate(true, false, 10, 10, true) == DesktopEffectGateResult.Hidden &&
            DesktopEffectGate.Evaluate(true, true, 0, 0, true) == DesktopEffectGateResult.Hidden, "unsafe desktop gate allowed");
        Check(DesktopEffectGate.Evaluate(true, true, 10, 10, false) == DesktopEffectGateResult.Retire, "lost monitor could migrate effect");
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
