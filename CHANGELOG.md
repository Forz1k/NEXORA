# Changelog

## Unreleased — Artifact evidence 0.9.0

- Added bounded private artifact verification of the known revision, version, SHA-256, and expected Authenticode status.
- Added safe negative fixtures for malformed evidence, a client-only benchmark reader, and bounded read-only GPU measurement for an authorized test process. Verification is not signing or publication.

## Unreleased — Foundation 0.1.0
- Prioritize Windows 10 22H2 x64 (19045); verify a clean client in addition to Windows Server CI. Add an unattended, hash-checked client smoke and baseline measurement script.
- Added Windows desktop shell and live display topology, with overview, appearance and diagnostics sections.
- Added system/light/dark appearance, accent selection, reduced motion and high-contrast fallback.
- Added close-to-tray, explicit exit, opt-in per-user autostart, local logging and safe launch.
- Added validated versioned preferences, atomic write and a last-known-good backup.
- Prepared an Inno Setup per-user package and private Windows CI with build, test, install, launch and uninstall gates.
- Nothing has been tagged, merged or released. Native Windows acceptance remains required.
