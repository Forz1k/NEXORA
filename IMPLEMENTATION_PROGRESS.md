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

## Widgets calendar and uninstall verification
The dashboard now includes an offline calendar. Installed WPF smoke exercises the Today command after browsing another year. The installer checks wait for the dedicated install directory, shortcut and registration to disappear together. The prior physical Windows 10 uninstall failure remains open pending client reproduction.

Widget packaging: the 0.3 branch now builds version 0.3.0. Installer acceptance compares the assembly and Windows registration against the version used to name the package.

### Widget Studio layout editor
The clock, note and calendar use a 12-column dashboard grid. Edit handles move or resize with pointer dragging or arrow keys. Valid changes save locally; overlaps and out-of-bounds changes are rejected. Existing notes are retained and editing layout does not commit draft note text. Installed smoke checks WPF grid placement in safe mode. Interactive pointer/keyboard and DPI acceptance on Windows 10 22H2 x64 remains open, as does desktop placement outside the dashboard.

The dedicated installed layout check uses a fresh synthetic folder, routes arrow-key events to the edit handles, reads saved geometry, checks a rejected overlap, and verifies that draft note text is written only on explicit save. The diagnostics artifact includes widget-layout.png.

### Local checklist
A collapsed checklist in Widget Studio supports adding, completing and removing up to 16 local tasks. It clears the displayed list on collapse and does not read it in safe/read-only mode. This is display privacy, not encryption. It uses a separate bounded schema; no synchronization, telemetry or notification. Installed smoke exercises completion, collapse/reopen and removal with synthetic data. Interactive client acceptance remains open.
