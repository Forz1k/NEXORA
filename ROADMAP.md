# NEXORA roadmap

Windows 10 22H2 x64 (19045) is the baseline; Windows 11 x64 is secondary. Milestones are ordered and unshipped until their acceptance gates are met. Preserve offline operation and no-account use for local features. Each stage requires a focused PR, changelog, actual Windows validation, installer/artefact evidence as applicable, successful CI and a verified merge. Private tags only until the owner authorizes public distribution.

| Version | Scope | Acceptance beyond compilation |
| --- | --- | --- |
| 0.1 Foundation | WPF dashboard, navigation, display inventory, theme/accent, tray, optional per-user startup, local settings/logging, CI, installer | Windows launch/reopen; tray restore/exit; persistence; startup enable/disable, install/upgrade/uninstall as standard user; DPI/high contrast and idle baseline |
| 0.2 Wallpaper | Local image/video library, monitor assignment/span, MP4/WebM/GIF where verified, bounded FPS, scheduling/fullscreen pause; HTML after isolation gate | Malformed media, hardware decode telemetry/fallback, display attach/detach, Explorer restart, play/pause/resume and restore actual wallpaper |
| 0.3 Widgets | Schema-driven widgets, local notes/time/calendar and system providers, snapped layout editor, styles/layers/templates | Keyboard plus drag/resize; DPI/monitor persistence; offline fallback and private widget redaction |
| 0.4 Customizer | Independent Dock/launcher, reversible supported Windows operations; experimental effects off | Version matrix, snapshot, restart/Explorer recovery and uninstall; unsupported options stay unavailable |
| 0.5 Effects | Particles, weather, gradients, parallax, cursor, audio visualization, timed transitions | Reduced-motion and pause checks, known-GPU performance, no audio recording retention |
| 0.6 RGB | Optional OpenRGB and official SDK adapters, groups, profiles and media sync | Physical device matrix, failure/recovery, safe defaults and rate limits |
| 0.7 Profiles and Smart Modes | Import/export, transactional apply, game/work/streamer/night/music, constrained if–then rules | Partial failure rollback, mode priority and reversible restore, no capture of sensitive notification data |
| 0.8 Workshop | Opt-in catalog, creator uploads, moderation, compatibility, content updates | Separate owner approval for infrastructure/costs; quotas, offline fallback, signed metadata and moderation workflow |
| 0.9 Optimization and Security | Audit, measurement, compatibility and install recovery | Xeon E5-2690 v3/GTX 1060/16 GB: idle CPU ~1%, core ≤150 MB, game frametime comparison; detach/crash/reboot and duration on Windows |
| 1.0 Public RC | Installer, docs, screenshots, official site and video | Signed distributable, update/rollback, artifact digest and owner approval before any public release |
| 1.1+ | AI preview, scene editor, plugin SDK, integration expansion | No paid AI or new infrastructure without owner approval; preview before applying; SDK isolation gate |

Release remains blocked for any missing mandatory test. Linux cross-build and hosted runners are not a substitute for interactive Windows or physical hardware tests.


0.5 draft: six in-app motion scenes, particles, decorative snow/rain, soft local-time transitions, independent parallax and cursor glow, and 15/20/30 scene update budgets. No automatic startup, no audio recording, and no desktop layer in the normal app. Playback-reactive glow is a separate opt-in within the running preview, reading only the default Windows output meter. The experimental layer stays hidden when Windows reports fullscreen/presentation-related interruption or cannot report its state. Hosted QA checks a real borderless owned window with simulated desktop focus, plus work-area changes with simulated topology. The layer retires without choosing another screen if the original topology, working area or observed DPI changes. Real playback/device changes on Windows 10, native desktop transitions, real fullscreen/game pause and multi-display acceptance remain open. Preview update rates are not display FPS or GPU measurements. Extended client-only preview load QA uses 25-second intervals and records independently reported process time and cycle progress; missing or contradictory counters are reported as unavailable.

0.5 winter render optimization: rasterize the still lunar backdrop once per viewport/DPI within fixed memory limits; snow and optional effects still animate. Hosted performance comparisons are not client GPU or display FPS evidence.

0.5 diagnostic kit includes a hosted-only winter reference/optimized ABBA comparison. The reference renderer is not available in normal mode. This is still not hardware acceptance.
