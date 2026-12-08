# NEXORA 1.0.0 — private integration candidate

Contains Foundation, local wallpaper gallery and bounded preview, Widget Studio, standalone Dock, in-app Effects, read-only OpenRGB plus an offline palette, local Profiles, and the offline Workshop demo catalog. Deliberately unavailable in this candidate: writing desktop wallpaper, desktop effects surface, pointer-trail changes, real RGB writes, background Smart Modes, or Workshop downloads/install.

The private package is not a public release. The evidence step verifies exact commit, declared version, SHA-256 and actual Windows Authenticode status. An unsigned package remains private. Windows Server runs installation, isolated window behavior and uninstall fixtures only. Windows 10 client acceptance, signed publisher, actual hardware and permission to publish are separate gates.

Installer and uninstaller stop when they find an unfinished legacy wallpaper or pointer recovery record; they do not execute a recovery operation or remove the record. The test only runs on a disposable hosted Windows runner, using harmless files with the known names and no real configuration.

## Client readiness before an authorized test

Run `setup/Get-NexoraClientPreflight.ps1` only during an agreed client session. It reads supported OS/architecture, local session, single secondary work area, known NEXORA installation conflicts, and Defender readiness; it neither installs nor starts NEXORA, changes focus, runs the scanner or edits settings. CI tests synthetic eligibility data, not the physical device. Follow with the independent checksum and a separate actual Defender scan; stop at any warning.

The side navigation displays the installed assembly version and a private-candidate label. Use only frames from the matching CI artifact. The common smoke dashboard is protected mode, widget note/layout fixtures are synthetic, and screenshots do not prove physical Windows 10 acceptance.
