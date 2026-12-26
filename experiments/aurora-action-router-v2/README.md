# NEXORA Aurora local action contract V2 — experimental proof

This standalone experiment is intentionally **not** a new protocol spoken by the existing Aurora Local SDK v1 TCP listener or a shipped feature of either Desktop. It is an in-process V2 authorization contract for a future integration. The current SDK Basic probe is not changed. No Aurora process, microphone, LLM, account, model, network connection or arbitrary text-to-command path is used. It is not a second assistant or proof of a functioning Aurora conversation.

## Run with .NET 10

```sh
dotnet run --project experiments/aurora-action-router-v2 -- --capabilities
dotnet run --project experiments/aurora-action-router-v2 -- --preview-games
dotnet run --project experiments/aurora-action-router-v2 -- --preview-wallpaper-eco
```

The first command is read-only capability discovery, no grant. In a private interactive terminal, select an exact action, review its scope, then press Y to permit a single read. Any other key, Ctrl+C, expiry or disconnected terminal denies/closes. Redirected streams are disallowed for consent. No `--approve` flag, raw prompt or command text is accepted. Twenty-nine seconds spent at the prompt do not reset the 30-second budget. Data is printed only once and no profile or log is persisted by this component. Exit codes: 0 success/capabilities, 2 invalid/redirected, 3 cancelled/expired, 4 unavailable. No data are emitted for errors. The experiment is not a Windows telemetry sample.

Actual read-only operations against existing `Nexora.Core`:

| Capability | Exact source | Result meaning |
| --- | --- | --- |
| `PreviewGamingAppearance` (1) | `ModePresetCatalog.Find("games")`, `ModeProfile.IsValid` | Built-in **appearance** template (name/theme/accent/reduced motion), not selected/current profile, not Gaming Boost or optimization |
| `PreviewEcoWallpaperLimits` (2) | `WallpaperPlaybackLimits.For(WallpaperQuality.Eco)` | Built-in admission limits (geometry/video/GIF FPS), not currently playing media, GPU/decode or measured FPS |

No profile file is read and no changes are made. Both sources are pure deterministic product catalog functions. No arbitrary path, process name, device ID, user profile, shell, destination, model, text or arguments can be supplied. Scope is an enum, exact version byte=2. Return is a closed two-member typed union, with bounded values and a fixed UI renderer. No generic command executor, serialization of a grant, or downstream model authority exists. Adding a third capability requires explicit code, schema, owner-visible description, data policy and tests.

## Authorization invariants and limits

- Exact V2 version + one supported capability negotiation create one opaque pending proposal. No grant before a human acknowledges the description via the local UI.
- The trusted UI obtains a per-session consent object by reference identity. Merely sending a request, declaring a capability or setting a boolean in untrusted data cannot create a grant. A forged or cross-session object fails. This is **an in-process design**, not cryptographic or OS identity proof. Same-process arbitrary code is trusted; a compromised local process/OS/keyboard injection is outside the boundary. Do not expose `Approve` to a socket/LLM.
- Only one authorized read; the handle is consumed before calling the existing catalog functions, including malformed requests with that handle or unavailable results. Replay, wrong scope, unsupported operation, expired lease, revoked session or cancellation fail. Concurrent calls cannot get a second result. The deadline is monotonic, 30 s from negotiation; no refresh on approval; a clock regression permanently expires it. No heartbeat or background polling except an explicit finite console input wait.
- Cancellation/revocation is checked before work and before returning. The two synchronous read functions do not block on I/O; no worker is created. Cancellation cannot erase a result already returned/displayed. On exit, the one-use session is cancelled.
- No real Host metrics, live system state, private data, mutating action, Aurora text, voice, provider connectivity, mobile or Island are exposed. These are **UNAVAILABLE**, not implemented/simulated. The existing NEXORA NX12 named pipe accepts pinned authorized Studio and must not be modified to accept external peers. A future adapter must marshal a minimal typed allowlist result through a separately accepted transport from a trusted process, validate endpoint identity and owner consent, and not reuse Aurora `Assistant::ask` or `Runtime::submit_routed` as an external command API.

## Reproduction

```sh
dotnet build experiments/aurora-action-router-v2/tests -c Release -m:1 -nr:false
dotnet run --no-build --project experiments/aurora-action-router-v2/tests -c Release
python experiments/aurora-action-router-v2/tests/entrypoint.py experiments/aurora-action-router-v2/bin/Release/net10.0/Nexora.AuroraActionRouterV2
```

The Python test uses a hosted Linux pseudoterminal and its own children, no owner PC, real audio, personal profile, or model. It includes a real 30-second timeout. Automated consent is for these two public-catalog-only test actions, not authority to execute arbitrary actions. The dependency is the repo's existing .NET 10 Core project, no added packages/weights. No WPF/installer/runtime bridge or shipping behavior is changed. Do not ship or advertise without independent review.
