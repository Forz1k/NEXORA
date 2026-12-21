# NEXORA V14 GUI research (not the product)
The same six sections and immutable synthetic data are used by WPF, egui/eframe, and **real Tauri v2**. Tauri hosts embedded HTML in WebView2 on Windows and uses audited, local Rust commands; opening its HTML in Chrome cannot complete the fixture. The natural WPF comparator is intentionally small. Production NEXORA Studio remains unchanged and is inspected independently; do not compare a lightweight research process to the full product as if they were equivalent.

- **Tauri**: pinned Tauri 2.12.5; `cargo build --manifest-path tauri/Cargo.toml --release --locked`. On Windows, pass `--qa-webview` to validate all six pages and actual local IPC and record the engine version. No URL navigation, installer, autostart, network, filesystem frontend privilege or shell plugin. Every prototype uses a fresh bounded UI lifetime; the Tauri data folder is unique for each launch.
- **Native egui**: `cargo test --manifest-path eframe/Cargo.toml --locked`; GUI launch requires a supported graphics environment. `--qa-native` exercises six rendered callbacks in a native window.
- **WPF comparison shell**: `dotnet build wpf/GuiResearchWpf.csproj -c Release`; on Windows `--qa-wpf` traverses all tabs. Separate installed Studio screenshots come from the normal Windows Foundation smoke, not this shell.

The Windows Actions research script is complementary to product CI, not a release gate. It marks missing build or WebView/graphics evidence as blocked or failed per variant. It may show two window-start observations and a process-tree memory snapshot; these are not startup quantiles, physical acceptance, GPS/temperature data, GPU/visual quality or retained keyboard-accessibility claims. On hosted hardware nothing outside the three owned test applications is closed. Successful screenshots are only owned application crops, not proof of high-DPI or multi-monitor acceptance.

Upstream: [Tauri 2 platform prerequisites](https://v2.tauri.app/start/prerequisites/), [Tauri security capabilities](https://v2.tauri.app/security/capabilities/), [eframe upstream](https://github.com/emilk/egui). Tauri/egui upstream projects use MIT/Apache-2.0 choices; locks pin the actual transitive dependency graphs. Research packaging ships our code and evidence only, not WebView2 or third-party binary distributions. Do not select a successor to WPF until the specific physical performance and accessibility gates have been measured.

## V17: distinguish blank window capture from blank WebView content
Windows only: the pinned Tauri executable has a separate, one-shot
`--qa-owned-preview` mode. After the ordinary owned fixture has drawn its
Overview and reported ready, the WebView2 UI thread captures just that
controller's viewport using [CapturePreview](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/win32/icorewebview2#capturepreview)
into an in-memory stream. No remote debugging, arbitrary script, desktop
capture, frontend file permissions or global settings are used. Standard
output is a bounded PNG pipe to the harness. Normal launch and the existing
six-tab functional mode cannot capture. The portable Windows PowerShell
entry point is `setup/Test-NexoraOwnedWebviewPreviewV17.ps1` with
`-Executable`, independently verified `-ExpectedSha256`, and a fresh
`-OutputPng`; keep the sibling `native-pilot-bench/Invoke-NexoraQaChild.ps1`.
Capture only after consent for the visual group on the physical machine.

The harness enforces a deadline, byte and dimension bounds, decodes the PNG,
and rejects missing navigation, cards, text or canvas colors before writing
it. This checks nonblank, fixture-like pixels, not typography or monitor
composition. A successful owned preview with a blank external crop means
the internal rendering path produced visible content; it doesn't disambiguate
window composition from monitor/capture failure. If both fail, rendering
remains unverified. Empty images are never substituted. The comparisons and
six-tab functional contract remain separate. WPF remains the production GUI.

Use the pinned V17 manifest and stage on a local fixed, non-reparse path. The historical screen-crop harness is GitHub-hosted only; never run it on the owner's desktop. Only the explicit owned-preview script is a physical candidate. If WebView2 or a helper fails to exit, leave the result incomplete, inspect only that owned generation, and never terminate unrelated WebView2 processes. Fresh synthetic WebView2 user-data directories can remain in TEMP after exit; do not include them in evidence or recursively remove an unverified path.
