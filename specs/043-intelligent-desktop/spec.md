# Intelligent Desktop Ecosystem V24 — specification
Scope is an additive engineering iteration, not a shipping version. Based on draft PR #42, c6f6c39b7cad3a9a2d74641242e24ee0a72c6d38 / 777864db6062913a0417a5c772a78af10da585ed. Previous QA remains frozen. Windows 10 19045 x64 first, Windows 11 secondary. User's machine: Xeon E5-2690 v3, GTX 1060 3 GiB, 32 GB RAM, 2560×1440. Physical tests of the new modules require fresh scoped permission.

## User stories
- P0: as an existing NEXORA user, I can keep using WPF Studio, wallpapers, widgets, managed care, Gaming Boost and the verified Runtime without automatically starting any new experimental service.
- P1: as an opt-in user, I can open a compact Island from native Tray and expand/collapse it without taking over other application windows; see actual supported system state; stop it with the Host. Reduced motion shall be respected. No continuous render in idle. Real media control, alternate states, multi-monitor/DPI and fullscreen acceptance are independently tracked.
- P2: as a user of the existing Aurora AI instance, I can explicitly check supported capabilities and live status over the existing authenticated local API; a missing, refused or unsupported service produces clear unavailable state. This is not a second assistant, microphone, or live speech replacement. Future voice/text/cancel tools depend on a reviewed compatible API.
- P3: as a user, I can use a disposable loopback Connect session with an expiring pairing code, explicit host approval, bounded session and revocation, with a responsive UI and real status. Localhost is not LAN, and a browser viewport is not a physical iPhone test. No arbitrary commands, files, remote input, or public endpoint.
- P4–P6 (separate gates): typed reversible automation, official provider opt-in, authenticated LAN/phone with consent, wallpaper/widget evolution and Browser integration. Keep unimplemented functions unavailable, not placeholders represented as live.

## Acceptance
Separate source, test, exact commit and tree identity, hosted and physical evidence. Every module is explicit opt-in, failure isolated, bounded, safe default; no new startup, system policy or network changes. No merge/release, no public binary, no external costs. At least one real implemented entry point per claimed module with positive/negative/restore tests. Existing Foundation green required before integration candidate acceptance. For visible interfaces: actual program surface, no synthetic mockup substituted. Report performance per process and whole runtime, do not claim hardware metrics from hosted CI.

## Security
No arbitrary shell, LLM-provided authority, browser cookies, hidden microphone/screenshot/clipboard, remote input or file exposure. Tokens ephemeral and scoped, logs redacted. If TLS or authentic identity is unavailable, no network listener outside explicit loopback. Native Windows safety mechanisms unchanged. Hosted proof and client proof are separate.
