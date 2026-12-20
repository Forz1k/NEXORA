# NEXORA Interactive Video QA V2

Portable Windows x64 video QA. Unzip the complete package before launch. The package includes its .NET 10 Desktop runtime; no SDK or administrator access is required. Start from the regular interactive Windows desktop.

- One display: run `Start-Video-QA.cmd`. On two displays run `Start-Video-QA.cmd -Display secondary` from PowerShell or Command Prompt.
- For preflight only: `Start-Video-QA.cmd -Preflight -Display secondary` (omit the last two arguments for a single display).
- Use `-Repeats 1` for smoke or the default five for a full synthetic comparison. The script asks you to type RUN before any visible test.
- The result is a schema-v2 JSON report in a new sibling folder. Per-clip collection, function and application-performance checks are distinct. These are app updates, not displayed frames, game FPS or proof of DWM scan-out.
- No settings, games, Explorer layers, personal files or Recycle Bin are changed. This build does not invoke PresentMon or UAC. It does not contain the separate desktop, game, network, browser, recovery or widget runners.
- The SHA-256 manifest checks integrity, not publisher identity. A portable copy of PresentMon is included only as a binary and license, not called by the launcher.
- V8 Windows execution, Cyrillic-path launch, physical multi-display and DPI acceptance are **not run** on the target PC.

Source build: `dotnet build VideoQaV2.csproj -c Release -p:NexoraAppProject=/absolute/path/to/Nexora.App.csproj`; restore needs the Windows Desktop reference pack. Contract validation: `dotnet run --project tests/VideoQa.Contracts.Tests.csproj -c Release`.
