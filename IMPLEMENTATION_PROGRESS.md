# Implementation progress

## Studio V2 · Liquid Aurora (private draft)
Local integration only. Baseline 299/300 Foundation in restricted profile. No promotion while Windows checks remain incomplete. [Qualification](specs/057-liquid-aurora-v2/acceptance.md).

## Studio V1 · partial QA
Local candidate based on V52. See [acceptance](specs/052-liquid-aurora-studio/acceptance.md). Existing Foundation external-sort scratch requires LocalAppData write access. WPF visual receipts and mapping are in the private QA bundle. Hosted Windows gates, independent review, actual DPI changes, High Contrast and physical validation remain outstanding.

## Wallpaper Studio V2
The PR #38 follow-up builds on 40bf9e3. Synthetic checks cover content identity, per-monitor preferences, 180-second MP4 boundaries and cleanup exclusions. Isolated WPF captures exercise the actual gallery, outside the installed user profile. Windows client signoff, upgrade tests and simultaneous monitor rendering are outstanding.

## Evolution candidate
Based on PR #37, independent of the installed copy. Release build and portable checks plus WPF smoke are distinct from client desktop validation. See [scope, acceptance and limits](docs/evolution.md).

The installed widget QA exercises WPF positioning commands on all four clock/calendar sliders. It checks bounds, independent axes and the absence of a saved or active layout before Apply. Physical input, assistive technology and client desktop acceptance remain open.

Desktop widget lifetime checks now separate temporary host visibility from Explorer replacement. Installed QA covers hiding and showing its own parent without recreating either widget, and retirement on a replaced or ambiguous host. This does not substitute for Win+D and Explorer testing on Windows 10 19045.

The installed widget QA now constructs both native cards under its own window, checks style, visibility, geometry and text, then checks both handles are destroyed while the parent survives. The production entry point still selects the Windows 10 desktop. See the draft PR for the tested commit and result.

The installed widget commit check uses real profile files and disposable stand-ins for desktop windows. It covers external edits, failed replacement cleanup, switching after a successful save and clearing both widgets. Native Explorer behaviour remains pending.

The installed widget QA exercises two WPF monitor selectors across synthetic disconnect, empty inventory, reordered reconnect and explicit reassignment. Production refresh uses the existing display-change handler. See the draft PR for the tested commit and result.

The desktop widget v1 reader now checks for missing, repeated and unknown fields. The installed hosted QA exercises the production read/save paths with explicit edge coordinates and externally changed synthetic layouts. Native desktop placement on Windows 10 19045 remains pending.

## Liquid Aurora / private WPF draft

- 2026-12-09: baseline dee52ba (Windows Server run 48069062608) captured a 594 × 476 narrow window with expanded labels. The editable Light compact board calls for a 900 × 690 workspace with a 62-unit icon rail. Added an installed check in setup/verify-windows.ps1 for that layout, a shorter scrolled rail, all route glyphs and tooltips, Dock navigation and expansion. See PR #29 for the exact run and captured images. Native Figma import, client DPI and physical accessibility testing remain open.

- Implemented shell, responsive bento workspace, main UI motion policy, command palette, compact mode, theme settings and existing module views.
- Installed Windows Server QA captures the real WPF dashboard in dark/light/compact and all ten module screens; checks rapid navigation, reduced motion and module routing. Do not equate hosted QA with Windows 10 mixed-DPI/hardware acceptance.
- Physical session deferred by the owner; do not attach or claim a release. Editable source and exact release gates remain tracked in the draft.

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

### Studio V3 preview
Release build and smoke passed, 107/107 checks. Overscan and a bounded thumbnail cache reduce reloads. Independent monitor playback and physical GPU measurements remain open.
