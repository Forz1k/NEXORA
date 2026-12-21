# NEXORA interactive QA V3

Extract the complete package before starting. Windows 10 19045+ x64 / Windows 11 x64, bundled .NET 10 Desktop. Use a standard, interactive Windows session, not the SDK or an elevated terminal. Do not mix files from different Runner versions.

Double-click **Start-Video-QA.cmd** and select one scenario, or run these commands from PowerShell in the extracted folder:

- `.\Run-Video-QA.ps1 -Scenario fixtures`: six isolated product checks (or select `care`, `gaming`, `recovery`, `wallpaper`, `widgets`, `performance` separately). They run the product libraries against a new disposable folder: delete only a generated stale preview and preserve the sentinel, persist/reopen a game profile, roll back fixture preferences without overwriting an independent edit, import/deduplicate a bundled video, persist/resize a grid tile and reject overlap, sample this QA process’s CPU/memory. Files remain next to the report for inspection. These are not tests of actual game FPS, display scan-out or recovery of an external OS process.
- `.\Run-Video-QA.ps1 -Scenario network`: choose an active interface; collect three two-second passive observations, using the product monitor. No traffic generated, PID attribution, sustained-load claim or network changes.
- `.\Run-Video-QA.ps1 -Scenario video -Display secondary -Repeats 1`: smoke test on two displays; choose `single` on a one-display PC. Full comparison: six order-balanced repeats; each renderer gets its own discarded warm-up before the four measurements. RGB functionality is mandatory even though its throughput has no pass/fail target. Hardware candidates must pass functional and app-rate gates. Application counters are not DWM scan-out and not game FPS.
- `.\Run-Video-QA.ps1 -Scenario presentmon -Display single`: scoped capture of a synthetic animated WPF window using the pinned Intel PresentMon 2.6.1 binary and its ordinary-user ETW permissions. No UAC, driver or group changes. The first valid CSV record for the owned PID confirms capture readiness; the reported interval begins afterwards. Retains only in-window same-PID QPC observations. Ambiguous chain, insufficient coverage, changed desktop, unverified binary or lack of ETW access do **not** pass. Only synthetic presentation timings, not independent evidence of visual quality.
- `.\Run-Video-QA.ps1 -Preflight -Display secondary`: checks the package and topology without visible playback. For video/presentation, type RUN to consent; Ctrl+C requests cancellation. A collector already started stops on its short time limit.

In the V4 package, option 5 / `.\Run-Video-QA.ps1 -Scenario native-pilot` adds an offline comparison of the actual C# and Rust diagnostic validators (MSBuild/HotSpot). V3 video, fixture and network scenarios remain unchanged. The V4 result is a separate verified-source JSON report. Missing optional components produce NOT_RUN, not an assumed match.

### V5 sequential and optional native QA

- `.\Run-Video-QA.ps1 -Scenario all-safe` (menu 6): runs the existing disposable product fixtures, C#/Rust validator comparison, native scanner smoke, owned Host lifecycle and IPC checks consecutively. No startup/install, service, network load, personal profile, or Explorer change. The existing fixtures only remove their own generated preview copy. V3 video, passive network and PresentMon remain separate interactive options.
- `.\Run-Video-QA.ps1 -Scenario native-scanner` (7): runs the exact digest-pinned WPF/Rust probe in its own temporary directory. It verifies the native scanner's read-only recursion across small batches, cancellation, and repeat after close when the portable probe is included. This is not an execution of native deletion and not a large-file-set test.
- `.\Run-Video-QA.ps1 -Scenario native-host` (8): opens an owned unprivileged Host using inherited streams, validates hello/sample/shutdown, then starts another that exits on disconnected input. Returned counters are for those child processes, not for the regular NEXORA runtime.
- `.\Run-Video-QA.ps1 -Scenario ipc-negative` (9): checks bad version, truncated input, and duplicate request IDs on fresh owned children. It does not open a shared endpoint.

The aggregate JSON, companion validator results, and separately retained V3 fixture directory go next to the unpacked runner. Missing verified optional binaries produce `NOT_RUN`; the aggregate becomes `INCOMPLETE` rather than claiming success. Benchmarks have per-child deadlines; a timeout preserves already completed legs in the JSON report and stops the owned child. No A/B runtime or large-volume scanner benchmark, real desktop widget placement, GPU/VRAM claim, network shaping or FPS verdict is part of this automatic suite. Do not mix files from V2, V3, V4 and V5.

Working with the archive requires no SDK, Cargo or Visual Studio. Unpack into a writable local folder and keep the original Zip alongside reports. A run still must respect organization/device PowerShell restrictions; do not bypass them. SHA-256 measures file integrity, not publisher identity.

### V6 package verification

V6 uses the standard .NET Framework-compatible SHA-256 stream API; no PowerShell hash cmdlet or SDK is needed.
Use `Run-Video-QA.ps1 -Scenario integrity` for package verification alone without starting an executable
or creating a product report. The normal launcher still verifies every manifest member and refuses
unlisted files before dispatch. PresentMon retains its separate pinned hash and verified Intel publisher requirement.
V6 retains the V5 report filename/schema for existing tools and includes verified `runner_edition: 6` in suite reports.
The normal launcher still respects the machine's PowerShell policy.

The V6 all-safe sequence also checks the owned Native Runtime when the exact probe is shipped. Select
menu 10 or `-Scenario native-runtime` to run it separately. The probe starts no permanent background service.
A missing verified probe is reported as NOT_RUN, not an inferred compatibility pass. The separate physical
validator comparator, when shipped, uses the verified, source-generated 384-case mixed corpus and is
not timed concurrently with this mixed-functional suite.


Results are written in fresh `NEXORA-QA-V3-…` sibling directories, not inside the verified package. Package identity: commit embedded at build must match `BUILD_SOURCE.txt`; the run report includes that commit and the SHA-256 of the package manifest. Hashes provide integrity, not code signing. Worker JSON/metrics CSV retain their strict V2 schemas for compatibility; the top-level V3 result has the aggregate gate and source identity. The physical-acceptance owner should keep the originating package alongside raw results.

Build in the checkout with `dotnet build setup/interactive-video-qa-v2/VideoQaV2.csproj -c Release -p:NexoraAppProject=<absolute Nexora.App.csproj> -p:SourceRevisionId=<exact git SHA>`. Contract tests: `dotnet run --project setup/interactive-video-qa-v2/tests/VideoQa.Contracts.Tests.csproj -c Release`. Windows reference packs are required only on the build machine.

No real-game/per-user destructive checks are run. Video benchmarks cannot establish gaming effectiveness. Cloud/CI contract tests do not constitute owner-PC QA.

### V7 additional safe QA

Selecting -Scenario all-safe runs all included bounded tests sequentially. For V7 the report retains the
existing JSON schema/name, sets runner_edition: 7, and lists each verified measurement and any unavailable probe
separately. An omitted or unsupported expected probe results in INCOMPLETE, not aggregate PASS.

- -Scenario native-telemetry checks three exact-source shared-broker samples: monotonic clock, consistent physical
  RAM and resource readings for the owned sampler. No network interface or GPU metric is requested.
- -Scenario native-runtime-series gathers four 2-second samples from an owned Runtime child and verifies graceful
  shutdown and output identity. It is not a full application idle test or an hour-long leak verdict.
- -Scenario native-gpu uses an optional headless DXGI probe. Its counters are only for that process; null or no hardware
  is not a pass and is not reported as zero. No graphics benchmark, display change or launch of Studio.
- -Scenario native-named-ipc dispatches the isolated application fixture only when the exact Windows CI proof
  explicitly verifies that flag. Missing proof means no launch.
- -Scenario native-wpf-lifecycle requires separately verified hosted provenance. It runs two distinct headless WPF
  application processes and checks normal exit of the first, the same authenticated Host process generation across the
  disconnect and reconnect, and that generation's exit after Shutdown. No normal Studio window, tray or production
  profiles are part of this fixture.
- -Scenario native-scanner verifies the V13 parity proof in addition to the prior read-only fixture. Neither path
  executes deletion or opens a personal browser profile.

Visual desktop scenarios, real games, user profiles, system settings, destructive executors and the long
physical soak are never started by all-safe. PresentMon, passive network and video remain separately available
through their unchanged interactive workflows. Timing reports cannot be compared to unrelated system workloads.

### V8: explicit long-running headless Runtime QA

V8 retains earlier report schemas and scenarios, and marks edition 8. The default all-safe list adds
native-runtime-v14-smoke: this is a short Windows contract, not one-hour acceptance. The hour-long
scenario is never started by all-safe or from a menu; blocking work and real games should be absent
on the selected physical PC and the owner must explicitly permit the run.

Run the exact verified ZIP's script with -Scenario native-runtime-soak -ConfirmRuntimeSoak.
It reports its live JSONL path and flushes identity, observed process samples, fresh WPF reconnects,
and final outcome to disk. The script confirms only the owned V14 named headless process generation,
real WPF QA startup/exit (no normal Studio profile), and bounded Host shutdown. It intentionally
does not exercise the desktop, games, native tray, production module workloads, GPU or widgets.
Missing/failed evidence, an absent final event, or incomplete time coverage does not pass.
A PASS is not a leak verdict or any claim for full-application resource consumption.
