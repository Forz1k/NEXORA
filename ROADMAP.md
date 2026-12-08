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

### GIF preview frame rate
The GIF preview offers session limits of 15, 30 (default) and 60 FPS. Frames follow elapsed playback time across pauses and late timer ticks. The cap applies to preview scheduling. Actual client frame rates, GPU decoding and desktop playback require separate measurements.

### Windows 10 wallpaper library
Multi-select PNG import validates and decodes each selected file independently. A rejected file does not prevent later selections from being imported. Duplicate selections reuse the existing copy. Installed smoke exercises a mixed selection. Windows 10 22H2 x64 (19045) remains the primary client acceptance target; Windows 11 is secondary.
