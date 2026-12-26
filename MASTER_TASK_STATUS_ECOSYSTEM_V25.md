# V25 ecosystem gates (private engineering candidate)
V24 frozen, PR #43 remains draft. Status snapshots are scoped to exact component branch evidence, not proof of installed product on owner hardware.

| Task | State before integration tests | Evidence / limits |
|---|---|---|
| P1 GSMTC optional worker | AUTOMATED QA PASSED | Actual Windows hosted own silent SMTC fixture confirms all four control events, metadata, state, stale/unsupported rejection and teardown; no physical music apps. Separate media build only, default Host unchanged. |
| P2 local typed authorization v2 | AUTOMATED QA PASSED | 20 unit + 15 Linux CLI; Windows scope CI. Reads two pure Core built-in previews; not live assistant, chat or telemetry. |
| P3 Connect HTTPS loopback | AUTOMATED QA PASSED (synthetic only) | Linux 38/38 and 26/26 E2E; hosted Windows final 44/44, TLS1.2/1.3, explicit test-only temporary current-user key, no exact cert store entries, no residue on normal exit. Prior failures retained; ordinary Windows PFX path remains blocked, real iPhone LAN not run. |
| P5 Power/Battery widget | IMPLEMENTED | Linux Foundation 234/234, WPF cross-build; actual hosted widget and combined Foundation pending. V19 layout preserved. |
| P3.3 file transfer | IN PROGRESS outside this candidate | Not yet qualified, no production file transfer. |
| Remaining user stories | NOT STARTED / BLOCKED | Full voice/AI and ChatGPT plan registration, safe LAN and real mobile commands, full widget creator, advanced wallpaper/media effects, physical validation, release. |
