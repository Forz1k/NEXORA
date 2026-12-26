# Connect v1 · private loopback pairing worker

**A real local pairing rehearsal, not phone-to-PC transport.** The worker is an independently started plain-user process. No changes to Studio, Runtime startup, firewall, trusted certificates or discovery. It never binds to Wi-Fi or starts automatically. The CLI with no arguments prints help and exits; only `--loopback` starts it. An explicit `quit` or closed owner input ends the worker and invalidates every session.

## Try it
1. Run `Nexora.Connect.exe --loopback` from your own console (or `dotnet run --project src/Nexora.Connect -- --loopback`).
2. Open the exact displayed `http://127.0.0.1:PORT` in a browser **on this computer**. A phone's loopback is the phone, not the PC.
3. At the owner console type `invite`; enter the one-use 8-digit code in the page. Do not copy console output into shared logs. Reissuing an invitation invalidates any pending request. It does not revoke existing sessions.
4. Compare the public request ID on both surfaces. A device label is only a display name, not an authenticated hardware identity. Only the local console can `approve ID`. The client may now read its own session status, check the worker uptime, or disconnect.
5. The console `list` shows grants and pending requests; `revoke ID` ends a grant immediately. A subsequent status call returns denied, not stale success. UI refresh is explicit. Reloading discards credentials; revoke the old grant (or let it expire), then re-pair. No long-term trust or persistent reconnect.

## Contract and trust boundary
- Fixed IPv4 loopback on a random port; no external endpoint switch, wildcard, proxy middleware, developer-certificate registration, settings file or environment-defined endpoints.
- Strict Host, Origin and (if present) Sec-Fetch-Site for requests. POST JSON only. No CORS. UI is three embedded resources; CSP disallows other sources, iframes, forms or inline scripts. No storage, cookies, clipboard, camera, microphone, telemetry export, private IP scans, filesystem requests or arbitrary URLs.
- At most one invitation/pending request, four grants, 90s invitation/pending lifetime, five incorrect code attempts, 15-minute absolute grant lifetime. Monotonic time, bounded server connection/header/body limits, global 80-request/10s API budget. Inputs bounded before use; no secrets in application logs. Code explicitly visible only to operator; owner console output must be treated as sensitive.
- One-use claim proof and separate session token from OS RNG. Only their hashes live in worker state; credentials temporarily exist in process/browser memory and localhost HTTP. No credentials in URLs. A cancellation using the pending proof can revoke only its own grant if a claim raced the UI cancellation. A status read is idempotent and repeatable; this is **not** anti-replay for arbitrary commands.
- POST `/v1/pair` consumes invite; `claim` requests status or one-time grant; `cancel` withdraws; `status` returns the authenticated device's two read/disconnect capabilities and actual worker uptime; `disconnect` revokes. `X-Nexora-Proof` holds the stage-specific capability. No owner approval or device list HTTP endpoint. No fake media, power, transport, Aurora, or file controls.
- No TLS on loopback; a hostile same-user process with console access/debug privileges, an extension with page access or captured bearer credential is outside this rehearsal's protection. Numeric code alone is not device or transport identity. Do not expose this service through proxies/port-forwarding/tunnels. Per-device TLS-bound identities, approved local HTTPS certificate trust on iOS, secure storage, idle/resume/reconnect, role granularity for future actions and independent physical LAN qualification are required before LAN functionality. No remote keyboard, desktop capture, admin, UPnP or relay implementation.

## Verify
```
dotnet build src/Nexora.Connect -c Release
dotnet run --project tests/Connect/ProtocolChecks -c Release
python tests/Connect/http_smoke.py --dll src/Nexora.Connect/bin/Release/net10.0/Nexora.Connect.dll
python tests/Connect/e2e.py --dll src/Nexora.Connect/bin/Release/net10.0/Nexora.Connect.dll --chromium PATH_TO_CHROMIUM --evidence LOCAL_PRIVATE_DIRECTORY
```
Last test uses Python Playwright, synthetic data and a real disposable browser. It captures only the application page and performs explicit owner decisions over the worker's stdin in a test-owned process. It does not act on real consent prompts. Browser is a test dependency, never distributed in the app. No third-party code or UI assets copied.

## Build
`dotnet publish src/Nexora.Connect -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o PRIVATE_OUTPUT`.
Include the .NET runtime and ASP.NET Core runtime LICENSE and THIRD-PARTY-NOTICES from the exact published packages when distributing. The Windows executable, if present in the private QA bundle, is **unsigned**, not installed or automatically run. Cross-publication is not a Windows or iOS hardware acceptance result.
