# NEXORA Studio motion design

This private design draft replaces the overview shell while keeping the existing module actions and data model. The first screen centres the user's workspace: overview, a responsive hand-built aurora illustration, and direct access to Effects and Wallpapers. The side navigation keeps its real keyboard controls and labels and stays scrollable on short screens. A separate monitor card keeps factual display controls below the presentation.

- Screen change: 180 ms header reveal, 200 ms page fade, 245 ms eased vertical settle. Overview art settles once (440 ms), never on a loop.
- Motion is removed for Reduce Motion, disabled Windows animation, High Contrast, protected/read-only mode, hidden or minimised windows, and nonactivating client QA. Rapid navigation removes previous clocks. No animation launches desktop Effects or wallpaper changes.
- Accent treatment adapts to both themes and keeps text/control contrast when custom accents are dark or light. High Contrast uses system colours and hides decorative art. The compact layout removes the illustration and wraps actions without a horizontal scroll.
- Installed hosted WPF QA renders dark, light and compact snapshots, checks shortcut bounds and behaviour, rapid navigation, settled animation and reduced motion. This does not claim Windows 10 client acceptance or system-level effects. The owner's deferred physical session and release restrictions remain unchanged.


Liquid Aurora branch extends the shell to all existing modules. The bundled original ImageGen Aurora artwork is displayed as a downsampled decorative layer behind editable WPF vectors. It never replaces Windows wallpaper by itself. Hosted installed QA records real UI transition frames and timestamps for a short demonstration, as well as stills of all module routes.


### Editable design handoff

The owner created and selected the **Nexora** team. [Editable Figma source: NEXORA Studio — Liquid Aurora](https://www.figma.com/design/OlchmtnX4if7B3k2FQnZWx) is the populated handoff. Its three Figma pages contain 17 named sections, 22 dark/light module screens plus an application shell and command palette, two compact layouts, five prototype frames, 32 variables and four component sets (16 variants). The earlier FORZIK draft is superseded; no access settings were changed. The [offline import kit](design/liquid-aurora-figma/README.md) remains an alternative, not the current handoff.

The Creative Production board connector was not available; the generated Aurora asset is an original ImageGen asset and the editable brand/system artwork is in WPF and the Figma import source.

### Hosted comparison and outstanding gates

- Baseline [Windows Foundation run 48039523354](https://github.com/Forz1k/NEXORA/actions/runs/48039523354) on `bb2b1c9` and candidate [run 48047078664](https://github.com/Forz1k/NEXORA/actions/runs/48047078664) for PR head `9f4cb7c` use the same hosted OS build (26100). Candidate installer build metadata names GitHub’s tested PR merge commit `9220873`; the installer is private and unsigned. Archive and installer SHA-256 checks matched.
- Compared actual installed-window smoke captures at 1024 × 720, reviewed dashboard dark/light/compact and all ten module captures. A short demonstration uses the 28 recorded UI frames and their actual sample timing; it is not a continuous 60 FPS measurement. The installed smoke and 99/99 foundation checks passed in the hosted runner.
- Matched winter preview scenario: idle working set 139.4 → 141.0 MiB; candidate idle CPU 0.31% across the runner’s two logical CPUs, baseline CPU time unreported. Scene update rates were approximately 15 / 20 / 30 per second in both runs. These are brief separate hosted samples, not same-machine client numbers or shell transition FPS.
- The Nexora Figma canvas was verified natively after saving: 1,089 editable text nodes, 45 component instances and no bitmap fills. All 22 module frames passed horizontal and vertical first-level layout bounds. Desktop dark/light and compact frames were reviewed visually. The [Balanced start frame](https://www.figma.com/design/OlchmtnX4if7B3k2FQnZWx?node-id=3-2128) has 245 ms Smart Animate actions for Dashboard, Effects and Wallpapers; the [Reduce Motion start frame](https://www.figma.com/design/OlchmtnX4if7B3k2FQnZWx?node-id=3-2422) has no transition. Twelve stored click actions and their destinations were re-read from the document; that is prototype-graph verification, not recorded Present-mode playback.
- Leave the redesign open: full Windows 10 22H2 acceptance and same-machine performance comparison remain outstanding. Hosted DPI/layout screenshots and programmatic route changes are not a substitute for OS high contrast, keyboard/UI Automation, or mixed-DPI multi-monitor tests. The owner’s hardware session remains deferred; do not merge or publish.

### Product acceptance: actual Windows desktop, not Studio previews

Owner clarification (2026-12-08): Studio is the control surface for Windows personalization. The design handoff and in-app visual tests are not acceptance of the desktop product. The installed 1.0.0 candidate must not be described as having working live desktop effects or a general desktop widget host.

| Capability | Candidate state | Required Windows 10 22H2 acceptance |
| --- | --- | --- |
| Widgets | Studio cards plus a separate clock window | Choose and place more than one supported widget on the actual desktop, with per-display positioning, removal, and layout persistence. Keep normal foreground windows usable; test relaunch and display changes. |
| Wallpaper | Static PNG has an explicit Windows apply/restore path; GIF/MP4 preview is not desktop playback | Independently confirm static apply/restore and native animated playback on the chosen desktop display, with a working stop/restore, no input capture, and safe handling of monitor/shell changes. |
| Effects | Scene preview and its performance have been measured inside Studio only | Explicitly enable the effect on the Windows desktop layer; stop it and restore the original state. Verify desktop z-order, work area, foreground/fullscreen behavior and fail-closed cleanup independent of Studio. |

Use a separate private branch for shell-facing changes, fail closed when the native host is unverified, and test first in isolated Windows 10. Do not silently activate settings, alter the owner's installed copy, ship a preview as desktop support, or auto-promote a demo to a release. Continue UI accessibility acceptance separately; it does not replace these runtime gates.
