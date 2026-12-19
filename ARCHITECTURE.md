# NEXORA architecture

## Studio library and ownership
StudioLibrary joins existing PNG entries, content-addressed video projects and verified GIF copies. Preferences are stored atomically in gallery-v1.json. A per-display key separates fit and speed from global favorites and hiding. JPEG is normalized to validated PNG. The MP4 metadata reader uses a 32 KiB seek window and streams copies and hashes. The UI limits poster decoding to a single player. The DesktopWidgetHost layer selector takes an explicit display ID, still requiring an empty existing shell layer. PreviewCleanup only marks an exclusively held, checked file handle for deletion. See docs/evolution.md for the current gate.

## Desktop evolution
Core reads bounded local project metadata and validates media. Studio publishes a directory per content hash, separate from ephemeral preview files. A user action creates a passive WPF child on an existing Explorer layer. No shell reconfiguration or static wallpaper writes. The in-process renderer shares Studio lifetime, including tray operation. Renderer isolation remains open. Gaming state controls owned resources only. System Care currently supplies estimates with no deletion capability. See [runtime boundaries](docs/evolution.md).

## ADR-001: Windows-native shell; portable core
Use C#/.NET 10 LTS and WPF for 0.1. WinUI 3 offers first-class Fluent controls and backdrops but couples the shell to Windows App SDK lifecycle/deployment from day one. WPF offers mature XAML, data binding, Windows Forms tray interoperability and native window handles. Use the documented DWM backdrop only on eligible Windows 11 builds with an opaque fallback for unsupported configurations, high contrast and reduced transparency. Windows 10 22H2 x64 (19045) is the baseline; Windows 11 x64 is secondary. Core appearance and user actions do not require Mica or Acrylic; Win10 uses the always-available WPF palette. Older Windows 10 builds are not in the support matrix. Test compatibility does not extend Microsoft's OS lifecycle. [Support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) · [Windows App SDK](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/) · [DWM backdrops](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwm_systembackdrop_type)

## Boundaries
WPF composes portable Core (settings, recovery, diagnostics events) with Windows-specific adapters (display enumeration, tray, optional per-user startup). Store small settings as versioned JSON under LocalAppData; reserve SQLite for searchable inventories after an ADR and dependency check. Unsupported operations report unavailability. Keep Core independent of WPF, codecs and cloud. Reserve independent modules for Wallpaper, Widgets, Customizer, Effects, RGB, Profiles, Automation, Workshop, Updates, Diagnostics and Recovery; ship only working capabilities. Renderers or volatile adapters should run outside the shell; host exit should disable only that instance. Start no renderer until requested.

## Later decisions
- 0.2: documented IDesktopWallpaper for images; validate display identities and span. Prototype Media Foundation/D3D11 and measure actual codec/hardware pairs. Live desktop attachment is a separate compatibility gate with static fallback. HTML needs an isolated WebView2 host without native bridges or network by default.
- 0.3: schema-driven widgets; bounded providers separated from presentation, no executable user content.
- 0.4: independent Dock/launcher and documented capabilities first; no in-process Explorer hooks.
- 0.6: optional adapter to separately installed local OpenRGB with capability discovery, no bundled drivers.
- 0.8+: Workshop, updates and AI as opt-in external boundaries; local workflows stay offline.

[Desktop wallpaper API](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-idesktopwallpaper-setwallpaper) · [D3D11 video decoding](https://learn.microsoft.com/en-us/windows/win32/medfound/supporting-direct3d-11-video-decoding-in-media-foundation) · [Secure WebView2](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/security)

## Reference video
Original 84.13 s clip reviewed through sampled frames. Visible: coordinated two-monitor background, date and clock, launcher grid, screen-specific settings, wallpaper picker with preview, widgets/editor and shell-customization panels. Adopt coordinated previews and clear module navigation, not layout, art, naming or media. The clip does not establish feature completeness, API behavior, compatibility or performance.
