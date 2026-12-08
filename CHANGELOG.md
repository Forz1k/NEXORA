# Changelog

## Unreleased — RGB inventory 0.6.0

- Display known SDK device categories beside controller names; unknown types stay unknown.

- Added an opt-in local OpenRGB SDK connectivity and controller-count check.
- Added an offline palette, brightness and group preview for simulated RGB zones.
- No lighting changes, stored device data, service management, or remote connections.

## Unreleased — Foundation 0.1.0
- Prioritize Windows 10 22H2 x64 (19045); verify a clean client in addition to Windows Server CI. Add an unattended, hash-checked client smoke and baseline measurement script.
- Added Windows desktop shell and live display topology, with overview, appearance and diagnostics sections.
- Added system/light/dark appearance, accent selection, reduced motion and high-contrast fallback.
- Added close-to-tray, explicit exit, opt-in per-user autostart, local logging and safe launch.
- Added validated versioned preferences, atomic write and a last-known-good backup.
- Prepared an Inno Setup per-user package and private Windows CI with build, test, install, launch and uninstall gates.
- Nothing has been tagged, merged or released. Native Windows acceptance remains required.
