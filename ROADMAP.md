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

0.3 dashboard progress: local calendar browsing and return to today are implemented. Layout editing and desktop placement remain open.

### Widget Studio layout editor
The clock, note and calendar use a 12-column dashboard grid. Edit handles move or resize with pointer dragging or arrow keys. Valid changes save locally; overlaps and out-of-bounds changes are rejected. Existing notes are retained and editing layout does not commit draft note text. Installed smoke checks WPF grid placement in safe mode. Interactive pointer/keyboard and DPI acceptance on Windows 10 22H2 x64 remains open, as does desktop placement outside the dashboard.
