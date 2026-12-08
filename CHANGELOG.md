# Changelog

## Unreleased — Profiles and Smart Modes 0.7.0

- Added bounded portable appearance profiles and a deterministic simulation of mode priorities.
- Added a WPF profile and rule-simulation preview. Manual application and one-step undo update NEXORA appearance only; no Windows observation or automatic switching.

- Added local import-to-preview and create-new profile file export.
- Added a one-click current-time and power preview; settings, foreground applications and background behavior are unchanged.

## Unreleased — Foundation 0.1.0
- Prioritize Windows 10 22H2 x64 (19045); verify a clean client in addition to Windows Server CI. Add an unattended, hash-checked client smoke and baseline measurement script.
- Added Windows desktop shell and live display topology, with overview, appearance and diagnostics sections.
- Added system/light/dark appearance, accent selection, reduced motion and high-contrast fallback.
- Added close-to-tray, explicit exit, opt-in per-user autostart, local logging and safe launch.
- Added validated versioned preferences, atomic write and a last-known-good backup.
- Prepared an Inno Setup per-user package and private Windows CI with build, test, install, launch and uninstall gates.
- Nothing has been tagged, merged or released. Native Windows acceptance remains required.
