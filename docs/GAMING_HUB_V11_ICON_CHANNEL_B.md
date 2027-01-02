# V1.1 B – optional local game EXE icon in the authenticated Island

The existing local game library icon and optional user PNG in V1.1 A remain Studio-only by default. In B, a **separate** nonpersistent opt-in can make a tiny icon derived only from the resource of the confirmed *primary* local game executable visible in the actual owned Island. No custom PNG, executable path, title, process identifier, account name, game frame, user-selected file bytes or external request crosses the pipe. A generic context is honest when unavailable. The final session cue deliberately never transports an icon. Real game compatibility and physical icon acceptability require Windows testing.

## Capability and lease
* The ordinary start remains unchanged when the checkbox is off. Existing verified owned route with old NXIS op 2→0x82 accepts V1–V9 only. Explicit icon consent at the next ordinary click to open the island selects `--owned-island-gaming-session-v10`, with exactly the existing 48-byte owner PID/parent/child generation/nonce proof, op 3→0x83. The proof and pinned embedded digest must match; no downgrade or retry with weaker identity. Old or corrupted binary does not authorize V10. Post-attach consent on old route advises reopening; no automated restart. No protocol advertisement is inferred from paths or version display.
* Sender only wraps one existing exact private live context or qualifying detected cue when unique active session, fresh observation, same foreground process generation on both checks, confirmed primary image, profile still opted in, no hidden context, no worker delegation, explicit icon grant and authenticated new route are all true. Original numeric telemetry and consent gates remain intact.
* One immutable, fixed-size bitmap; no network, registry or task integration. Resource lookup uses a held local non-reparse EXE, ExtractIconEx index zero, no executing exe/no shell handler, bounded 512 MiB input, released HICON. WPF converts to 20×20 premultiplied BGRA, clears transparent RGB, and checks alpha bounds. The user-chosen Studio PNG override is ignored for Island.
* A one-slot cache is local to the currently verified live target. Tickets are invalidated on link, grant, image, foreground and generation changes; async worker accepts only a current ticket. At most one extraction in flight plus the latest desired target, no repeated extraction within unchanged scope. While icon mode is opted in, foreground scope is revalidated by an approximately one-second Dispatcher pulse (and normal source publications); no heartbeat extension by the consumer without authorization. Lock/disconnect/logoff/suspend drops the grant, a fresh explicit opt-in is required. Grant removal retires queued icon payload; data already in flight cannot acquire more lifetime. Physical measurement of the extra polling/rendering cost is NOT_RUN.

## Wire
On the icon-negotiated private route only, exactly 24-byte header:
```
0..3 NXG1
4    10
5..7 1,0,0
8..9 inner length UInt16 LE (≤748)
10..11 tile length UInt16 LE (1600)
12..15 reserved zero
16..23 authorization machine uptime UInt64 LE
24..   exactly one existing packet
...    exactly 1600 bytes, 20×20 top-down BGRA premultiplied
```
Tile RGB channels ≤ alpha, zero-alpha pixel RGB must be zero, at least one pixel alpha nonzero. No recursive V10 or hidden/revoked/finished context. Existing live packet validation and lifetime remain authoritative. New stamp is only supplied after a fresh foreground verification. It expires on its own after 2000 ms; same stamped repeated content cannot extend it. Every subsequent unwrapped ordinary packet replaces old icon with missing. Invalid wrapper fails closed at consumer. The receiver is responsible for retiring private content at EOF, lock, expired context and unsupported local rendering. It never uses the bytes in normal preview, desktop export, title or resource cache.

The existing own-HWND private render block must also enforce the WM_PRINT and WM_PRINTCLIENT refusal policy during presence of a private tile. This is not a guarantee against recording or OS/external capture of visible pixels. User tooltip explicitly notes the limit. No forced whole-Island WDA setting.

## Tests and qualification
`dotnet run --project tests/Nexora.Foundation.Tests` covers canonical wrapper, bad alpha/size, stale and future stamp, stale inner, hide/clear/finished/recur and bad lengths, primary vs alternate, exclusion/revocation, old generation same PID and late cache result. Ordinary app cross-build: `dotnet build src/Nexora.App -p:EnableWindowsTargeting=true -warnaserror`.

Separate integrated Windows fixture uses existing verified hosted clipboard-island pair and explicit `NEXORA_GAMING_ICON_PAIR=1` with `NEXORA_GAMING_ISLAND_LOCAL_PRINT_QA=1`, `NEXORA_GAMING_ISLAND_LINK_QA=1`, `NEXORA_ISOLATED_CLIPBOARD_QA=1` and the established self-package authentication variables. Reads only the actually running pinned Studio own Nexora.exe's resource as synthetic game art. It sends supported metrics through real op 2 then op 3 writers. Expected fixed marker classes: C ordinary owned-window render, P private context prints denied without icon, I actual icon render plus print denial; then P after expiry or plain packet, C after revoke and clean exits of both owned generation handles. No game launched or arbitrary screenshot retained. For legal ordinary product packages proof is not instrumented; this fixture is for dedicated compile-time hosted probe only. No claims of native or physical pass until independent results from that integrated commit.

Reference: [Microsoft ExtractIconExW](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-ExtractIconExW). Windows may capture the visible content using supported or unsupported external tools; the private renderer and bounded sender are not DRM.
