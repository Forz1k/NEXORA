# NEXORA Brand Identity V5 — Ribbon Wave

**Logo approved by project owner on 2026-12-27. Design assets only; application integration not approved.**

Source: `NEXORA_BRAND_IDENTITY_V5_FLOW_QA(1).zip`. The six source assets below match the archive bytes (verified Git blob hashes). The original archive passed CRC and 132/132 listed SHA-256 checks; the nested V4 passed CRC and 133/133 SHA-256 checks. All four static SVGs match V4 byte for byte.

## Assets

- `01_MASTER/Signature_Premium.svg` — official ribbon N.
- `01_MASTER/Refined.svg` — standalone wordmark.
- `01_MASTER/RibbonWordmark_Refined.svg` — N + EXORA, dark background.
- `01_MASTER/RibbonWordmark_Refined_Light.svg` — light background.
- `02_MOTION/ribbon.js` — original self-contained V5 vector animation engine. `frame(t, mode, flow, light, diag, transparent)` returns SVG; durations are symbol 1.8 s, wordmark 2.3 s, lockup 2.8 s, express 0.9 s. The ribbon reveals upward, diagonally down, then upward; EXORA reveals via a directional wave.
- `06_SOURCE/ribbon_core.js` — original motion source, requires generated MASTER data.
- `SHA256SUMS.txt` — exact hashes for these six files.

Earlier app icon, flat and monochrome variants remain in `design/brand/v2/` on this branch. Full binary exports, standalone Motion Lab, nested archives and 3D assets remain in the supplied V5 QA package; they are not included here.

## Integration boundaries

Use these assets as the fixed brand reference for the owner's redesign. Do not edit the existing UI, runtime, installer, Aurora AI, or main branch. Native WPF and 3D motion were not updated for V5, physical Windows validation and performance measurements are outstanding. The owner's visual approval does not constitute legal trademark clearance or production release approval. No third-party font files included.
