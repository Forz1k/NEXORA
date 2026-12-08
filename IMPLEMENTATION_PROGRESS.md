# Implementation progress

| Gate | State |
| --- | --- |
| Veil reference | Original 84.13-second video inspected. See architecture for observations and limits. |
| Design | Original SVG concept rendered and reviewed at 1120×760; not a native WPF screenshot. |
| Foundation source | Working WPF shell, display topology, appearance, optional tray/autostart integrations, local settings, diagnostics and recovery code; native integration remains unverified. |
| Cloud environment | Debian 13 x64. No Windows session, GPU device or VM acceleration exposed. |
| .NET checks | SDK 10.0.404: 10/10 portable tests passed. Release self-contained win-x64 cross-publish with warnings as errors and transitive audit enabled succeeded; executable identified as Windows PE32+ x86-64. No execution of the Windows binary. |
| GitHub | Private Forz1k/NEXORA has been created. Foundation is prepared as a separate review branch; do not merge until Windows acceptance. Do not use TeachApp. |
| Windows CI/installer | Previous Windows Server CI passed build, WPF smoke, install/uninstall and uploaded private artifacts. Re-run the same workflow for the Windows 10 baseline candidate. |
| Windows 10 client | 22H2 x64 build 19045 is the primary target. A disposable client VM or test machine is required; the hosted Server runner is insufficient. |
| 0.2 | Gated on 0.1 acceptance. |

Record verification with commit, runner/OS, command, and result. Keep visual design concepts separate from native screenshots. Performance goals are not measurements.

### GIF preview frame rate
The GIF preview offers session limits of 15, 30 (default) and 60 FPS. Frames follow elapsed playback time across pauses and late timer ticks. The cap applies to preview scheduling. Actual client frame rates, GPU decoding and desktop playback require separate measurements.

### Windows 10 wallpaper library
Multi-select PNG import validates and decodes each selected file independently. A rejected file does not prevent later selections from being imported. Duplicate selections reuse the existing copy. Installed smoke exercises a mixed selection. Windows 10 22H2 x64 (19045) remains the primary client acceptance target; Windows 11 is secondary.

### GIF preview raster transfer
GIF preview no longer PNG-encodes and decodes each raster after rendering it. The bounded output is copied into a frozen WPF bitmap with premultiplied alpha. Installed smoke checks row order, alpha and frame lifetime after the GDI raster is freed. This removes one processing round trip; client CPU, timing and GPU behavior are not inferred from that change.

### GIF preview cancellation
Leaving the Wallpaper page, minimizing or hiding NEXORA invalidates an unfinished GIF selection. The bounded decoder checks for cancellation before opening and between frames; a native call already in progress is allowed to return. The installed read-only smoke exercises discarding a request and rejecting canceled decode, not timing on physical Windows.
