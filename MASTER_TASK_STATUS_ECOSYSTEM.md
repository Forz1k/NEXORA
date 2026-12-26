# NEXORA Intelligent Desktop Ecosystem — V24
Not a release. Source base c6f6c39b7cad3a9a2d74641242e24ee0a72c6d38. This is the first bounded engineering slice; historical task status files remain unchanged.

| ID | Scope | Status before integration CI | Evidence / limits |
|---|---|---|---|
| P0-01 | Current branch and prior QA audit | IMPLEMENTED | PR #42 verified draft, base exact tree; 231/231 root Foundation portable checks. |
| P0-02 | Reference and license survey | IMPLEMENTED | THIRD_PARTY_RESEARCH.md; no third-party code/model copied. |
| P1-01 | Island opt-in UI / owned lifecycle | AUTOMATED QA PASSED (initial HEAD only) | Linux model 21/21 Host, Windows hosted initial 24 tests + 18 actual HWND scenarios. Follow-up additional owner test pending. |
| P1-02 | Media, event sources, voice, all states and settings | NOT STARTED | No GSMTC qualification or real speech, all unsupported explicitly. |
| P1-03 | Performance, mixed DPI, fullscreen, physical restoration | NOT STARTED | Hosted 2s idle and actual HWND sample only, not client or game performance; no 60 FPS claim. |
| P2-01 | Aurora Basic read-only interface | AUTOMATED QA PASSED | 14/14 protocol + real original SDK Linux 2/2; separate Windows CI pass. |
| P2-02 | Assistant voice/chat/stream/cancel and trusted tools | BLOCKED | Existing Basic SDK does not expose these; design and versioned implementation require next work. |
| P3-01 | Local Connect pairing/session/revoke and responsive UI | AUTOMATED QA PASSED (Linux) | 17 protocol tests, actual HTTP smoke, 24 actual Chromium checks incl portrait & landscape; Windows CI pending. |
| P3-02 | Real phone/LAN TLS/identity, Wi-Fi, file transfer, system control | BLOCKED | No secure verified external transport. Loopback only and scope is session status/disconnect. |
| P4 | Provider and automation | NOT STARTED | OpenAI official registration path identified; no API spend, no arbitrary commands. |
| P5 | Wallpaper/widget lifecycle and future formats/creator | NOT STARTED | Existing runtime preserved; new modules not certified. |
| P6 | Browser ecosystem | NOT STARTED | V0.5 exact candidate frozen and separate QA. |
| REL | Installed client and final release | BLOCKED | New physical and integrated exact QA required; no main merge or release. |

Status changes recorded in final private QA, not silently inferred from test compilation.
