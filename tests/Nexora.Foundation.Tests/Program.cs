using System.Text.Json;
using Nexora.Core;

if(args is ["--qa-replay-long-receipt",var longReceipt])return LongFrameHistoryChecks.Replay(longReceipt);

if(args is ["--care-v9-browser-fixture",var fixtureRoot,var nonce])return CareV9Tests.ApplyOwnedBrowserFixture(fixtureRoot,nonce);

if(args is ["--qa-v16-game-recovery",var fixtureId,var phase])return GameProfileV16Checks.RunWorker(fixtureId,phase);

if(args is ["--qa-owned-hub-endpoint",var hubFixture])return HubCheckpointChecks.Writer(hubFixture);

var tests = new (string Name, Action<string> Run)[]
{
    ("Classic wallpaper attachment fails closed for ambiguous, foreign or occupied layers", _ =>
    {
        Check(WallpaperLayerPolicy.Select([], out int chosen) == WallpaperLayerState.NoLowerWorkerW && chosen == -1, "no layer allowed attachment");
        Check(WallpaperLayerPolicy.Select([WallpaperLayerState.Ready], out chosen) == WallpaperLayerState.Ready && chosen == 0, "valid classic layer rejected");
        Check(WallpaperLayerPolicy.Select([WallpaperLayerState.HiddenWorkerW, WallpaperLayerState.MonitorOutsideWorkerW,
            WallpaperLayerState.Ready], out chosen) == WallpaperLayerState.Ready && chosen == 2, "did not recognize sole valid lower layer after irrelevant candidates");
        Check(WallpaperLayerPolicy.Select([WallpaperLayerState.Ready, WallpaperLayerState.Ready],
            out chosen) == WallpaperLayerState.MultipleWorkerW && chosen == -1, "ambiguity accepted");
        foreach (var why in new[] { WallpaperLayerState.ForeignWorkerW, WallpaperLayerState.UnsafeWorkerW,
            WallpaperLayerState.OccupiedWorkerW, WallpaperLayerState.TopologyChanged })
            Check(WallpaperLayerPolicy.Select([WallpaperLayerState.Ready, why], out chosen) == why && chosen == -1, "unsafe fallback");
        var tooMany = Enumerable.Repeat(WallpaperLayerState.HiddenWorkerW, WallpaperLayerPolicy.CandidateLimit + 1).ToArray();
        Check(WallpaperLayerPolicy.Select(tooMany, out chosen) == WallpaperLayerState.EnumerationLimit && chosen == -1, "enumeration exceeded cap");
    }),
    ("Preparing the classic wallpaper layer is allowed only for a verified missing Progman sibling", _ =>
    {
        foreach (var state in Enum.GetValues<WallpaperLayerState>())
            Check(WallpaperLayerPolicy.MayRequest(state, "Progman") == (state == WallpaperLayerState.NoLowerWorkerW),
                "not a missing classic Progman layer");
        foreach (var root in new[] { "WorkerW", "SHELLDLL_DefView", "progman", "none", "" })
            Check(!WallpaperLayerPolicy.MayRequest(WallpaperLayerState.NoLowerWorkerW, root), "unsupported root for mutation accepted");
    }),
    ("Process I/O computes both directions and preserves measured zero", _ =>
    {
        var before = new ProcessIoCounters(5_000, 6_000);
        Check(ProcessIoRate.Between(before, new(7_048, 10_096), TimeSpan.FromSeconds(2)) ==
              new ProcessIoRate(1_024, 2_048), "divide both deltas by measured seconds");
        Check(ProcessIoRate.Between(before, before, TimeSpan.FromSeconds(2)) ==
              new ProcessIoRate(0, 0), "idle is a real measurement");
    }),
    ("Process I/O rejects counter resets and invalid or stalled intervals", _ =>
    {
        var before = new ProcessIoCounters(9, 10);
        Check(ProcessIoRate.Between(before, new(8, 11), TimeSpan.FromSeconds(1)) is null, "reset");
        Check(ProcessIoRate.Between(before, before, TimeSpan.Zero) is null, "zero interval");
        Check(ProcessIoRate.Between(before, before, TimeSpan.FromMilliseconds(499)) is null, "short interval");
        Check(ProcessIoRate.Between(before, before, TimeSpan.FromSeconds(31)) is null, "stale interval");
    }),
    ("Recycle Bin x64 data layout matches the Shell ABI", _ =>
    {
        Check(System.Runtime.InteropServices.Marshal.SizeOf<RecycleBinNativeInfo>() == 24, "24 byte layout");
        Check(System.Runtime.InteropServices.Marshal.OffsetOf<RecycleBinNativeInfo>("Size").ToInt32() == 0 &&
            System.Runtime.InteropServices.Marshal.OffsetOf<RecycleBinNativeInfo>("Bytes").ToInt32() == 8 &&
            System.Runtime.InteropServices.Marshal.OffsetOf<RecycleBinNativeInfo>("Count").ToInt32() == 16, "native offsets");
    }),
    ("Recycle Bin work is volume-scoped and checks consent and drift before mutation", _ =>
    {
        const string drive = "D:\\";
        var basis = new RecycleBinSnapshot(drive, "fixture-volume", 7, 1000);
        int reads = 0, calls = 0;
        var declined = RecycleBinPlan.Execute(basis, () => true, _ => basis, _ => false,
            _ => { calls++; return 0; });
        Check(declined.Outcome == RecycleBinOutcome.Declined && calls == 0, "consent");
        var replaced = RecycleBinPlan.Execute(basis, () => true,
            _ => ++reads == 1 ? basis : basis with { VolumeId = "different-volume" }, _ => true,
            _ => { calls++; return 0; });
        Check(replaced.Outcome == RecycleBinOutcome.Changed && calls == 0, "volume ID check");
        var invalid = RecycleBinPlan.Execute(basis with { Root = @"\\host\share" }, () => true,
            _ => throw new Exception("No network access"), _ => true, _ => throw new Exception("No action"));
        Check(invalid.Outcome == RecycleBinOutcome.Unavailable, "local drive only");
    }),
    ("Recycle Bin outcomes distinguish cancelled, partial and unverified", _ =>
    {
        var before = new RecycleBinSnapshot("D:\\", "fixture-volume", 7, 1000);
        RecycleBinResult Run(int hr, RecycleBinSnapshot? after)
        {
            int steps = 0;
            return RecycleBinPlan.Execute(before, () => true,
                path => { Check(path == before.Root, "scope"); return ++steps < 3 ? before : after; },
                _ => true, path => { Check(path == before.Root, "delete scope"); return hr; });
        }
        Check(Run(0, before with { Count = 0, Bytes = 0 }).Outcome == RecycleBinOutcome.Emptied, "verified empty");
        Check(Run(RecycleBinPlan.Cancelled, before).Outcome == RecycleBinOutcome.Cancelled, "cancel");
        Check(Run(RecycleBinPlan.Cancelled, before with { Count = 3, Bytes = 200 }).Outcome ==
            RecycleBinOutcome.PartialOrChanged, "cancel after partial change");
        Check(Run(0, null).Outcome == RecycleBinOutcome.Unverified, "no refetch is not success");
    }),
    ("Desktop lock and sleep are independent holds; duplicate events do not restart work", _ =>
    {
        var holds = new DesktopActivityHolds();
        Check(!holds.Held && !holds.SetSuspended(false), "unsolicited resume changed a clean session");
        Check(holds.SetLocked(true) && !holds.SetLocked(true), "duplicate lock retriggered disposal");
        Check(!holds.SetSuspended(true) && !holds.SetLocked(false) && holds.Held, "unlock overrode sleep");
        Check(holds.SetSuspended(false) && !holds.Held, "final resume did not clear the hold");
        Check(holds.SetSuspended(true) && !holds.SetLocked(true) && !holds.SetSuspended(false) &&
            holds.Held && holds.SetLocked(false) && !holds.Held, "power resume overrode lock");
    }),
    ("Desktop geometry skips unchanged work-area reads while preserving an independent deadline", _ =>
    {
        DesktopWidgetGeometryStamp stamp = new(-900, 0, 900, 600, 96);
        var cadence = new DesktopWidgetGeometryCadence();
        Check(cadence.NeedsWorkArea(stamp, 1000), "initial work area was assumed");
        cadence.Record(stamp, 1000);
        Check(!cadence.NeedsWorkArea(stamp, 1001) && !cadence.NeedsWorkArea(stamp, 5999) &&
            cadence.NeedsWorkArea(stamp, 6000), "work-area confirmation did not have a bounded deadline");
        Check(cadence.NeedsWorkArea(stamp with { X = 0 }, 1001) &&
            cadence.NeedsWorkArea(stamp with { Width = 899 }, 1001) &&
            cadence.NeedsWorkArea(stamp with { Dpi = 144 }, 1001) &&
            cadence.NeedsWorkArea(stamp, 999), "changed geometry or a backwards clock was cached");
        cadence.Invalidate();
        Check(cadence.NeedsWorkArea(stamp, 1001), "explicit display/visibility invalidation was ignored");
    }),
    ("Desktop widget recovery is bounded and needs a missing host with an explicitly applied layout", _ =>
    {
        int[] expected = [500, 1000, 2000, 4000, 8000, 15000];
        for (int i = 0; i < expected.Length; i++)
            Check(DesktopWidgetRecovery.NextDelay(i) == TimeSpan.FromMilliseconds(expected[i]), "unexpected retry backoff");
        Check(DesktopWidgetRecovery.NextDelay(-1) is null && DesktopWidgetRecovery.NextDelay(6) is null &&
            DesktopWidgetRecovery.NextDelay(int.MaxValue) is null, "retry budget did not stop");
        Check(DesktopWidgetRecovery.MayRetry(true, false, true, false), "missing eligible host did not recover");
        Check(!DesktopWidgetRecovery.MayRetry(false, false, true, false) &&
            !DesktopWidgetRecovery.MayRetry(true, true, true, false) &&
            !DesktopWidgetRecovery.MayRetry(true, false, false, false) &&
            !DesktopWidgetRecovery.MayRetry(true, false, true, true), "quiet mode or a superseded request retried");
    }),
    ("Quiet desktop widgets follow minute boundaries while respecting geometry and live subscriptions", _ =>
    {
        var g = new DesktopWidgetGeometryCadence();
        Check(g.Remaining(100) == 0, "assumed geometry known");
        g.Record(new(0,0,1024,720,96), 100);
        Check(g.Remaining(99) == 0 && g.Remaining(100) == 5000 && g.Remaining(4900) == 200 &&
            g.Remaining(5200) == 0, "geometry deadline drifted");
        int D(bool live, int? wall = null, long? up = null, int geometry = 5000) =>
            DesktopWidgetTickPolicy.Delay(true, live, wall, up, geometry);
        Check(D(false) == 5000 && D(true) == 1000 && D(false,58000) == 2000 &&
            D(false,10000,119800) == 200 && D(false,59999) == 50 && D(true,geometry:90) == 90,
            "quiet or metric boards ignored an applicable deadline");
        Check(DesktopWidgetTickPolicy.Delay(false,true,59999,59999,0) == 5000,
            "a hidden board scheduled live polling");
        Check(D(false,-1,-1) == 5000 && D(true,geometry:-100) == 50, "invalid samples caused busy waiting");
        g.Invalidate(); Check(g.Remaining(200) == 0, "display invalidation was cached");
    }),
    ("Desktop widget templates preserve independent copies and enforce a bounded known-only schema", _ =>
    {
        var v1 = """[{"Kind":"clock","Display":"test-1","X":0,"Y":50,"Scale":80,"Locked":true}]""";
        var legacy = JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(v1, DesktopWidgetLayout.Json)!;
        Check(DesktopWidgetLayout.IsValid(legacy) && legacy[0].Slot==0 && legacy[0].Panel==0 &&
            legacy[0].Font==0 && JsonSerializer.Serialize(legacy)==v1, "legacy layout did not roundtrip");
        DesktopWidgetPlacement[] configured = [legacy[0], legacy[0] with { Display = "test-2", X = 100, Y = 100, Slot = 1, Panel = 1, Font = 2 }];
        Check(DesktopWidgetLayout.Import(DesktopWidgetLayout.Export(configured)).SequenceEqual(configured),
            "lost independent appearance or anchor");
        Check(!DesktopWidgetLayout.IsValid([configured[0], configured[0] with { Display="test-2" }]) &&
            !DesktopWidgetLayout.IsValid([configured[0] with { Font=3 }]) &&
            !DesktopWidgetLayout.IsValid([configured[0] with { Display="test\n2" }]) &&
            !DesktopWidgetLayout.IsValid([.. Enumerable.Range(0,11).Select(i => configured[0] with { Slot=i })]),
            "duplicate identity or invalid/unbounded appearance");
        foreach (var bad in new[]
        {
            """{"Schema":2,"Cards":[{"Kind":"clock","Display":"a","X":0,"Y":0}]}""",
            """{"Schema":1,"Cards":[{"Kind":"clock","Display":"a","X":0,"Y":0,"Note":"unexpected"}]}""",
            """{"Schema":1,"Schema":1,"Cards":[{"Kind":"clock","Display":"a","X":0,"Y":0}]}""",
            """{"Schema":1,"Cards":[{"Kind":"unknown-note","Display":"a","X":0,"Y":0}]}""",
            """{"Schema":1,"Cards":[{"Kind":"note","Display":"a","X":0,"Y":0,"Slot":1}]}""",
            """{"Schema":1,"Cards":[{"Kind":"note","Display":"a","X":0,"Y":0,"Text":"unexpected"}]}""",
            """{"Schema":1,"Cards":[{"Kind":"clock","Display":"a","Y":0}]}""",
            new string(' ', DesktopWidgetLayout.MaxBytes+1)
        })
        {
            try { DesktopWidgetLayout.Import(System.Text.Encoding.UTF8.GetBytes(bad)); throw new InvalidOperationException("Invalid template accepted"); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException) {}
        }
    }),
    ("Month calendar renders a local Gregorian Monday-first grid including leap and year boundaries", DesktopMonthCalendarChecks.Calendar),
    ("Month widget layout round-trips copies and preserves exact legacy date-card rollback", DesktopMonthCalendarChecks.Layout),
    ("Month grid geometry leaves existing cards unchanged and respects quiet midnight cadence", DesktopMonthCalendarChecks.SizeAndCadence),
    ("Desktop rollback preserves the exact first V19 layout, never silently downgrades or opts in", root =>
        DesktopWidgetRollbackTests.Verify(root)),
    ("Desktop sampler shares one pending read and does not poll without demand", _ =>
    {
        using var continueRead = new ManualResetEventSlim(false);
        long now = 0;
        int reads = 0;
        var samples = new WidgetSampleBroker<int>(() =>
        {
            if (!continueRead.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            return Interlocked.Increment(ref reads);
        }, () => Interlocked.Read(ref now), 2000);
        var first = samples.Read();
        Interlocked.Exchange(ref now, 3000);
        Check(ReferenceEquals(first, samples.Read()), "started another worker while the first was pending");
        try
        {
            first.WaitAsync(TimeSpan.Zero).GetAwaiter().GetResult();
            throw new InvalidOperationException("the subscriber's bounded wait unexpectedly completed");
        }
        catch (TimeoutException) { }
        Check(!first.IsCompleted && ReferenceEquals(first, samples.Read()),
            "a subscriber's timeout cancelled or restarted the shared read");
        continueRead.Set();
        Check(first.GetAwaiter().GetResult() == 1, "first read failed");
        Interlocked.Exchange(ref now, 4999);
        Check(ReferenceEquals(first, samples.Read()), "ignored elapsed time since completion");
        Interlocked.Exchange(ref now, 5000);
        Check(reads == 1 && samples.Read().GetAwaiter().GetResult() == 2, "fresh sample was not demand-driven");
    }),
    ("Studio and desktop CPU readings reuse one timestamped snapshot without resetting the displayed rate", _ =>
    {
        long tick = 1000;
        int reads = 0;
        SystemCpuCounters? next = new(0, 0, 0);
        var shared = new WidgetResourceSnapshot<SystemCpuCounters?>(() => { reads++; return next; }, () => tick, 750);
        var studio = new WidgetCpuObservation();
        var desktop = new WidgetCpuObservation();
        Check(studio.Observe(shared.Get()) is null && desktop.Observe(shared.Get()) is null && reads == 1,
            "a second consumer queried the provider, or start displayed unmeasured zero");
        tick += 750;
        next = new(30, 50, 10);
        Check(studio.Observe(shared.Get()) == 50 && desktop.Observe(shared.Get()) == 50 && reads == 2,
            "paired observations did not share the interval");
        tick += 10;
        Check(studio.Observe(shared.Get()) == 50 && reads == 2, "cached sample reset a valid reading");
        desktop.Reset();
        Check(desktop.Observe(shared.Get()) is null, "hidden consumer inherited another consumer's rate");
        tick += 8250;
        next = null;
        Check(studio.Observe(shared.Get()) is null && desktop.Observe(shared.Get()) is null && reads == 3,
            "unavailable sample did not invalidate both consumers");
    }),
    ("Desktop rates require a matching Windows route in the same address family", _ =>
    {
        var path = new WidgetNetworkRoute(8, 11);
        Check(path.MatchesIPv4(8) && path.MatchesIPv6(11) && !path.MatchesIPv4(11) &&
            !path.MatchesIPv6(8) && !path.MatchesIPv6(null), "matched a wrong family or an adapter with no route");
        var offline = new WidgetNetworkRoute(0, 0);
        Check(offline.Unavailable && !offline.MatchesIPv4(0), "offline route treated as reachable");
    }),
    ("Concurrent gallery saves reject a stale snapshot and do not erase an independent edit", dir =>
    {
        var a = new StudioLibrary(dir);
        var b = new StudioLibrary(dir);
        a.SaveChoices(new() { ["wall"] = new(Collection:"До"), ["other"] = new() });
        var before = a.ReadChoices();
        var edit = b.ReadChoices();
        edit["other"] = edit["other"] with { Favorite = true };
        Check(b.TrySaveChoices(before, edit), "independent edit did not commit");
        var rename = WallpaperCollections.Rename(before, "До", "После", out _)!;
        Check(!a.TrySaveChoices(before, rename), "stale rename committed");
        var fresh = a.ReadChoices();
        Check(fresh["wall"].Collection == "До" && fresh["other"].Favorite, "stale rename overwrote an independent edit");
        var updated = WallpaperCollections.Rename(fresh, "До", "После", out _)!;
        using (File.Open(Path.Combine(dir, "gallery-v1.json.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Throws<IOException>(() => a.TrySaveChoices(fresh, updated));
        Check(a.TrySaveChoices(fresh, updated), "guard did not release for a fresh rename");
        var result = b.ReadChoices();
        Check(result["wall"].Collection == "После" && result["other"].Favorite, "fresh rename lost an independent edit");
    }),
    ("Desktop network rate distinguishes verified zero, interface rollover and unmeasured samples", _ =>
    {
        var before = new WidgetNetworkSample("if1", 500L, 400L, 300L);
        var after = before with { Received = 5500L, Sent = 2400L, Tick = 2300L };
        Check(WidgetNetworkRate.FromSamples(before, after) == new WidgetNetworkRate(2500, 1000), "wrong rates or units");
        Check(WidgetNetworkRate.FromSamples(before, before with { Tick = 1300L }) == new WidgetNetworkRate(0, 0), "verified idle is zero");
        Check(WidgetNetworkRate.FromSamples(before, after with { InterfaceId = "if2" }) is null, "interface changed");
        Check(WidgetNetworkRate.FromSamples(before, after with { Sent = 399L }) is null, "counter reset");
        Check(WidgetNetworkRate.FromSamples(before, after with { Tick = 8010L }) is null, "suspended or stale sample");
        Check(WidgetNetworkRate.FromSamples(before, after with { Tick = 549L }) is null, "sample too short");
        Check(WidgetNetworkRate.FromSamples(before, after with { Tick = -1 }) is null, "timestamp invalid");
    }),
    ("Playlist collection additions preserve the draft, skip hidden items and repeats, and report capacity", _ =>
    {
        StudioItem Item(string key, string title) => new(key, title, "PNG", 20);
        StudioItem[] catalog = [Item("later", "Zulu"), Item("new", "Alpha"), Item("new", "Alpha"),
            Item("before", "Alpha"), Item("hidden", "Aardvark"), Item("elsewhere", "Aardvark"),
            Item("../bad\u0001", "Aardvark"), Item("missing", "Aardvark")];
        Dictionary<string, StudioChoice> choices = new()
        {
            ["later"] = new(Collection:"Лес"), ["new"] = new(Collection:"лес"), ["before"] = new(Collection:"Лес"),
            ["hidden"] = new(Collection:"Лес", Hidden:true), ["elsewhere"] = new(Collection:"Город"),
            ["../bad\u0001"] = new(Collection:"Лес")
        };
        string[] fullish = [.. Enumerable.Range(1, WallpaperPlaylistStore.MaxEntries - 2).Select(i => i.ToString()), "before"];
        var batch = WallpaperPlaylistDraft.AddCollection(catalog, choices, "ЛЕС", fullish);
        Check(batch.Additions.SequenceEqual(["new"]) && batch.Remaining == 1 && fullish[^1] == "before",
            "selection, ordering, cap result or original draft changed");
        Check(WallpaperPlaylistDraft.AddCollection(catalog, choices, "Лес", ["before", "new", "later"])
            is { Additions.Length: 0, Remaining: 0 }, "duplicate batch was not a no-op");
        Check(WallpaperPlaylistDraft.AddCollection(catalog, choices, "", []) is { Additions.Length: 0 },
            "an unselected collection was treated as all media");
    }),
    ("Wallpaper collection rename preserves hidden, unrelated and per-display choices", _ =>
    {
        Dictionary<string, StudioChoice> choices = new()
        {
            ["a.png"] = new(Favorite: true, Collection: "Лес"),
            ["b.gif"] = new(Hidden: true, Collection: "лес"),
            ["c.mp4"] = new(Collection: "Город"),
            ["a.png@display"] = new(Fit: 1, Speed: 0.75),
        };
        var next = WallpaperCollections.Rename(choices, "Лес", "  Роща  ", out string renamed);
        Check(next != null && renamed == "Роща" && next["a.png"] == (choices["a.png"] with { Collection = renamed }) &&
            next["b.gif"] == (choices["b.gif"] with { Collection = renamed }) &&
            next["c.mp4"] == choices["c.mp4"] && next["a.png@display"] == choices["a.png@display"], "rename changed other settings");
        Check(choices["a.png"].Collection == "Лес", "rename mutated the source dictionary");
        Check(WallpaperCollections.Rename(choices,"Лес","лЕс",out _)?.Count == choices.Count, "case-only rename rejected");
        Check(WallpaperCollections.Rename(choices,"Лес","город",out _) == null, "existing label merged without consent");
        Check(WallpaperCollections.Rename(choices,"Лес","../path",out _) == null, "unsafe label accepted");
        Check(WallpaperCollections.Rename(choices,"Лес","",out _) == null, "rename cleared a label");
    }),
    ("Late video frames refresh periodically without replaying every missed frame", _ =>
    {
        long late = TimeSpan.FromMilliseconds(130).Ticks;
        Check(VideoFrameAdmission.ShouldCommit(true,late,TimeSpan.Zero),"first frame");
        Check(!VideoFrameAdmission.ShouldCommit(false,late,TimeSpan.FromMilliseconds(99)),"rate limit while late");
        Check(VideoFrameAdmission.ShouldCommit(false,late,TimeSpan.FromMilliseconds(100)),"refresh under overload");
        Check(VideoFrameAdmission.ShouldCommit(false,-1,TimeSpan.Zero),"normal cadence not capped");
    }),
    ("Hardware advice requires repeat valid observations and a fresh interval", _ =>
    {
        var dt = TimeSpan.FromSeconds(2);
        var high = new HardwareBottleneckAdvisor.Sample(48, 98, 8, 99, 95);
        var unknown = new HardwareBottleneckAdvisor.Sample(null,null,null,null,null);
        var invalid = new HardwareBottleneckAdvisor.Sample(48, 110, -1, double.NaN, 110);
        Check(HardwareBottleneckAdvisor.Compare(high,high,dt).Count == 4,"missing sustained hint");
        Check(HardwareBottleneckAdvisor.Compare(high,unknown,dt).Count == 0,"guessed absent sensor");
        Check(HardwareBottleneckAdvisor.Compare(high,invalid,dt).Count == 0,"bad measurement");
        Check(HardwareBottleneckAdvisor.Compare(high,high,TimeSpan.FromSeconds(30)).Count == 0,"stale measurement");
    }),
    ("IP Helper attributes loopback TCP and bound UDP to this process", _ =>
    {
        if (!OperatingSystem.IsWindows()) return;
        using var v4 = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        using var u4 = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        v4.Start();
        using var v6 = new System.Net.Sockets.TcpListener(System.Net.IPAddress.IPv6Loopback, 0);
        using var u6 = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.IPv6Loopback, 0));
        v6.Start();
        var result = NetworkSocketInventory.Read();
        Check(result.UnavailableMask == 0, "native table unavailable");
        var own = result.Owners.Single(x => x.Pid == Environment.ProcessId);
        Check(own.Tcp4 > 0 && own.Tcp6 > 0 && own.Udp4 > 0 && own.Udp6 > 0, "PID or layout mismatch");
    }),
    ("IP Helper rejects inconsistent native table lengths", _ =>
    {
        Check(NetworkSocketInventory.ReadOwners(new byte[] { 1, 0, 0, 0 }, 24, 20) == null, "truncated row");
        Check(NetworkSocketInventory.ReadOwners(new byte[] { 255, 255, 255, 255 }, 24, 20) == null, "overflow");
        Check(NetworkSocketInventory.ReadOwners(new byte[4], 24, 21) == null, "bad offset");
        Check(NetworkSocketInventory.ReadOwners(new byte[4], 24, 20)?.Count == 0, "empty table");
    }),
    ("Registry validates each product, preserves state and skips active LevelDB stores", dir =>
    {
        if (!OperatingSystem.IsWindows()) return;
        int n = 4;
        foreach (var product in CareRegistry.Products)
        {
            var root = Path.Combine(dir, product.Folder);
            var folder = product.Profiles ? Path.Combine(root, "Profile 4") : root;
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "Preferences"), "untouched");
            var log = "2024/01/01 00:00:00.001 23ab Recovering log #12 " + new string('x',100);
            foreach (var store in CareRegistry.Stores)
            {
                var place = Directory.CreateDirectory(Path.Combine(folder, store)).FullName;
                foreach (var name in new[] {"CURRENT","LOCK","LOG","LOG.old","000001.ldb","000001.log","Cookies","Login Data","History","Bookmarks","Sessions"})
                {
                    var path = Path.Combine(place,name);
                    File.WriteAllText(path, name is "LOCK" ? "" : log);
                    File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-55));
                }
            }
            CareRegistry.Batch Plan() => CareRegistry.PrepareAt(dir,[n],dir,dir,default,true);
            var plan = Plan();
            Check(plan.Count == 3, "missing store");
            var stats = plan.Categories.Single();
            Check(stats.Index == n && stats.Files == plan.Count && stats.LogicalBytes == plan.LogicalBytes &&
                stats.Scanned == plan.Scanned && stats.Limited == plan.Truncated, "category totals diverged from plan");
            using(var locked=File.Open(Path.Combine(folder,CareRegistry.Stores[0],"LOCK"),FileMode.Open,FileAccess.Read,FileShare.None))
            {
                Check(Plan().Count==2,"busy store was offered");
                Check(plan.Apply(default,new HashSet<string>()).Removed==2,"active store was not skipped");
            }
            var last = Plan();
            var excluded = last.Files.Select(x=>x.Id).ToHashSet();
            Check(last.Count==1 && last.Apply(default,excluded).Removed==0, "exclusion");
            Throws<InvalidOperationException>(()=>last.Apply(default,excluded));
            Check(Plan().Apply(default,new HashSet<string>()).Removed==1,"remaining report");
            foreach (var store in CareRegistry.Stores)
            {
                var place=Path.Combine(folder,store);
                Check(Directory.GetFiles(place).Length==10 && !File.Exists(Path.Combine(place,"LOG.old")), "touched other data");
                File.WriteAllText(Path.Combine(place,"LOG.old"),new string('x',120));
                File.SetLastWriteTimeUtc(Path.Combine(place,"LOG.old"),DateTime.UtcNow.AddDays(-55));
            }
            Check(Plan().Count==0 && File.ReadAllText(Path.Combine(folder,"Preferences"))=="untouched","header or profile");
            n++;
        }
        Throws<ArgumentOutOfRangeException>(()=>CareRegistry.PrepareAt(dir,[9999],dir,dir,default,true));
    }),
    ("Developer cleanup protects unapproved cache entries, exclusions and newer content", dir =>
    {
        if (!OperatingSystem.IsWindows()) return;
        var feed = Directory.CreateDirectory(Path.Combine(dir,CareRegistry.NuGetFeed)).FullName;
        var pip = Directory.CreateDirectory(Path.Combine(dir,CareRegistry.PipRoot,@"a\a\a\a\a")).FullName;
        var code = Directory.CreateDirectory(Path.Combine(dir,CareRegistry.CodeRoot,"20250101T120000")).FullName;
        void Put(string name,string prefix)
        {
            File.WriteAllText(name,prefix+new string('x',220));
            File.SetLastWriteTimeUtc(name,DateTime.UtcNow.AddDays(-40));
        }
        Put(Path.Combine(feed,"nupkg_demo.1.dat"),"PK\u0003\u0004");
        Put(Path.Combine(feed,"nupkg_other.dat"),"not a package");
        Put(Path.Combine(pip,new string('a',56)+".body"),"Metadata-Version: 2.4");
        Put(Path.Combine(pip,new string('b',56)+".body"),"Metadata-Version: 2.4");
        Put(Path.Combine(code,"main.log"),"2025-01-01 10:00:00.001 [info] ");
        Put(Path.Combine(code,"config.json"),"2025-01-01 10:00:00.001 [info] ");
        var plan=CareRegistry.PrepareAt(dir,[12,13,14],dir,dir,default,true);
        Check(plan.Count==3,"developer scope");
        File.AppendAllText(Path.Combine(code,"main.log"),"changed");
        var result=plan.Apply(default,new HashSet<string>{plan.Files.First().Id});
        Check(result.Removed==1 && result.Skipped==1 && File.Exists(Path.Combine(feed,"nupkg_demo.1.dat")),"revalidation");
        Throws<InvalidOperationException>(()=>plan.Apply(default,new HashSet<string>()));
    }),
    ("Normalized preview plans compare names and identity without hiding uncertainty", _ => PreviewPlanChecks.Check()),
    ("Windows diagnostic parsers reject incomplete and out-of-scope data", _ => WindowsDiagnosticFileChecks.Signatures()),
    ("Native Windows diagnostic plan preserves unrelated and changed files", WindowsDiagnosticFileChecks.NativePlan),
    ("npm receipts reject changed bytes, fresh logs, substitutes and replay", dir =>
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateDirectory(Path.Combine(dir, "npm-cache", "_logs")).FullName;
        string Create(int number, int age, string prefix)
        {
            string file = Path.Combine(root, $"2020-01-01T10_00_0{number}_000Z-debug-0.log");
            File.WriteAllText(file, prefix + new string('a', 100));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-age));
            return file;
        }
        var original = Create(1, 45, "0 verbose cli ");
        var changed = Create(2, 45, "0 verbose cli ");
        var fresh = Create(3, 1, "0 verbose cli ");
        var other = Create(4, 45, "wrong ");
        var plan = new PreviewCleanup(dir, true).Prepare(default);
        Check(plan.Count == 2, "npm scope");
        var stamp = File.GetLastWriteTimeUtc(changed);
        File.WriteAllText(changed, "0 verbose cli " + new string('b', 100));
        File.SetLastWriteTimeUtc(changed, stamp);
        Check(plan.Apply(default).Removed == 1 && !File.Exists(original) &&
            File.Exists(changed) && File.Exists(fresh) && File.Exists(other), "receipt mismatch");
        Throws<InvalidOperationException>(() => plan.Apply(default));
    }),
    ("Adaptive cadence survives overlaps and cold recovery", dir =>
    {
        var cadence = new SamplingCadence();
        var engine = new GameRecoveryEngine(dir, cadence);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        for (int i = 0; i < 30; i++)
        {
            engine.Begin(a, [new("interval","6")]);
            engine.Begin(b, [new("interval","6")]);
            engine.End(a);
            Check(cadence.Seconds == 6, "early restore");
            engine.End(b);
            Check(cadence.Seconds == 2, "missed restore");
        }
        engine.Begin(a, [new("interval","6")]);
        var restarted = new GameRecoveryEngine(dir, new SamplingCadence());
        Check(restarted.RecoverAll().PendingCount == 0 && restarted.RecoverAll().PendingCount == 0, "restart");
    }),
    ("Gaming Hub: verified foreground/end/ceiling retire the lease without renewing it; ambiguous or changed scope cancels", _=>LeaseTerminationChecks.Run()),
    ("Gaming Hub: bounded long measured receipts survive reopen and obey revoke/delete/schema limits", _=>LongFrameHistoryChecks.Run()),
    ("Gaming Hub: native PresentMon raw intervals, scope and minimum coverage", PresentMonGamingChecks.Run),
    ("Gaming Hub hardware: opt-in boundaries, true sampled coverage and device-only retained summaries",MachineHistoryChecks.Run),
    ("Gaming Hub memory warnings: sustained fresh global capacity with hysteresis and no false recovery",GamingPressureChecks.Run),
    ("Smart Boost: bounded paired CPU evidence and process identity", SmartBoostEvidenceChecks.Run),
    ("Smart Boost Balance: sustained system pressure and bounded recommendation freshness", SmartBoostBalanceChecks.Run),
    ("CPU Scheduler: topology ABI, experimental plans and profile persistence", CpuSchedulerChecks.Run),
    ("CPU Scheduler: owned native thread smoke (reports availability separately)", CpuSchedulerChecks.RunNative),
    ("Adaptive Power: stable snapshots, conservative comparison and advice", AdaptivePowerChecks.Run),
    ("Adaptive Power: hosted native read-only smoke (availability separately)", AdaptivePowerChecks.RunNative),
    ("Benchmark Lab: explicit A/B retained-window quality and metric comparison", BenchmarkLabChecks.Run),
    ("Benchmark Lab: hardware coverage and unavailable sensor handling", BenchmarkLabChecks.RunMachine),
    ("System Care 2.0: exact review counts, exclusions and ambiguous plan rejection", CarePlanReviewChecks.Run),
    ("System Care 2.0: single-use consent bound to plan, exclusions and monotonic expiry", CarePlanReviewChecks.RunApproval),
    ("Hardware Health: storage ABI bounds, missing fields and conservative warnings", HardwareHealthChecks.Run),
    ("Hardware Health: hosted system-volume read-only probe (availability separately)", HardwareHealthChecks.RunNative),
    ("Network Center: ordered echo evidence and route-qualified comparison", NetworkCenterChecks.Run),
    ("Network Center: native loopback route observation (availability separately)", NetworkCenterChecks.RunNative),
    ("Gaming Hub V1.1: local catalog, identity exclusions, fallback semantics and qualified matched reports",GamingCatalogV11Checks.Run),
    ("Gaming Hub V1.1B: bounded PBGRA envelope, consent epochs, exact primary and lifecycle negative cases",GamingIconV10Checks.Run),
    ("Gaming Hub compact board slots: source timestamps, independent consent, nullable values and legacy compatibility",GamingBoardSlotsChecks.Run),
    ("Gaming overlay: strict eligibility, geometry, ordinary fallback and bounded suppression records",_=>GamingOverlayChecks.Run()),
    ("Gaming profile display priorities are private, bounded, durable and do not grant sensors",GamingCompactChecks.Run),
    ("Gaming Insights: scoped facts, retained-window weights, no fabricated causes or disclosure",GamingInsightsChecks.Run),
    ("Gaming Island actual confirmed lifecycle, scoped mode receipts, measured-only tails and privacy bounds",GamingLifeChecks.Run),
    ("Gaming Hub worker: fenced ownership, checked receipt, Alt-Tab, durable acknowledgement and revoke",WorkerHubChecks.Run),
    ("Gaming Hub durable endpoint, real killed writer, revoked consent and no downtime/replay duplication",HubCheckpointChecks.Run),
    ("Gaming Hub local reports: measured coverage, lows, hysteresis, bounded persistence, delete and integrity", GamingReportChecks.Run),
    ("Gaming Hub: verified generations, Alt-Tab, uncertain observations, foreground time, opt-out and bounded history", GamingHubChecks.Run),
    ("V16 profile restrictions compose by confirmed game and persist across launches",GameProfileV16Checks.ProfileRestrictions),
    ("V20 desktop runtime composes gaming, sleep and session holds without early restore", DesktopRuntimeHoldsV20Checks.ComposedTriggers),
    ("V20 desktop runtime suppresses any restore on worker teardown", DesktopRuntimeHoldsV20Checks.StopDoesNotRestore),
    ("V20 coalesced desktop control frames cannot transiently wake the desktop", DesktopRuntimeHoldsV20Checks.CoalescedFrames),
    ("V19 independent desktop gaming requires the current opted-in generation", DesktopGameHoldV19Checks.ScopedAndFresh),
    ("V19 desktop gaming restores only its own hold after all games exit", DesktopGameHoldV19Checks.RestoreAndOverride),
    ("V19 uncertain or oversized desktop game profiles cannot keep renderers paused", DesktopGameHoldV19Checks.ErrorRecovery),
    ("V18 foreground game profile opt-in persists without changing legacy profiles",GameFocusV18Checks.Persistence),
    ("V18 foreground mode confirms identities, releases with hysteresis and composes overlapping profiles",GameFocusV18Checks.Eligibility),
    ("V18 loss of foreground does not undo a manual stop or stop manual gameplay",GameFocusV18Checks.ManualStop),
    ("V18 per-game summary and pause compose and release independently",GameFocusV18Checks.OverlappingSamplerScopes),
    ("Ambiguous recovery journals block writes without changing evidence",GameProfileV16Checks.RejectAmbiguousRecovery),
    ("A restarted managed recovery engine resolves four abrupt child termination checkpoints",GameProfileV16Checks.CrashRecovery),
    ("Game recovery keeps durable stamped intents and preserves external edits", GameRecoveryChecks.Run),
    ("Performance Center normalizes own-process CPU by available logical processors", _ =>
    {
        var before = TimeSpan.FromSeconds(10);
        Check(ProcessCpuRate.FromSamples(before, before + TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), 8) == 12.5,
            "one busy logical processor must be one eighth of an eight-processor capacity");
        Check(ProcessCpuRate.FromSamples(before, before, TimeSpan.FromSeconds(2), 8) == 0,
            "no CPU time accrued must report zero");
        Check(ProcessCpuRate.FromSamples(before, before + TimeSpan.FromSeconds(2.01), TimeSpan.FromSeconds(2), 1) == 100,
            "counter granularity must not report over capacity");
    }),
    ("Performance Center rejects stale, short, reset, and invalid CPU samples", _ =>
    {
        var before = TimeSpan.FromSeconds(10);
        Check(ProcessCpuRate.FromSamples(before, before, TimeSpan.FromMilliseconds(249), 8) is null,
            "insufficient sampling interval was accepted");
        Check(ProcessCpuRate.FromSamples(before, before, TimeSpan.FromSeconds(9), 8) is null,
            "stale sampling interval was accepted");
        Check(ProcessCpuRate.FromSamples(before, TimeSpan.Zero, TimeSpan.FromSeconds(2), 8) is null,
            "reset counter was accepted");
        Check(ProcessCpuRate.FromSamples(before, before, TimeSpan.FromSeconds(2), 0) is null,
            "invalid processor count was accepted");
    }),
    ("System CPU removes idle contained in kernel ticks and rejects invalid intervals", _ =>
    {
        var start = new SystemCpuCounters(100, 200, 300);
        Check(SystemCpuRate.FromSamples(start, new(175, 300, 350), TimeSpan.FromSeconds(2)) == 50, "wrong CPU accounting");
        Check(SystemCpuRate.FromSamples(start, new(200, 300, 300), TimeSpan.FromSeconds(2)) == 0, "valid idle interval rejected");
        Check(SystemCpuRate.FromSamples(start, new(201, 300, 300), TimeSpan.FromSeconds(2)) is null, "impossible idle accepted");
        Check(SystemCpuRate.FromSamples(start, new(99, 300, 350), TimeSpan.FromSeconds(2)) is null, "rollback accepted");
        Check(SystemCpuRate.FromSamples(start, new(175, 300, 350), TimeSpan.FromSeconds(12)) is null, "stale wake interval accepted");
    }),
    ("Resource pressure requires consecutive observations and recovers without flickering", _ =>
    {
        var cpu = new ResourcePressure();
        var every = TimeSpan.FromSeconds(2);
        Check(cpu.Observe(95, false, every) == PressureStatus.Unknown &&
            cpu.Observe(96, false, every) == PressureStatus.Unknown &&
            cpu.Observe(90, false, every) == PressureStatus.Sustained, "premature or absent pressure");
        Check(cpu.Observe(85, false, every) == PressureStatus.Sustained &&
            cpu.Observe(80, false, every) == PressureStatus.Sustained &&
            cpu.Observe(80, false, every) == PressureStatus.Sustained &&
            cpu.Observe(78, false, every) == PressureStatus.WithinThreshold, "hysteresis broken");
        var memory = new ResourcePressure();
        Check(memory.Observe(25, true, every) == PressureStatus.WithinThreshold &&
            memory.Observe(8, true, every) == PressureStatus.WithinThreshold &&
            memory.Observe(8, true, every) == PressureStatus.WithinThreshold &&
            memory.Observe(7, true, every) == PressureStatus.Sustained &&
            memory.Observe(15, true, TimeSpan.FromSeconds(9)) == PressureStatus.Unknown, "memory direction or missing-sample policy broken");
    }),
    ("Wallpaper sessions keep display B running when A stops and discard stale callbacks", _ =>
    {
        var active = new WallpaperSessions<object>();
        object a = new(), b = new(), newA = new();
        Check(active.TryAdd("DISPLAY1", a) && active.TryAdd("DISPLAY2", b), "two independent reservations failed");
        Check(!active.TryAdd("DISPLAY1", newA) && !active.TryAdd("", newA), "invalid or occupied target accepted");
        Check(active.Remove("DISPLAY1", a) && active.IsCurrent("DISPLAY2", b), "stopping A removed B");
        Check(active.TryAdd("DISPLAY1", newA) && !active.Remove("DISPLAY1", a) && active.IsCurrent("DISPLAY1", newA),
            "old callback removed a replacement");
        var snapshot = active.Snapshot();
        foreach (var (display, value) in snapshot) Check(active.Remove(display, value), "shutdown skipped a display");
        Check(active.Snapshot().Length == 0, "shutdown left reservations");
    }),
    ("Wallpaper sessions limit concurrent decodes before allocating resources", _ =>
    {
        var active = new WallpaperSessions<object>();
        for (int i = 0; i < WallpaperSessions<object>.Limit; i++) Check(active.TryAdd(i.ToString(), new object()), "premature cap");
        Check(!active.HasCapacity && !active.TryAdd("overflow", new object()), "capacity can be exceeded");
    }),
    ("Wallpaper layer accepts only non-overlapping registered siblings", _ =>
    {
        System.Drawing.Rectangle left = new(-1920, 0, 1920, 1080), right = new(0, 0, 2560, 1440),
            overlap = new(-5, 0, 200, 200), moved = new(1, 0, 2560, 1440);
        HashSet<nint> known = [1, 2];
        Check(WallpaperLayerOccupancy.Allows(0, right, known, [(1, left)]), "adjacent display was rejected");
        Check(WallpaperLayerOccupancy.Allows(2, right, known, [(1, left), (2, right)]), "registered layers rejected");
        Check(!WallpaperLayerOccupancy.Allows(2, right, known, [(1, left)]), "lost child accepted");
        Check(!WallpaperLayerOccupancy.Allows(2, right, known, [(1, left), (2, moved)]), "stale geometry accepted");
        Check(!WallpaperLayerOccupancy.Allows(0, right, known, [(1, overlap)]), "overlap accepted");
        Check(!WallpaperLayerOccupancy.Allows(0, right, known, [(3, left)]), "foreign child accepted");
        Check(!WallpaperLayerOccupancy.Allows(0, right, known, [(1, left), (1, left)]), "duplicate child accepted");
        Check(WallpaperLayerOccupancy.Allows(2, right, known, [(2, right)]), "removed sibling invalidated another display");
    }),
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
    ("Operator witness requires observed active motion, sustained fullscreen pause and no auto-resume", _ =>
    {
        var good = new EffectsOperatorWitness();
        for (int i = 0; i < 10; i++) good.Observe(false, false, true);
        Check(good.Stage == EffectsOperatorStage.WaitingForMotion, "fullscreen passed without initial motion");
        good.Observe(true, true, false);
        for (int i = 0; i < 4; i++) good.Observe(false, false, true);
        good.Observe(false, false, false);
        for (int i = 0; i < 4; i++) good.Observe(false, false, true);
        Check(good.Stage == EffectsOperatorStage.WaitingForFullscreen, "gaps counted as fullscreen");
        good.Observe(false, false, true);
        good.Observe(true, false, false);
        Check(good.Stage == EffectsOperatorStage.Passed, "manual return without animation did not pass");

        var bad = new EffectsOperatorWitness();
        bad.Observe(true, true, false);
        bad.Observe(false, true, true);
        Check(bad.Stage == EffectsOperatorStage.Failed, "fullscreen with motion did not fail");
        var resume = new EffectsOperatorWitness();
        resume.Observe(true, true, false);
        for (int i = 0; i < 5; i++) resume.Observe(false, false, true);
        resume.Observe(true, true, false);
        Check(resume.Stage == EffectsOperatorStage.Failed, "automatic resume did not fail");
    }),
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
    ("Static WebP accepted headers and alpha canvas are bounded", StillWallpaperFormatChecks.ValidWebp),
    ("Static WebP rejects malformed RIFF, VP8, canvas, lengths and dimensions", StillWallpaperFormatChecks.InvalidWebp),
    ("Static WebP explicitly rejects animation, metadata and unsupported lossless versions", StillWallpaperFormatChecks.UnsupportedWebp),
    ("Uncompressed 24-bit BMP accepts exact padded top-down and bottom-up rows", StillWallpaperFormatChecks.ValidBmp),
    ("Static BMP rejects malformed headers and unsupported formats", StillWallpaperFormatChecks.InvalidBmp),
    ("New static image snapshot rejects oversize, wrong type, links/streams and cancelled read", StillWallpaperFormatChecks.LocalAndLimits),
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
        var managed=Path.Combine(libraryPath,entry.FileName);
        File.WriteAllBytes(managed,MakePng(red:42));
        Throws<InvalidDataException>(() => library.Read(entry));
        var selected=library.List().Single();
        Throws<InvalidDataException>(()=>{using var wrong=library.HoldCopyForRemoval(selected with{Length=selected.Length+1});});
        using(library.HoldCopyForRemoval(selected)){
            Check(File.Exists(managed),"Reviewing the selected copy removed it.");
            if(OperatingSystem.IsWindows())Throws<IOException>(()=>{using var writer=File.Open(managed,FileMode.Open,FileAccess.Write,FileShare.ReadWrite);});
        }
        library.Remove(selected);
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
    ("TaskbarCreated can revalidate an applied widget layout only once per bounded burst", _ =>
    {
        const int known = 0xC253;
        const int unknown = 0xC254;
        var pulse = new DesktopWidgetShellPulse();
        Check(!pulse.TryQueue(0, 0, 10, true, false) && !pulse.TryQueue(known, unknown, 10, true, false),
            "An unregistered/other shell message was accepted.");
        Check(!pulse.TryQueue(known, known, 10, false, false) && !pulse.TryQueue(known, known, 10, true, true),
            "A prohibited or already-queued layout woke the host.");
        Check(pulse.TryQueue(known, known, 10, true, false) &&
            !pulse.TryQueue(known, known, 100, true, false) &&
            !pulse.TryQueue(known, known, 3, true, false) &&
            pulse.TryQueue(known, known, 1260, true, false),
            "An Explorer hint was not coalesced or a subsequent distinct hint was suppressed.");
        int runtimeDelay = DesktopWidgetShellPulse.DelayMilliseconds;
        Check(runtimeDelay is > 0 and <= 250, "Widget recovery used a slow or unbounded retry.");
    }),
    ("Explicit static wallpaper refuses protected contexts, ambiguous displays and unsupported modes", _ =>
    {
        Check(StaticWallpaperPolicy.AllowsContext(true, false, false, false, false, false), "Interactive Windows was rejected.");
        for (int blocked = 0; blocked < 6; blocked++)
        {
            var flags = new[] { true, false, false, false, false, false };
            flags[blocked] = !flags[blocked];
            Check(!StaticWallpaperPolicy.AllowsContext(flags[0], flags[1], flags[2], flags[3], flags[4], flags[5]), "Forbidden session accepted.");
        }
        Check(StaticWallpaperPolicy.AllowsTarget("right", ["left", "right"]) &&
            !StaticWallpaperPolicy.AllowsTarget("", ["left", "right"]) &&
            !StaticWallpaperPolicy.AllowsTarget("@nexora-span", ["left", "right"]) &&
            !StaticWallpaperPolicy.AllowsTarget("left", ["left", "left"]) &&
            !StaticWallpaperPolicy.AllowsTarget("m1", Enumerable.Range(1, 9).Select(x => "m" + x)), "A target outside the exact allowlist was accepted.");
        Check(StaticWallpaperPolicy.AllowsStaticMode(4, 1) &&
            !StaticWallpaperPolicy.AllowsStaticMode(5, 1) && !StaticWallpaperPolicy.AllowsStaticMode(4, 0) &&
            !StaticWallpaperPolicy.AllowsStaticMode(4, 3) && !StaticWallpaperPolicy.AllowsStaticMode(4, 5), "Nonstatic mode accepted.");
    }),
    ("Wallpaper retains only an applicable rollback when the final provider check fails", dir =>
    {
        string previous = Path.Combine(dir, "current.png"), intended = Path.Combine(dir, "new.png");
        File.WriteAllBytes(previous, MakePng());
        File.WriteAllBytes(intended, MakePng(red: 72));
        var undo = new WallpaperUndoStore(Path.Combine(dir, "rollback"));
        var desktop = new WallpaperDesktopFixture(previous, undo) { RejectAtWrite = true };
        var transaction = new WallpaperTransaction(desktop, undo);
        Check(transaction.Apply(desktop.State, intended) == WallpaperOperation.Stale && undo.Read() is null &&
            desktop.Writes == 0, "A final provider refusal caused a wallpaper change or stranded a journal.");
        desktop.RejectAtWrite = false;
        Check(transaction.Apply(desktop.State, intended) == WallpaperOperation.Applied, "Setup did not apply.");
        desktop.RejectAtWrite = true;
        Check(transaction.Restore() == WallpaperOperation.Stale && undo.Read() is not null &&
            desktop.State.Path == intended && desktop.Writes == 1, "A failed safe restore lost recovery state.");
    }),
    ("A placement change while confirming static wallpaper is stale, not a system write", dir =>
    {
        string previous = Path.Combine(dir, "current.png"), intended = Path.Combine(dir, "new.png");
        File.WriteAllBytes(previous, MakePng());
        File.WriteAllBytes(intended, MakePng(red: 72));
        var undo = new WallpaperUndoStore(Path.Combine(dir, "rollback"));
        var desktop = new WallpaperDesktopFixture(previous, undo);
        desktop.State = desktop.State with { Position = 3 };
        var confirmed = desktop.State;
        desktop.State = desktop.State with { Position = 4 };
        Check(new WallpaperTransaction(desktop, undo).Apply(confirmed, intended) == WallpaperOperation.Stale &&
            undo.Read() is null && desktop.Writes == 0, "An old positioning snapshot was not rejected.");
    }),
    ("Static wallpaper pins only a hash-verified original managed PNG", dir =>
    {
        string source = Path.Combine(dir, "image.png"), root = Path.Combine(dir, "library");
        File.WriteAllBytes(source, MakePng());
        var library = new WallpaperLibrary(root);
        var entry = library.Add(source, WallpaperLibrary.ReadPng(source));
        using (var held = library.PinVerified(entry))
        {
            Check(held.Name == Path.Combine(root, entry.FileName), "An unregistered source path was passed to Windows.");
            if (OperatingSystem.IsWindows())
                Throws<IOException>(() => File.WriteAllBytes(held.Name, MakePng(red: 36)));
        }
        File.WriteAllBytes(Path.Combine(root, entry.FileName), MakePng(red: 36));
        Throws<InvalidDataException>(() => library.PinVerified(entry));
        Throws<InvalidDataException>(() => library.PinVerified(entry with { FileName = "../image.png" }));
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
    ("Quick clean checks identity, locks, digest and scope on synthetic data", dir =>
    {
        if (!OperatingSystem.IsWindows()) return;
        var cleanup = new PreviewCleanup(dir);
        string MakeOld()
        {
            string file = Mp4PreviewCache.Create(dir, Mp4PreviewProbe.Parse(MakeMp4Structure()));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-9));
            return file;
        }
        var good = MakeOld();
        var changed = MakeOld();
        var locked = MakeOld();
        var replaced = MakeOld();
        var personal = Path.Combine(Path.GetDirectoryName(good)!, "family.mp4");
        File.Copy(good, personal);
        var plan = cleanup.Plan(default);
        Check(plan.Length == 4 && File.Exists(good), "dry run");
        Throws<OperationCanceledException>(() => cleanup.Execute(plan, new CancellationToken(true)));
        var timestamp = File.GetLastWriteTimeUtc(changed);
        byte[] bytes = File.ReadAllBytes(changed);
        bytes[38] ^= 1;
        File.WriteAllBytes(changed,bytes);
        File.SetLastWriteTimeUtc(changed,timestamp);
        File.Move(replaced,replaced+".saved");
        File.Copy(replaced+".saved",replaced);
        using var guard = File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None);
        var result = cleanup.Execute(plan,default);
        Check(result.Removed == 1 && result.Skipped == 3 && !File.Exists(good) &&
            File.Exists(personal) && File.Exists(changed) && File.Exists(locked) && File.Exists(replaced), "unexpected cleanup");
    }),
    ("Cleanup history reads only bounded aggregate events from the current and rotated logs", dir =>
    {
        var log = new LocalLog(dir);
        string previous = Path.Combine(dir, "nexora.log.1");
        File.WriteAllText(previous, $"{DateTimeOffset.UtcNow:O} preview_cache_clean_completed_2_1_100\n");
        log.Write("preview_cache_clean_cancelled_1_3_77");
        log.Write("preview_cache_clean_completed_513_0_80");
        log.Write("unrelated_diagnostic_that_should_not_appear");
        log.Write("preview_cache_clean_completed_0_0_900");
        log.Write("preview_cache_clean_failed");
        var history = log.ReadCleanupHistory();
        Check(history.Length == 3 && history[0].Outcome == "failed" &&
              history[1].Outcome == "cancelled" && history[1].Removed == 1 && history[1].LogicalBytes == 77 &&
              history[2].Removed == 2 && history[2].Skipped == 1, "history included private/invalid rows or lost rotation");
        for (int i = 0; i < 22; i++) log.Write("preview_cache_clean_completed_1_0_1");
        Check(log.ReadCleanupHistory().Length == 20, "history exceeded bound");
    }),
    ("Disk analyzer reports logical sizes without reading contents or crossing file links", dir =>
    {
        string selected = Directory.CreateDirectory(Path.Combine(dir, "scan")).FullName;
        string folder = Directory.CreateDirectory(Path.Combine(selected, "Videos")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(dir, "outside")).FullName;
        string a = Path.Combine(folder, "a.bin"), b = Path.Combine(selected, "b.bin");
        File.WriteAllBytes(a, new byte[381]);
        File.WriteAllBytes(b, new byte[24]);
        File.WriteAllBytes(Path.Combine(other, "untouched.bin"), new byte[1200]);
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(Path.Combine(selected, "shortcut"), other);
            File.CreateSymbolicLink(Path.Combine(selected, "linked.bin"), Path.Combine(other, "untouched.bin"));
        }
        var result = DiskUsageScan.Scan(selected, default);
        Check(result.Files == 2 && result.Folders == 1 && result.Bytes == 405 && !result.Limited,
            "scan sizes or scope wrong");
        Check(result.LargestFolders[0] == new DiskUsageEntry("Videos", 381) &&
              result.LargestFiles[0] == new DiskUsageEntry(Path.Combine("Videos", "a.bin"), 381),
            "largest results are not ranked or expose an absolute path");
        Check(OperatingSystem.IsWindows() || result.Skipped == 2, "link exclusion not counted");
        Check(DiskUsageScan.Scan(selected, default, entryLimit: 1).Limited, "entry bound was not reported");
        string one = Directory.CreateDirectory(Path.Combine(dir, "one-entry")).FullName;
        File.WriteAllBytes(Path.Combine(one, "single.bin"), new byte[1]);
        Check(!DiskUsageScan.Scan(one, default, entryLimit: 1).Limited, "exact entry limit was reported as partial");
        Throws<OperationCanceledException>(() => DiskUsageScan.Scan(selected, new CancellationToken(true)));
        Check(File.ReadAllBytes(a).Length == 381 && File.ReadAllBytes(b).Length == 24 &&
              File.ReadAllBytes(Path.Combine(other, "untouched.bin")).Length == 1200, "analysis changed a file");
    }),
    ("Prepared cleanup skips new copies and cannot be applied twice", dir =>
    {
        if (!OperatingSystem.IsWindows()) return;
        string Add()
        {
            var path = Mp4PreviewCache.Create(dir, Mp4PreviewProbe.Parse(MakeMp4Structure()));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-9));
            return path;
        }
        var original = Add();
        var cleanup = new PreviewCleanup(dir);
        var plan = cleanup.Prepare(default);
        Check(plan.Count == 1 && plan.Scanned == 1 && plan.LogicalBytes == new FileInfo(original).Length &&
              File.Exists(original), "plan changed data or showed wrong totals");
        var late = Add();
        var result = plan.Apply(default);
        Check(result.Removed == 1 && !result.Cancelled && File.Exists(late) && !File.Exists(original),
            "apply swept newly appeared files or missed the approved file");
        Throws<InvalidOperationException>(() => plan.Apply(default));
        var cancel = cleanup.Prepare(default).Apply(new CancellationToken(true));
        Check(cancel.Cancelled && cancel.Removed == 0 && File.Exists(late), "cancelled cleanup changed a file");
    }),
    ("Cleanup audit isolates report modes and leaves synthetic files unchanged", dir =>
    {
        foreach (var (leaf, size) in new[] { ("Temp", 93), ("D3DSCache", 293), ("NVIDIA/DXCache", 593), ("Downloads", 999) })
        {
            string path = Directory.CreateDirectory(Path.Combine(dir, leaf)).FullName;
            File.WriteAllBytes(Path.Combine(path, "fixture.bin"), new byte[size]);
        }
        var deep = CleanupAudit.Scan(dir, CleanupAuditMode.Deep, default);
        var gaming = CleanupAudit.Scan(dir, CleanupAuditMode.Gaming, default);
        Check(deep.Length == 12 && deep[0].LogicalBytes == 93 && deep.Skip(1).All(x => x.State == CleanupAuditState.Missing) &&
              gaming.Select(x => x.LogicalBytes).SequenceEqual([293L, 593L]), "wrong category or included downloads");
        Check(CleanupAudit.RuleIds.Distinct().Count() == 14, "duplicate rule ID");
        Check(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count() == 4, "audit changed files");
        Throws<OperationCanceledException>(() => CleanupAudit.Scan(dir, CleanupAuditMode.Gaming, new CancellationToken(true)));
        Throws<InvalidDataException>(() => CleanupAudit.Scan("relative", CleanupAuditMode.Deep, default));
    }),
    ("Cleanup audit skips missing and linked category roots", dir =>
    {
        var empty = CleanupAudit.Scan(dir, CleanupAuditMode.Gaming, default);
        Check(empty.All(x => x.State == CleanupAuditState.Missing), "missing location falsely reported");
        if (OperatingSystem.IsWindows()) return; // Local Windows may not grant symlink creation to CI users.
        string outside = Directory.CreateDirectory(Path.Combine(dir, "outside")).FullName;
        File.WriteAllBytes(Path.Combine(outside, "unrelated.bin"), new byte[123]);
        Directory.CreateSymbolicLink(Path.Combine(dir, "D3DSCache"), outside);
        var report = CleanupAudit.Scan(dir, CleanupAuditMode.Gaming, default);
        Check(report[0].State == CleanupAuditState.Unavailable && report[0].LogicalBytes == 0, "followed linked profile cache");
    }),
    ("Prepared cleanup rejects a replaced parent even if the original file identity is retained", dir =>
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Mp4PreviewCache.Create(dir, Mp4PreviewProbe.Parse(MakeMp4Structure()));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-9));
        string cache = Path.GetDirectoryName(path)!, displaced = cache + "-old";
        var cleaner = new PreviewCleanup(dir);
        var plan = cleaner.Prepare(default);
        Check(plan.Count == 1, "missing initial fixture");
        Directory.Move(cache, displaced);
        Directory.CreateDirectory(cache);
        File.Move(Path.Combine(displaced, Path.GetFileName(path)), path);
        var result = plan.Apply(default);
        Check(result.Removed == 0 && result.Skipped == 1 && File.Exists(path), "replacement directory was trusted");
        var excluded = cleaner.Prepare(default);
        var skip = excluded.Apply(default, new HashSet<string>(StringComparer.Ordinal) { excluded.Files.Single().Id });
        Check(skip.Removed == 0 && skip.LogicalBytes == 0 && File.Exists(path), "user exclusion was deleted");
    }),
    ("Native cleanup never removes hard-linked preview names", dir =>
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Mp4PreviewCache.Create(dir, Mp4PreviewProbe.Parse(MakeMp4Structure()));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-9));
        string sibling = Path.Combine(dir, "outside-preview-cache.mp4");
        var cleaner = new PreviewCleanup(dir);
        var plan = cleaner.Prepare(default);
        Check(plan.Count == 1, "fixture did not register before creating another link");
        Check(CleanupFixtureNative.CreateHardLinkW(sibling, path, IntPtr.Zero), "could not create fixture hard link");
        Check(cleaner.Prepare(default).Count == 0, "hard-linked file was planned");
        var result = plan.Apply(default);
        Check(result.Removed == 0 && result.Skipped == 1 && result.LogicalBytes == 0 &&
            File.Exists(path) && File.Exists(sibling), "linked content was changed or counted");
    }),
    ("Collections survive restart and filter without touching video or monitor settings", dir =>
    {
        var index = new StudioLibrary(dir);
        var items = new[] {new StudioItem("a","Fire","MP4",20), new StudioItem("b","Forest","PNG",12),
            new StudioItem("c","Old","PNG",15)};
        index.SaveChoices(new() { ["a"] = new(Favorite:true,Collection:"Ночь"), ["b"] = new(Collection:"ночь"),
            ["c"] = new(Hidden:true,Collection:"Hidden"), ["a|monitor"] = new(Fit:2, Speed:1.5) });
        var saved = new StudioLibrary(dir).ReadChoices();
        Check(WallpaperCollections.Names(items,saved).SequenceEqual(["Ночь"]), "hidden/duplicate labels");
        Check(WallpaperCollections.Includes(items[0],saved["a"],"ночь","НоЧ") &&
            !WallpaperCollections.Includes(items[0],saved["a"],"День","Fire"), "collection/search interaction");
        saved["a"] = saved["a"] with { Collection = "" };
        index.SaveChoices(saved);
        Check(index.ReadChoices()["a"].Favorite && index.ReadChoices()["a|monitor"].Speed == 1.5, "unrelated preferences lost");
    }),
    ("Invalid collection edit leaves prior library untouched", dir =>
    {
        var index = new StudioLibrary(dir);
        index.SaveChoices(new() { ["wall"] = new(Collection:"До") });
        foreach (var bad in new [] { "../unsafe", new string('x',33), "a\u202eb", "a\nb", "  space " })
            Throws<InvalidDataException>(() => index.SaveChoices(new() { ["wall"] = new(Collection:bad) }));
        Check(index.ReadChoices()["wall"].Collection=="До","failed edit mutated preferences");
    }),
    ("Desktop layout map clamps, snaps and rejects unmeasured geometry", _ =>
    {
        Check(WidgetMapGeometry.Percent(-10,300,100,true)==0 && WidgetMapGeometry.Percent(305,300,100,true)==100,
            "unbounded drag");
        Check(WidgetMapGeometry.Percent(113,300,100,true)==55 && WidgetMapGeometry.Percent(113,300,100,false)==57,
            "edge or snap wrong");
        Check(WidgetMapGeometry.Percent(0,100,100,false)==null && WidgetMapGeometry.Percent(double.NaN,300,100,true)==null,
            "invalid geometry accepted");
    }),
    ("Video project accepts bounded local media subfolders, rejects private/system or escaping paths",dir =>
    {
        string source = Directory.CreateDirectory(Path.Combine(dir,"project")).FullName;
        string clips = Directory.CreateDirectory(Path.Combine(source,"media","клипы")).FullName;
        File.WriteAllBytes(Path.Combine(clips,"day.mp4"),MakeMp4Structure());
        var library = new WallpaperProjects(dir);
        string Import(string f) {
            File.WriteAllText(Path.Combine(source,"project.json"),System.Text.Json.JsonSerializer.Serialize(new {type="video",file=f}));
            return library.Import(source, default).Single();
        }
        foreach (var bad in new[] {"media/../file.mp4","/clip.mp4","media//day.mp4","NUL/clip.mp4",
            "CONIN$/clip.mp4","LPT¹/clip.mp4","data./file.mp4","a/b/c/d/e.mp4","file:stream.mp4"})
            Check(Import(bad).Contains("заблокирован"),"unsafe path was accepted");
        Check(Import("media/клипы/day.mp4").Contains("добавлено") && library.List().Length==1,"nested project not imported");
        Check(Import(@"media\клипы\day.mp4").Contains("дубликат"),"Windows path separator mismatch");
    }),
    ("Unified library preserves GIF copies and rejects replacement", dir =>
    {
        var catalog = new StudioLibrary(dir);
        string path = Path.Combine(dir, "cloud.gif");
        File.WriteAllBytes(path, MakeGif(2));
        Throws<InvalidDataException>(() => catalog.AddGif(path, _ => throw new InvalidDataException()));
        Check(catalog.List([], []).Length == 0, "rejected GIF published");
        Check(catalog.AddGif(path,null,out var newKey) && !catalog.AddGif(path,null,out var duplicateKey) && duplicateKey==null,"GIF duplicate cannot supply assignment identity");
        var entry = catalog.List([], []).Single();
        Check(newKey==entry.Key,"GIF publication receipt matches actual catalog key");
        Check(entry.Matches("CLOUD") && entry.Matches("gif") && entry.Animation != path, "GIF catalog entry");
        Check(StudioLibrary.ReadAnimation(entry.Animation!).FrameMilliseconds.Length == 2, "GIF read");
        File.WriteAllBytes(entry.Animation!, MakeGif(3));
        Throws<InvalidDataException>(() => StudioLibrary.ReadAnimation(entry.Animation!));
        Check(File.ReadAllBytes(path).SequenceEqual(MakeGif(2)), "source modified");
    }),
    ("Studio choices persist separately per screen and reject invalid settings", dir =>
    {
        var catalog = new StudioLibrary(dir);
        catalog.SaveChoices(new() { ["id"] = new(Favorite:true), ["id|display"] = new(Fit:2, Speed:1.75) });
        var data = new StudioLibrary(dir).ReadChoices();
        Check(data["id"].Favorite && data["id|display"].Fit == 2 && data["id|display"].Speed == 1.75, "choices");
        File.WriteAllText(Path.Combine(dir, "gallery-v1.json"), """{"x":{"Speed":7}}""");
        Throws<InvalidDataException>(() => catalog.ReadChoices());
    }),
    ("Launcher manifest hints stay advisory, bounded and reject traversal", dir =>
    {
        string steam = Directory.CreateDirectory(Path.Combine(dir, "steamapps")).FullName;
        string epic = Directory.CreateDirectory(Path.Combine(dir, "epic")).FullName;
        string gog = Directory.CreateDirectory(Path.Combine(dir, "gog")).FullName;
        File.WriteAllText(Path.Combine(steam, "appmanifest_100.acf"), """
            "AppState"
            {
                "name" "Steam example"
                "installdir" "SteamExample"
            }
            """);
        File.WriteAllText(Path.Combine(steam, "appmanifest_200.acf"), """
            "AppState"
            {
                "name" "Do not follow"
                "installdir" "..\Other"
            }
            """);
        var steamHint = LauncherGameHints.Scan(steam, GameLauncher.Steam).Single();
        Check(steamHint.Name == "Steam example" && steamHint.Folder == Path.Combine(steam, "common", "SteamExample") &&
              steamHint.Executable == null, "an ambiguous Steam executable was guessed");
        File.WriteAllText(Path.Combine(epic, "game.item"), System.Text.Json.JsonSerializer.Serialize(new
        {
            DisplayName = "Epic example", InstallLocation = Path.Combine(dir, "installed"), LaunchExecutable = @"bin\game.exe"
        }));
        File.WriteAllText(Path.Combine(epic, "corrupt.item"), "{invalid");
        var epicHint = LauncherGameHints.Scan(epic, GameLauncher.Epic).Single();
        Check(epicHint.Executable == Path.Combine(dir, "installed", "bin", "game.exe"), "Epic relative manifest path mismatch");
        File.WriteAllText(Path.Combine(gog, "goggame-1.info"), """
            {"name":"GOG example","playTasks":[{"type":"File","isPrimary":true,"path":"game.exe"}]}
            """);
        File.WriteAllText(Path.Combine(gog, "goggame-2.info"), """
            {"name":"Unsafe","playTasks":[{"type":"File","isPrimary":true,"path":"../other.exe"}]}
            """);
        var gogHints = LauncherGameHints.Scan(gog, GameLauncher.Gog);
        Check(gogHints.Single(x => x.Name == "GOG example").Executable == Path.Combine(gog, "game.exe") &&
              gogHints.Single(x => x.Name == "Unsafe").Executable == null, "GOG hint escaped its manifest directory");
    }),
    ("Gaming library keeps separate opt-in flags and bounded private history", dir =>
    {
        var store = new GameLibraryStore(dir);
        Check(store.Load() == null, "an absent library blocked migration");
        var first = new GameProfile("First", @"D:\Games\One\same.exe", true);
        var second = new GameProfile("Second", @"D:\Games\Two\same.exe");
        var data = new GameLibraryData([], []).Put(first).Put(second);
        data = data.Put(first with { Name = "Renamed", Executable = first.Executable.ToUpperInvariant() });
        Check(data.Games.Length == 2 && data.Games[0].Auto && !data.Games[1].Auto &&
              data.Games[1].Executable == second.Executable, "individual path settings were confused");
        var date = DateTimeOffset.UtcNow;
        for (int i = 0; i < 50; i++) data = data.Record(new("Renamed", date, i));
        store.Save(data);
        var read = store.Load()!;
        Check(read.History.Length == GameLibraryData.HistoryLimit && read.History[0].Seconds == 49 &&
              read.Remove(second.Executable).Games.Single().Name == "Renamed", "history, deletion or label mismatch");
        Throws<InvalidDataException>(() => store.Save(read with { Games = [first, first] }));
        Check(store.Load()!.Games.Length == 2, "invalid save overwrote game library");
    }),
    ("Game histories and verified launches remain independent across simultaneous profiles",GameTimelineChecks.Run),
    ("Stable game process replacement splits only its own history",GameTimelineChecks.ValidateReplacement),
    ("Durable game history survives restart before and after the authoritative write",GameTimelineChecks.ValidateHistoryOutbox),
    ("Game history recovery preserves malformed, future and independently changed journals",GameTimelineChecks.RejectInvalidHistoryJournal),
    ("Multiple opted-in games preserve automatic boost during overlap and uncertain identity", _ =>
    {
        var automation = new GameBoostAutomation();
        var a = new GameProcessGeneration(101, 1000);
        var b = new GameProcessGeneration(102, 1100);
        var firstRunning = GameLibraryData.MergePresence([GamePresence.Running, GamePresence.NotRunning]);
        Check(automation.Observe(firstRunning, false, a) == GameBoostAction.Nothing &&
              automation.Observe(firstRunning, false, a) == GameBoostAction.Enter &&
              automation.Observe(GameLibraryData.MergePresence([GamePresence.NotRunning, GamePresence.Running]), true, b) == GameBoostAction.Nothing &&
              automation.Observe(GameLibraryData.MergePresence([GamePresence.NotRunning, GamePresence.Unknown]), true) == GameBoostAction.Nothing &&
              automation.Observe(GameLibraryData.MergePresence([GamePresence.NotRunning, GamePresence.NotRunning]), true) == GameBoostAction.Nothing &&
              automation.Observe(GameLibraryData.MergePresence([GamePresence.NotRunning, GamePresence.NotRunning]), true) == GameBoostAction.Exit,
              "boost stopped while an approved game was running or state was uncertain");
    }),
    ("Wallpaper playlists persist independently per monitor and reject stale identities", dir =>
    {
        var store = new WallpaperPlaylistStore(dir);
        var data = store.Load();
        Check(data.Lists.Length == 0 && data.Displays.Count == 0, "missing profile not empty");
        string longKey = new('x', 130);
        var first = new WallpaperPlaylist(Guid.NewGuid().ToString("N"), "Первый", 10, true, ["b", "a", longKey]);
        var second = new WallpaperPlaylist(Guid.NewGuid().ToString("N"), "Второй", 86400, false, ["c"]);
        var example = new WallpaperPlaylistData([first, second], new()
        {
            ["display-one"] = new(first.Id, "b"),
            ["display-two"] = new(second.Id, "c")
        });
        store.Save(example);
        var restored = store.Load();
        Check(restored.Displays["display-one"].LastKey == "b" && restored.Displays["display-two"].PlaylistId == second.Id &&
              restored.Lists[0].Shuffle && restored.Lists[0].Seconds == 10 && restored.Lists[0].Keys.SequenceEqual(["b", "a", longKey]),
            "scope, cursor or order lost");
        var path = Path.Combine(dir, "wallpaper-playlists-v1.json");
        var before = File.ReadAllBytes(path);
        Throws<InvalidDataException>(() => store.Save(example with { Lists = [first with { Keys = ["a", "a"] }, second] }));
        Throws<InvalidDataException>(() => store.Save(example with { Lists = [first] }));
        Throws<InvalidDataException>(() => store.Save(example with { Lists = [first with { Seconds = 1 }, second] }));
        Check(File.ReadAllBytes(path).SequenceEqual(before), "invalid change overwrote last saved lists");
    }),
    ("Wallpaper playlists skip rejected entries, resume cursor and shuffle without immediate repetition", _ =>
    {
        var rejected = new HashSet<string> { "b" };
        var order = new WallpaperPlaylistOrder(["a", "b", "c"], false);
        Check(order.Next("a", rejected, false).SequenceEqual(["c"]) &&
              order.Next("c", rejected, true).SequenceEqual(["c", "a"]) &&
              !order.Next("a", new HashSet<string> { "b", "c" }, false).Any(), "ordered traversal ignored skips or cursor");
        var shuffled = new WallpaperPlaylistOrder(["a", "b", "c", "d"], true, new Random(11));
        string initial = "a", last = initial;
        var bag = new HashSet<string>();
        for (int i = 0; i < 3; i++)
        {
            string key = shuffled.Next(last, new HashSet<string>(), false).First();
            Check(key != last && bag.Add(key), "item repeated before consuming its round");
            last = key;
        }
        Check(!bag.Contains(initial) && shuffled.Next(last, new HashSet<string>(), false).First() != last, "shuffle repeated the current item");
    }),
    ("Gaming parks an owned playlist clock and never consumes suspended time", _ =>
    {
        var clock = new WallpaperPlaylistClock(10);
        clock.Reset(1000,false);
        Check(!clock.Advance(4000,false),"partial active interval");
        clock.RebaseSuspension(4200,true);
        clock.RebaseSuspension(700000,false);
        Check(!clock.Advance(706999,false) && clock.Advance(707000,false),"gaming time incorrectly replaced remaining dwell");
        Check(!clock.Advance(1400000,false),"catch-up rotated the consumed clock a second time");

        clock.ParkTransition(1500000,true);
        clock.RebaseSuspension(1600000,false);
        Check(!clock.Advance(1609999,false) && clock.Advance(1610000,false),
            "an interrupted preparation left its consumed due event permanently disarmed");

        clock.Reset(1000,true);
        clock.RebaseSuspension(6000,true);
        clock.RebaseSuspension(700000,true);
        Check(!clock.Advance(900000,true),"exit removed a surviving manual hold");
        clock.RebaseSuspension(900000,false);
        Check(!clock.Advance(909999,false) && clock.Advance(910000,false),"manual pause time advanced the playlist");
    }),
    ("Wallpaper playlist intervals pause without catch-up after lock or fullscreen", _ =>
    {
        var clock = new WallpaperPlaylistClock(10);
        clock.Reset(1000, false);
        Check(!clock.Advance(4000, false) && !clock.Advance(5000, true), "interval elapsed too soon");
        Check(!clock.Advance(50_000, true) && !clock.Advance(60_000, false), "suspended time advanced playlist");
        Check(!clock.Advance(66_999, false) && clock.Advance(67_000, false) && !clock.Advance(80_000, false),
            "clock did not retain remaining time or fired twice");
    }),
    ("Wallpaper profiles enforce geometry and peak source cadence without reducing Ultra compatibility", _ =>
    {
        var eco = WallpaperPlaybackLimits.For(WallpaperQuality.Eco);
        var balanced = WallpaperPlaybackLimits.For(WallpaperQuality.Balanced);
        var quality = WallpaperPlaybackLimits.For(WallpaperQuality.Quality);
        var ultra = WallpaperPlaybackLimits.For(WallpaperQuality.Ultra);
        var custom = WallpaperPlaybackLimits.For(WallpaperQuality.Custom, 1080, 24);
        Check(eco.AllowsVideo(new(720, 1280, 1, 30, 30)) && eco.GifFps == 15 &&
              !eco.AllowsVideo(new(1280, 720, 1, 29, 60)) && !eco.AllowsGeometry(1920, 1080),
            "Eco accepted a fast cadence or oversized source and rejected valid portrait");
        Check(balanced.AllowsVideo(new(1920, 1080, 1, 29.97, 30)) && !balanced.AllowsGeometry(2560, 1440),
            "Balanced cap did not hold");
        Check(quality.AllowsVideo(new(2560, 1440, 1, 59.94, 60)) && quality.GifFps == 30 &&
              !quality.AllowsGeometry(3840, 2160), "Quality cap did not hold");
        Check(ultra.AllowsGeometry(3840, 2160) && ultra.AllowsGeometry(2880, 2880) &&
              !ultra.AllowsGeometry(3840, 2161), "Ultra changed the established pixel budget");
        Check(custom.AllowsVideo(new(1080, 1920, 1, 20, 24)) && custom.GifFps == 24 &&
              !custom.AllowsVideo(new(1920, 1080, 1, 30, 30)) && !custom.AllowsVideo(new(1920, 1080, 1, 1, double.NaN)),
            "Custom rate did not hold");
        Throws<ArgumentOutOfRangeException>(() => WallpaperPlaybackLimits.For(WallpaperQuality.Custom, 1600, 120));
        using var sample = new MemoryStream(MakeMp4Structure());
        var metadata = Mp4PreviewProbe.Inspect(sample);
        Check(metadata.PeakFps == 30 && metadata.AverageFps == 30 && sample.Position == 0,
            "streaming probe failed to report source cadence");
        using var variable = new MemoryStream(MakeMp4Structure(mixedCadence: true));
        var mixed = Mp4PreviewProbe.Inspect(variable);
        Check(mixed.AverageFps == 30 && mixed.PeakFps == 60 &&
              !balanced.AllowsVideo(mixed) && ultra.AllowsVideo(mixed),
            "average rate hid faster samples from the profile");
    }),
    ("Wallpaper profiles preserve old preferences and are scoped by wallpaper and monitor", dir =>
    {
        var library = new StudioLibrary(dir);
        File.WriteAllText(Path.Combine(dir, "gallery-v1.json"), """{"wall|one":{"Fit":2,"Speed":1.5}}""");
        var choices = library.ReadChoices();
        Check(choices["wall|one"] == new StudioChoice(Fit:2, Speed:1.5), "legacy preferences changed");
        choices["wall|one"] = choices["wall|one"] with { Quality = WallpaperQuality.Eco };
        choices["wall|two"] = new(Quality: WallpaperQuality.Custom, CustomSize: 1440, CustomRate: 24);
        library.SaveChoices(choices);
        var read = library.ReadChoices();
        Check(read["wall|one"].Quality == WallpaperQuality.Eco && read["wall|one"].Speed == 1.5 &&
              read["wall|two"] == choices["wall|two"], "settings were overwritten across monitors");
        Throws<InvalidDataException>(() => library.SaveChoices(new() { ["invalid"] = new(CustomRate: 120) }));
        Check(library.ReadChoices()["wall|two"] == choices["wall|two"], "invalid save overwrote stored preferences");
    }),
    ("Wallpaper lock, fullscreen and Gaming Boost never override manual pause", _ =>
    {
        for (int mask = 0; mask < 16; mask++)
            Check(WallpaperPlaybackLimits.ShouldPause((mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0, (mask & 8) != 0) ==
                  (mask != 0), "pause reasons did not compose");
    }),
    ("Streaming UHD bounds reject excessive resolution and input size", dir =>
    {
        var data = MakeMp4Structure();
        int offset = data.AsSpan().IndexOf("avc1"u8) + 28;
        void Geometry(ushort width, ushort height)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), width);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset+2), height);
        }
        foreach (var width in new ushort[]{2560,3840})
        {
            Geometry(width,(ushort)(width*9/16));
            using var input = new MemoryStream(data);
            Check(Mp4PreviewProbe.Inspect(input).Width == width && input.Position == 0, "resolution");
        }
        Geometry(3840,2161);
        Throws<InvalidDataException>(() => Mp4PreviewProbe.Parse(data));
        using var huge = File.Create(Path.Combine(dir,"too-large.mp4"));
        huge.SetLength(Mp4PreviewProbe.MaxBytes+1L);
        Throws<InvalidDataException>(() => Mp4PreviewProbe.Inspect(huge));
    }),
    ("MP4 extended duration boundary and standalone import", dir =>
    {
        var media = MakeMp4Structure(seconds: 180);
        Check(Mp4PreviewProbe.Parse(media).Seconds == 180, "180 seconds rejected");
        Throws<InvalidDataException>(() => Mp4PreviewProbe.Parse(MakeMp4Structure(seconds:181)));
        var path = Path.Combine(dir, "standalone.mp4");
        File.WriteAllBytes(path,media);
        var library = new WallpaperProjects(dir);
        library.ImportVideo(path,default,out var newKey);
        Check(library.List().Single().Info.Title == "standalone", "missing video");
        Check(new StudioLibrary(dir).List([],library.List()).Single().Key==newKey &&
            library.ImportVideo(path,default,out var duplicateKey)=="дубликат" && duplicateKey==null,"MP4 first receipt identifies published catalog entry only");
    }),
    ("Local project import persists metadata, deduplicates content and preserves sources", dir =>
    {
        string source = Directory.CreateDirectory(Path.Combine(dir, "431960", "123")).FullName;
        var library = new WallpaperProjects(dir);
        string video = Path.Combine(source, "clip.mp4");
        var data = MakeMp4Structure();
        File.WriteAllBytes(video, data);
        File.WriteAllText(Path.Combine(source, "project.json"),
            """{"type":"Video","file":"clip.mp4","title":"Forest","author":"A","description":"D"}""");
        library.Import(Path.Combine(dir, "431960"), default);
        Check(library.Import(source, default).Single().Contains("дубликат"), "duplicate accepted");
        var item = new WallpaperProjects(dir).List().Single();
        Check(item.Info == new ProjectInfo("Forest", "A", "D") && item.Path != video &&
            File.ReadAllBytes(item.Path).SequenceEqual(data) && File.ReadAllBytes(video).SequenceEqual(data), "copy mismatch");
    }),
    ("Unsupported content, traversal, missing and duplicate keys never create media", dir =>
    {
        string source = Directory.CreateDirectory(Path.Combine(dir, "project")).FullName;
        File.WriteAllBytes(Path.Combine(dir, "outside.mp4"), MakeMp4Structure());
        var library = new WallpaperProjects(dir);
        foreach (var json in new[] {
            """{"type":"video","file":"../outside.mp4"}""", """{"type":"web","file":"index.html"}""",
            """{"type":"scene","file":"scene.pkg"}""", """{"type":"video","file":"clip.exe"}""",
            """{"type":"video"}""", """{"type":"video","type":"web"}""", "{" })
        {
            File.WriteAllText(Path.Combine(source, "project.json"), json);
            Check(library.Import(source, default).Length == 1 && library.List().Length == 0, "unsafe import");
        }
        Throws<OperationCanceledException>(() => library.Import(source, new CancellationToken(true)));
    }),
    ("System Care dry run excludes locked, recent and unknown files and preserves bytes", dir =>
    {
        string root = Directory.CreateDirectory(Path.Combine(dir, "mp4-preview-cache")).FullName;
        string Add(bool old)
        {
            string path = Path.Combine(root, $"preview-{Guid.NewGuid():N}.mp4");
            File.WriteAllBytes(path, new byte[123]);
            if (old) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-10));
            return path;
        }
        string eligible = Add(true);
        Add(false);
        File.WriteAllText(Path.Combine(root, "personal.txt"), "keep");
        using var locked = File.Open(Add(true), FileMode.Open, FileAccess.Read, FileShare.None);
        Check(SystemCare.AnalyzePreviewCache(dir, default) == new CacheEstimate(1, 123, 3, false), "dry run mismatch");
        Check(File.ReadAllBytes(eligible).Length == 123 && Directory.GetFiles(root).Length == 4, "dry run mutated data");
        Throws<OperationCanceledException>(() => SystemCare.AnalyzePreviewCache(dir, new CancellationToken(true)));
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
        Throws<InvalidDataException>(() => Mp4PreviewProbe.Parse(MakeMp4Structure(delta: 499)));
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
    ("Game Boost enters only on two sightings of one generation and exits on two misses", _ =>
    {
        var boost = new GameBoostAutomation();
        var generation = new GameProcessGeneration(101, 1000);
        Check(boost.Observe(GamePresence.Unknown, false) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.NotRunning, false) == GameBoostAction.Nothing,
            "Unverified activity started gaming mode.");
        Check(boost.Observe(GamePresence.Running, false, generation) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Running, false, generation) == GameBoostAction.Enter &&
            boost.Observe(GamePresence.Running, true, generation) == GameBoostAction.Nothing,
            "Activation was not generation-bound and one-shot.");
        Check(boost.Observe(GamePresence.NotRunning, true) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Unknown, true) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.NotRunning, true) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.NotRunning, true) == GameBoostAction.Exit,
            "Uncertain identity was mistaken for a confirmed exit.");
    }),
    ("Game Boost does not undo a manual session or early user stop", _ =>
    {
        var boost = new GameBoostAutomation();
        var generation = new GameProcessGeneration(101, 1000);
        boost.OnManualToggle(false);
        Check(boost.Observe(GamePresence.Running, true, generation) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.NotRunning, true) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.NotRunning, true) == GameBoostAction.Nothing,
            "An automatic observer took over a user-started session.");
        Check(boost.Observe(GamePresence.Running, false, generation) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Running, false, generation) == GameBoostAction.Enter, "Verified game was ignored.");
        boost.OnManualToggle(true);
        for (int i = 0; i < 6; i++)
            Check(boost.Observe(GamePresence.Unknown, false) == GameBoostAction.Nothing, "Unknown released a manual stop.");
        Check(boost.Observe(GamePresence.Running, false, generation) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Running, false, generation) == GameBoostAction.Nothing,
            "Automatic mode fought a manual stop.");
        boost.Observe(GamePresence.NotRunning, false);
        boost.Observe(GamePresence.NotRunning, false);
        Check(boost.Observe(GamePresence.Running, false, generation) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Running, false, generation) == GameBoostAction.Enter, "Next game launch was not detected.");
    }),
    ("Disarming Game Boost stops only an auto-started session", _ =>
    {
        var boost = new GameBoostAutomation();
        var generation = new GameProcessGeneration(101, 1000);
        Check(boost.Disarm(true) == GameBoostAction.Nothing, "Disarm stopped a manual session.");
        Check(boost.Observe(GamePresence.Running, false, generation) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Running, false, generation) == GameBoostAction.Enter &&
            boost.Disarm(true) == GameBoostAction.Exit && boost.Disarm(true) == GameBoostAction.Nothing,
            "Disarm did not release its own session exactly once.");
    }),
    ("Game Boost rejects identity loss, PID reuse and stale warm-up", _ =>
    {
        var boost = new GameBoostAutomation();
        var a = new GameProcessGeneration(101, 1000);
        var b = new GameProcessGeneration(101, 2000);
        Check(boost.Observe(GamePresence.Running, false) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Running, false) == GameBoostAction.Nothing,
            "Positive signal without identity started Game Boost.");
        Check(boost.Observe(GamePresence.Running, false, a) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Running, false, b) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Unknown, false) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Running, false, b) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Running, false, b, consecutive: false) == GameBoostAction.Nothing,
            "Process reuse, missing observations or a stale sample inherited a warm-up.");
        boost.ResetEvidence();
        Check(boost.Observe(GamePresence.Running, false, b) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Running, false, b) == GameBoostAction.Enter, "Warm-up did not recover.");
    }),
    ("Game Boost bounds unconfirmed auto sessions without exiting manual mode", _ =>
    {
        var boost = new GameBoostAutomation();
        var generation = new GameProcessGeneration(101, 1000);
        boost.Observe(GamePresence.Running, false, generation);
        Check(boost.Observe(GamePresence.Running, false, generation) == GameBoostAction.Enter, "Auto fixture did not start.");
        Check(boost.Observe(GamePresence.Unknown, true) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.NotRunning, true) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Unknown, true) == GameBoostAction.Nothing &&
            boost.Observe(GamePresence.Unknown, true, consecutive: false) == GameBoostAction.ExitUnconfirmed &&
            boost.Observe(GamePresence.Unknown, true) == GameBoostAction.Nothing,
            "Unknown was counted as exit or held an unconfirmed owned session.");
        boost.OnManualToggle(false);
        for (int i = 0; i < 6; i++)
            Check(boost.Observe(GamePresence.Unknown, true) == GameBoostAction.Nothing, "Unknown stopped a manual session.");
    }),
    ("Live wallpaper refresh accepts only an unchanged local static backdrop", dir =>
    {
        string path = Path.Combine(dir, "current.png");
        File.WriteAllBytes(path, MakePng(red: 51));
        var state = new DesktopWallpaperState("display-A", path, true);
        var backdrop = StaticBackdropRefresh.Capture(state, 4, 1)!;
        Check(backdrop is not null && backdrop.Matches(state, 4, 1) &&
            backdrop.DisplayId == state.DisplayId && backdrop.Path == path, "Valid static wallpaper was not accepted.");
        Check(StaticBackdropRefresh.Capture(state, 5, 1) is null && StaticBackdropRefresh.Capture(state, 4, 0) is null &&
            StaticBackdropRefresh.Capture(state, 4, 3) is null && StaticBackdropRefresh.Capture(state, 4, 5) is null &&
            StaticBackdropRefresh.Capture(state with { IsRestorable = false }, 4, 1) is null,
            "Span, hidden, slideshow, disabled or unsupported background was eligible.");
    }),
    ("Live wallpaper refresh does not overwrite new assignments or modes", dir =>
    {
        string path = Path.Combine(dir, "before.png"), other = Path.Combine(dir, "after.png");
        File.WriteAllBytes(path, MakePng(red: 51));
        File.WriteAllBytes(other, MakePng(red: 82));
        var state = new DesktopWallpaperState("display-A", path, true);
        var backdrop = StaticBackdropRefresh.Capture(state, 4, 1)!;
        Check(!backdrop.Matches(state with { Path = other }, 4, 1) &&
            !backdrop.Matches(state with { DisplayId = "display-B" }, 4, 1) &&
            !backdrop.Matches(state, 2, 1) && !backdrop.Matches(state, 4, 3) &&
            !backdrop.Matches(null, 4, 1), "An external reassignment, display or mode change was accepted.");
    }),
    ("Live wallpaper refresh declines missing and replaced originals", dir =>
    {
        string path = Path.Combine(dir, "current.png");
        var state = new DesktopWallpaperState("display-A", path, true);
        Check(StaticBackdropRefresh.Capture(state, 4, 1) is null, "A missing pre-test wallpaper was accepted.");
        File.WriteAllBytes(path, MakePng(red: 51));
        var backdrop = StaticBackdropRefresh.Capture(state, 4, 1)!;
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-1));
        Check(!backdrop.Matches(state, 4, 1), "An in-place edited wallpaper was accepted.");
        File.Delete(path);
        Check(!backdrop.Matches(state, 4, 1), "A removed original was accepted.");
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
    ("Desktop power fields share existing label semantics and distinguish failure, AC and zero charge", _ =>
    {
        Check(WidgetPowerLabel.DesktopFields(new(1,8,63)) == ("63 %", "заряжается"), "charging detail");
        Check(WidgetPowerLabel.DesktopFields(new(0,4,0)) == ("0 %", "без сети"), "valid zero charge");
        Check(WidgetPowerLabel.DesktopFields(new(1,128,100)) == ("От сети", "батарея не обнаружена"), "ordinary desktop no battery");
        Check(WidgetPowerLabel.DesktopFields(new(255,128,100)) == ("—", "Батарея не обнаружена"), "battery absent, source unknown");
        Check(WidgetPowerLabel.DesktopFields(new(1,255,100)) == ("От сети", "заряд неизвестен"), "unknown battery not 100");
        Check(WidgetPowerLabel.DesktopFields(new(255,0,71)) == ("71 %", "Источник питания неизвестен"), "known charge but source unavailable");
        Check(WidgetPowerLabel.DesktopFields(new(255,255,255)) == ("—", WidgetPowerLabel.Unavailable), "unknown flag data");
        Check(WidgetPowerLabel.DesktopFields(null) == ("—", WidgetPowerLabel.Unavailable), "provider unavailable");
        Check(WidgetPowerLabel.DesktopFields(new(0,8,12)) == ("12 %", "без сети"), "inconsistent charging indication");
    }),
    ("Power-only reads share a 30 second cache and preserve the existing quiet widget scheduler", _ =>
    {
        int calls = 0; long tick = 1000; WidgetPowerReading? next = new(1,8,63);
        var cache = new WidgetResourceSnapshot<WidgetPowerReading?>(() => { calls++; return next; }, () => tick, WidgetPowerLabel.SampleIntervalMs);
        var first = cache.Get();
        Check(first.Value == next && cache.Get() == first && calls == 1, "duplicate power cards re-read");
        tick += 29_999; next = null;
        Check(cache.Get() == first && calls == 1, "cache exceeded sample cadence");
        tick++;
        Check(cache.Get().Value is null && calls == 2, "stale prior result survived provider failure");
        Check(DesktopWidgetTickPolicy.Delay(true,false,null,null,5000) == DesktopWidgetTickPolicy.QuietMs &&
            DesktopWidgetTickPolicy.Delay(false,false,null,null,0) == DesktopWidgetTickPolicy.QuietMs, "power card forces fast sampling");
    }),
    ("A built-in power widget with copies is declarative, bounded, and preserves a nonempty V19 rollback", root =>
    {
        string profile = Directory.CreateDirectory(Path.Combine(root,"desktop-power-layout")).FullName;
        byte[] old = System.Text.Encoding.UTF8.GetBytes("""[{"Kind":"clock","Display":"QA","X":0,"Y":100,"Scale":80,"Locked":true}]""");
        string live = Path.Combine(profile,DesktopWidgetRollback.LayoutName);
        File.WriteAllBytes(live,old);
        var legacy = JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(old,DesktopWidgetLayout.Json)!;
        Check(DesktopWidgetLayout.IsValid(legacy) && JsonSerializer.SerializeToUtf8Bytes(legacy).SequenceEqual(old), "legacy roundtrip");
        DesktopWidgetPlacement[] newKind = [.. legacy, new("power","QA",100,100)];
        byte[] next = JsonSerializer.SerializeToUtf8Bytes(newKind);
        Check(DesktopWidgetLayout.IsValid(newKind) && !DesktopWidgetRollback.IsV19Readable(next), "older power layout silently accepted");
        DesktopWidgetRollback.PreserveBeforeWrite(profile,old,next);
        Check(File.ReadAllBytes(live).SequenceEqual(old), "rollback helper mutated prior layout");
        File.WriteAllBytes(live,next); // owned fixture replaces its own file after preserving prior bytes
        var copy = DesktopWidgetRollback.ReadExportCopy(profile);
        Check(copy?.Source == DesktopWidgetRollback.CopySource.FrozenRollback && copy.Bytes.SequenceEqual(old), "lost old nonempty board");
        DesktopWidgetPlacement[] withCopy = [.. newKind, new("power","QA2",50,50,Slot:1,Panel:2,Font:1)];
        Check(DesktopWidgetLayout.Import(DesktopWidgetLayout.Export(withCopy)).SequenceEqual(withCopy), "power copy/style roundtrip");
        Check(!DesktopWidgetLayout.IsValid([.. newKind,new("power","QA2",50,50)]) &&
            !DesktopWidgetLayout.IsValid([.. newKind,new("power","QA2",50,50,Slot:10)]), "duplicate or excessive slot accepted");
        try { DesktopWidgetLayout.Import("""{"Schema":1,"Cards":[{"Kind":"power","Display":"QA","X":0,"Y":0,"Script":"denied"}]}"""u8); throw new InvalidOperationException("script accepted"); }
        catch (JsonException) {}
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
        var frequent=default(EffectsOffset);for(int i=0;i<6;i++)frequent=EffectsParallax.Step(frequent,target,50);
        var sparse=EffectsParallax.Step(default,target,300);
        Check(Math.Abs(frequent.X-sparse.X)<1e-10&&Math.Abs(frequent.Y-sparse.Y)<1e-10,"elapsed response depends on callback rate");
        var reset=EffectsParallax.Step(sparse,default,850);
        Check(Math.Abs(reset.X)<.08&&Math.Abs(reset.Y)<.08&&EffectsParallax.Step(target,default,0)==target&&EffectsParallax.Step(target,default,double.NaN)==target,"pause or single delayed return changed logical response");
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
        foreach (var scenario in new[] { "native-v6", "changed-list", "legacy" })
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
                        actual.Summaries is [{ Name: "Test RGB", Vendor: "Fixture" }], "read-only negotiated metadata was incorrect");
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
    ("Offline Workshop combines text, category and compatibility filters", _ =>
    {
        var current = new Version(0, 8, 0);
        Check(WorkshopOfflineCatalog.Search("  МОРОЗ ", WorkshopSampleKind.Appearance, true, current)
            is [{ Sample.Title: "Морозный вечер", Compatible: true }], "catalog search or category selection was wrong");
        Check(WorkshopOfflineCatalog.Search(null, WorkshopSampleKind.Widgets, false, current) is [{ Compatible: false }] &&
            WorkshopOfflineCatalog.Search(null, WorkshopSampleKind.Widgets, true, current).Count == 0 &&
            WorkshopOfflineCatalog.Search(null, WorkshopSampleKind.Widgets, true, new(0, 9, 0)).Count == 1,
            "compatibility filter did not consult the version");
        Check(WorkshopOfflineCatalog.Search(new string('f', 81), WorkshopSampleKind.All, false, current).Count == 0,
            "search input cap was not applied");
    }),
    ("Workshop authenticates exact metadata and checks matching assets offline", _ =>
    {
        using var signer = System.Security.Cryptography.RSA.Create(2048);
        using var other = System.Security.Cryptography.RSA.Create(2048);
        byte[] key = signer.ExportSubjectPublicKeyInfo();
        byte[] asset = [1, 2, 3];
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(asset));
        byte[] Manifest(string path = "assets/sample.png", string minimum = "0.8.0") =>
            System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new
            {
                schema = 1, id = "qa-sample", title = "Sample", minimumApp = minimum,
                assets = new[] { new { path, size = 3, sha256 = hash } }
            }));
        byte[] Sign(byte[] data) => signer.SignData(data, System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pss);
        var original = Manifest();
        var signature = Sign(original);
        var verified = WorkshopTrust.Verify(original, signature, key, new(0, 8, 0));
        Check(verified is { Verdict: WorkshopVerdict.Accepted, Metadata: { Id: "qa-sample" } } &&
            WorkshopTrust.VerifyAsset(verified.Metadata.Assets[0], asset) &&
            !WorkshopTrust.VerifyAsset(verified.Metadata.Assets[0], [1, 2, 4]), "asset identity was not checked");
        Check(WorkshopTrust.Verify(original, signature, other.ExportSubjectPublicKeyInfo(), new(0, 8, 0)).Verdict == WorkshopVerdict.Untrusted &&
            WorkshopTrust.Verify(Manifest(minimum: "0.8.1"), signature, key, new(0, 8, 0)).Verdict == WorkshopVerdict.Untrusted,
            "a different key or altered manifest was accepted");
        byte[] wrongPath = Manifest("assets/../sample.png");
        byte[] future = Manifest(minimum: "0.9.0");
        byte[] reserved = Manifest("assets/con.png");
        Check(WorkshopTrust.Verify(wrongPath, Sign(wrongPath), key, new(0, 8, 0)).Verdict == WorkshopVerdict.InvalidMetadata &&
            WorkshopTrust.Verify(reserved, Sign(reserved), key, new(0, 8, 0)).Verdict == WorkshopVerdict.InvalidMetadata &&
            WorkshopTrust.Verify(future, Sign(future), key, new(0, 8, 0)).Verdict == WorkshopVerdict.Incompatible,
            "unsafe path or incompatible version passed despite signing");
    }),
    ("Shell contribution registry rejects collisions and scopes QA declarations", _ =>
    {
        var shell = new ShellComposition(
            [new("overview", "foundation", true), new("effects", "effects", false)],
            [new("--qa-effects-motion", "effects", QaExecutionScope.HostedIsolated),
             new("--qa-effects-secondary", "effects", QaExecutionScope.LocalSecondary)]);
        Check(shell.FindVisible("overview") is { Module: "foundation" } && shell.FindVisible("effects") is null &&
            shell.FindVisible("unknown") is null, "unregistered or hidden route appeared");
        Check(shell.MatchQa("--qa-effects-motion", QaExecutionScope.HostedIsolated) is not null &&
            shell.MatchQa("--qa-effects-motion", QaExecutionScope.LocalSecondary) is null &&
            shell.MatchQa("--QA-effects-secondary", QaExecutionScope.LocalSecondary) is null,
            "a QA command escaped its declared exact matching scope");
        Throws<InvalidOperationException>(() => new ShellComposition(
            [new("effects", "effects", true), new("effects", "foundation", true)], []));
        Throws<InvalidOperationException>(() => new ShellComposition([],
            [new("--qa-effects-motion", "effects", QaExecutionScope.HostedIsolated),
             new("--qa-effects-motion", "other", QaExecutionScope.LocalSecondary)]));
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

tests = [.. tests, .. ConnectPackageChecks.All, ("Desktop STOP waits for opening, decoder and pinned resources", _ => DesktopRetirementChecks.Verify().GetAwaiter().GetResult())];
var sandbox = Path.Combine(Path.GetTempPath(), "nexora-foundation-tests", Guid.NewGuid().ToString("N"));
tests = [.. tests, ("Wallpaper resume stays hidden to a fresh commit and bounds single-reader recovery", _ => DesktopWallpaperResumeChecks.Verify())];
tests = [.. tests, ("Independent two-monitor snapshot and aggregate media caps", DesktopPairWorkerChecks.Verify), ("Independent paired target finite recovery and holds", _=>DesktopPairWorkerChecks.Recovery()), .. DesktopGifWorkerChecks.All, ("Independent playlist immutable schema/snapshot and exact local source identity", dir => DesktopPlaylistWorkerChecks.Verify(dir, () => MakeMp4Structure())), ("Independent playlist holds preserve elapsed active time and bounded candidate order", _ => DesktopPlaylistWorkerChecks.Timing()), ("Independent wallpaper accepts only the opted-in, bound, imported selection", dir => DesktopWorkerWallpaperChecks.Verify(dir, () => MakeMp4Structure()))];
tests = [.. tests, .. NetworkDiagnosticsCases.All];
tests = [.. tests, .. CareV9Tests.All, .. CareWorkerV20Checks.All];
tests = [.. tests, .. AppearanceSequenceCatalogChecks.All, .. AppearanceReminderChecks.All, .. AppearanceDailyReminderChecks.All, .. SmartModeChecks.All, .. LocalWorkflowChecks.All, .. WorkflowCatalogChecks.All, .. ModeHandoffExportChecks.All, .. WidgetMapGestureChecks.All, .. AppearanceLocalCommandChecks.All, .. WidgetChecklistChecks.All, .. DesktopTaskProgressChecks.All, .. DesktopPhotoChecks.All, .. DesktopNoteChecks.All, .. NativeRuntimeReadOnlyChecks.All, .. DesktopWidgetPositionChecks.All];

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
static byte[] MakeMp4Structure(uint delta = 1000, bool external = false, bool wrongOffset = false, uint seconds = 1, bool mixedCadence = false)
{
    byte[] ftyp = Box("ftyp", "isom"u8.ToArray(), Word(0), "isom"u8.ToArray());
    byte[] mdat = Box("mdat", new byte[60 * seconds]);
    uint offset = wrongOffset ? 3u : (uint)ftyp.Length + 8;
    var description = new byte[78];
    description[7] = 1;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(description.AsSpan(24), 640);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(description.AsSpan(26), 360);
    byte[] video = Box("avc1", description, Box("avcC", [1, 100, 0, 31, 255, 225, 0]));
    byte[] reference = external ? Box("url ", Word(0), "https://invalid.example/"u8.ToArray()) : Box("url ", Word(1));
    byte[] timing = mixedCadence
        ? Box("stts", Word(0), Word(2), Word(15 * seconds), Word(500), Word(15 * seconds), Word(1500))
        : Box("stts", Word(0), Word(1), Word(30 * seconds), Word(delta));
    byte[] samples = Box("stbl", Box("stsd", Word(0), Word(1), video), timing,
        Box("stsz", Word(0), Word(2), Word(30 * seconds)), Box("stco", Word(0), Word(1), Word(offset)),
        Box("stsc", Word(0), Word(1), Word(1), Word(30 * seconds), Word(1)));
    byte[] minf = Box("minf", Box("dinf", Box("dref", Word(0), Word(1), reference)), samples);
    byte[] mdia = Box("mdia", Box("mdhd", new byte[12], Word(30000), Word(30000 * seconds)),
        Box("hdlr", new byte[8], "vide"u8.ToArray()), minf);
    byte[] moov = Box("moov", Box("mvhd", new byte[12], Word(30000), Word(30000 * seconds)), Box("trak", mdia));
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
    public bool RejectAtWrite { get; set; }
    public bool BackupExistedBeforeWrite { get; private set; }
    public int Writes { get; private set; }

    public DesktopWallpaperState? Read(string displayId) => displayId == State.DisplayId ? State : null;

    public bool TrySet(DesktopWallpaperState expected, string localPath)
    {
        if (RejectAtWrite || !WallpaperTransaction.SameState(expected, Read(expected.DisplayId))) return false;
        Set(expected.DisplayId, localPath);
        return true;
    }

    public void Set(string displayId, string localPath)
    {
        Writes++;
        var record = undo.Read();
        BackupExistedBeforeWrite = record is not null && File.Exists(undo.GetVerifiedBackup(record));
        State = new(displayId, localPath, true);
        if (FailAfterWrite) throw new InvalidOperationException("Simulated failure after mutation.");
    }
}

internal static class CleanupFixtureNative
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    internal static extern bool CreateHardLinkW(string newName, string existingName, IntPtr security);
}
