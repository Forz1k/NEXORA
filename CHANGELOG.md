# Changelog

## Unreleased — Workshop 0.8.0

- Added an offline trust boundary for signed manifest bytes, app compatibility and bounded assets.
- Added a searchable offline showcase with categories and compatibility badges.
- Workshop core: verifies an offline ZIP against a caller-supplied trusted key and exact signed assets without writing or executing package files.
- No publishing, installation, remote metadata or production trust key.

## Unreleased — Foundation 0.1.0
- Prioritize Windows 10 22H2 x64 (19045); verify a clean client in addition to Windows Server CI. Add an unattended, hash-checked client smoke and baseline measurement script.
- Added Windows desktop shell and live display topology, with overview, appearance and diagnostics sections.
- Added system/light/dark appearance, accent selection, reduced motion and high-contrast fallback.
- Added close-to-tray, explicit exit, opt-in per-user autostart, local logging and safe launch.
- Added validated versioned preferences, atomic write and a last-known-good backup.
- Prepared an Inno Setup per-user package and private Windows CI with build, test, install, launch and uninstall gates.
- Nothing has been tagged, merged or released. Native Windows acceptance remains required.
