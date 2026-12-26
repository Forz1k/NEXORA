# Native Island tasks and checks
- [x] Inspect NEXORA integration PR #42, current ref, Rust Host trust/lifecycle, existing WPF dock/power data, design resources; no pre-existing Island found.
- [x] Keep prerelease branch isolated; no change to default WPF startup, desktop worker or private IPC protocol.
- [x] Implement user-opened native window, compact/expanded, native elapsed timer, read-only Windows power, session-local controls, bounded animations, host shutdown.
- [x] Native Rust model covered by actual workspace tests; keyboard controls via tray/menu. Windows target compiled with strict Clippy.
- [ ] Qualify the exact candidate through hosted real HWND smoke; preserve prior failure logs. See run results in the private QA pack, not a predeclared PASS.
- [ ] Verify runtime-owned icon menu and user keyboard/interaction on clean client; assess screen readers, client compositor, mixed monitors/DPI and shell lifecycle. No first-slice physical PASS claim.
- [ ] Extend media/state inputs by capability, no dummy providers. Preserve established local-only/opt-in defaults.
