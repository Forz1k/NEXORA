using Nexora.Core;

var tests = new (string Name, Action<string> Run)[]
{
    ("Offline RGB palettes bound brightness and never confuse case with peripherals", _ =>
    {
        var keyboard = RgbPalettePreview.Get(RgbPreviewProfile.NorthernLights, RgbPreviewGroup.Peripherals, RgbPreviewZone.Keyboard, 50);
        Check(keyboard.InGroup && keyboard.Color.Hex == "#397370", "keyboard swatch was scaled incorrectly");
        var excluded = RgbPalettePreview.Get(RgbPreviewProfile.Sunset, RgbPreviewGroup.Peripherals, RgbPreviewZone.Case, 100);
        Check(!excluded.InGroup && excluded.Color == default, "outside zone was included");
        Check(RgbPalettePreview.Get(RgbPreviewProfile.Focus, RgbPreviewGroup.Case, RgbPreviewZone.Case, 1000).Color.Hex == "#D57643" &&
            RgbPalettePreview.Get(RgbPreviewProfile.Frost, RgbPreviewGroup.All, RgbPreviewZone.Mouse, -5).Color == default &&
            RgbPalettePreview.Get(RgbPreviewProfile.Blackout, RgbPreviewGroup.All, RgbPreviewZone.Keyboard, 100).Color == default,
            "brightness and blackout limits were not enforced");
        Check(!RgbPalettePreview.Get((RgbPreviewProfile)100, RgbPreviewGroup.All, RgbPreviewZone.Mouse, 100).InGroup,
            "unknown palette defaulted to a live-looking color");
    }),
    ("OpenRGB read-only count accepts bounded frames and rejects malformed ones", _ =>
    {
        var request = OpenRgbLocalProbe.CreateCountRequest();
        Check(request.AsSpan(0, 4).SequenceEqual("ORGB"u8) && request.Skip(4).All(b => b == 0),
            "request attempted something other than a controller count");
        byte[] Notice() { byte[] h = [.. request]; h[8] = 100; return h; }
        byte[] Count(byte value) { byte[] h = [.. request, value, 0, 0, 0]; h[12] = 4; return h; }
        uint Read(byte[] data) => OpenRgbLocalProbe.ReadControllerCountAsync(new MemoryStream(data), CancellationToken.None)
            .GetAwaiter().GetResult();
        Check(Read(Count(0)) == 0 && Read([.. Notice(), .. Count(12)]) == 12, "valid count or notice was mishandled");
        var bad = Count(5); bad[12] = 255;
        try { Read(bad); throw new Exception("accepted oversized length"); } catch (InvalidDataException) { }
        var tooMany = Count(0); tooMany[17] = 2;
        try { Read(tooMany); throw new Exception("accepted excessive count"); } catch (InvalidDataException) { }
        try { Read(Count(1)[..18]); throw new Exception("accepted truncated count"); } catch (EndOfStreamException) { }
        try { Read([.. Notice(), .. Notice(), .. Notice(), .. Count(3)]); throw new Exception("accepted notice flood"); }
        catch (InvalidDataException) { }
    }),
    ("OpenRGB inventory negotiates on a real loopback fixture and drops stale or legacy details", _ =>
    {
        foreach (var scenario in new[] { "native-v6", "unknown-type", "changed-list", "legacy" })
            ExerciseLoopback(scenario).GetAwaiter().GetResult();

        static async Task ExerciseLoopback(string scenario)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            async Task SimulateSdk()
            {
                using (var client = await listener.AcceptTcpClientAsync(timeout.Token))
                using (var wire = client.GetStream())
                {
                    await ExpectRequest(wire, 40, 0, 5, timeout.Token);
                    if (scenario != "legacy")
                    {
                        await wire.WriteAsync(Reply(40, [6, 0, 0, 0]), timeout.Token);
                        await ExpectRequest(wire, 0, 0, null, timeout.Token);
                        await wire.WriteAsync(Reply(0, [1, 0, 0, 0]), timeout.Token);
                        await ExpectRequest(wire, 1, 0, 5, timeout.Token);
                        if (scenario == "changed-list")
                        {
                            await wire.WriteAsync(Reply(100, []), timeout.Token);
                        }
                        else
                        {
                            byte[] name = System.Text.Encoding.UTF8.GetBytes("Test\u202e RGB\0");
                            byte[] vendor = System.Text.Encoding.UTF8.GetBytes("Fixture\0");
                            byte[] body = [0, 0, 0, 0, 0, 0, 0, 0, (byte)name.Length, 0, .. name,
                                (byte)vendor.Length, 0, .. vendor, 0, 0, 0, 0];
                            body[0] = (byte)body.Length;
                            body[4] = scenario == "unknown-type" ? (byte)255 : (byte)6;
                            byte[] frame = Reply(1, body);
                            await wire.WriteAsync(frame.AsMemory(0, 7), timeout.Token);
                            await wire.WriteAsync(frame.AsMemory(7), timeout.Token);
                        }
                        return;
                    }
                    // Old SDK ignores a protocol request. Closing is enough to mark it unconfirmed.
                }
                using var legacy = await listener.AcceptTcpClientAsync(timeout.Token);
                using var legacyWire = legacy.GetStream();
                await ExpectRequest(legacyWire, 0, 0, null, timeout.Token);
                await legacyWire.WriteAsync(Reply(0, [3, 0, 0, 0]), timeout.Token);
            }

            Task server = SimulateSdk();
            var actual = await OpenRgbLocalProbe.CheckLoopbackAsync(port, timeout.Token);
            await server;
            switch (scenario)
            {
                case "native-v6":
                    Check(actual is { Status: OpenRgbCheckStatus.Connected, ServerProtocol: 6, ControllerCount: 1, SummariesComplete: true } &&
                        actual.Summaries is [{ Name: "Test RGB", Vendor: "Fixture", Kind: OpenRgbControllerKind.Mouse }],
                        "known SDK device category was not read or metadata was incorrect");
                    break;
                case "unknown-type":
                    Check(actual.Summaries is [{ Kind: OpenRgbControllerKind.Unknown }],
                        "unknown category was guessed or dropped the remaining metadata");
                    break;
                case "changed-list":
                    Check(actual is { Status: OpenRgbCheckStatus.Connected, ControllerCount: 1, Summaries: null },
                        "a changing list was used for details");
                    break;
                default:
                    Check(actual is { Status: OpenRgbCheckStatus.Connected, ControllerCount: 3, ServerProtocol: null, Summaries: null },
                        "legacy fallback inferred unsupported compatibility");
                    break;
            }
        }

        static byte[] Reply(byte command, byte[] body)
        {
            byte[] header = OpenRgbLocalProbe.CreateCountRequest();
            header[8] = command;
            header[12] = (byte)body.Length;
            return [.. header, .. body];
        }

        static async Task ExpectRequest(Stream wire, byte command, byte device, byte? argument, CancellationToken token)
        {
            byte[] expected = OpenRgbLocalProbe.CreateCountRequest();
            expected[4] = device;
            expected[8] = command;
            if (argument is byte value) { expected[12] = 4; expected = [.. expected, value, 0, 0, 0]; }
            byte[] raw = new byte[expected.Length];
            await wire.ReadExactlyAsync(raw, token);
            Check(raw.AsSpan().SequenceEqual(expected), "SDK fixture received an unexpected or non-read-only operation");
        }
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
