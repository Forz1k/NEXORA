# Connect v2 · authenticated HTTPS loopback rehearsal

**Hosted/local qualification is loopback-only; physical LAN and phone-to-PC are NOT_RUN.** This worker is explicitly HTTPS-only; the previous V24 `--loopback` HTTP rehearsal is not a fallback. No arguments prints help and exits; `--loopback`, `--lan` and malformed invocation refuse to start. No changes to Studio, Runtime startup, firewall, trusted certificates or discovery. No other listener, automatic certificate generation, CA distribution, auto-trust, installation or normal background service. An explicit `quit` or closed owner input ends the worker and invalidates every session.

## Windows enrollment gate

Windows Schannel cannot use an ephemeral imported private key for TLS server authentication. Actual hosted run 52009208236 failed the handshake after enrollment. Ordinary Windows PFX startup is **blocked**, not silently changed to persist a user key. A temporary current-user key import without PersistKeySet is tested only for short-lived synthetic fixtures on GitHub-hosted CI; no certificate-store enrollment or root trust change. Hosted repeat 52009688808 successfully negotiated TLS1.2 and TLS1.3 but the unknown-CA negative failed. .NET 10 source revealed explicit SslStream chain-context construction on Windows can automatically populate Intermediate CA stores. This violates our no-store-change gate even if it is not Windows root trust. The corrected Windows fixture path supplies the server leaf directly, uses no intermediate-chain context and expects clients to hold the dedicated direct-signing root independently. It refuses issuer/CRL lookup hints. Actual hosted checks must show exact fixture leaf/root absent in CurrentUser and LocalMachine My/CA/ROOT before, during, after handshakes and at exit. The normal-exit test observes only new user-key filename metadata and checks residual files; crash cleanup/all provider state is not proven. The ordinary PFX-import path remains blocked. An experimental read-only pre-provisioned CurrentUser/My lookup path is described below; real owner provisioning and physical acceptance remain unqualified.

## Owner enrollment and use (ordinary Linux rehearsal)

1. Obtain a dedicated, short-lived, **owner-controlled** local PKI by an independently reviewed provisioning process. Do not copy a production/private CA or its private key into this app. The worker accepts a leaf-only, password-protected PKCS#12 (PFX, max 64 KiB), one public PEM-encoded root CA (max 16 KiB), and both certificate SHA-256 fingerprints obtained separately through the trusted provisioning channel. The leaf is signed directly by this CA with a single IP SAN 127.0.0.1, current validity, explicit serverAuth EKU, DigitalSignature key usage, non-CA Basic Constraints and RSA ≥2048 or approved EC key; the CA must have CA constraints, keyCertSign and a modern signing key. Subject name is not an identity substitute. A SHA-256 pin is over **DER certificate bytes**, not the PFX/PEM file or public key. Do not enroll unknown/downloaded roots or accept a printed attacker-controlled certificate fingerprint as trusted evidence.
2. Run `Nexora.Connect.exe --tls-loopback LEAF.pfx CA.pem LEAF_SHA256 CA_SHA256` in your own console or `dotnet run --project src/Nexora.Connect -- --tls-loopback LEAF.pfx CA.pem LEAF_SHA256 CA_SHA256`. Enter the PFX password at the non-echoing local prompt. The ordinary owner path refuses redirected stdin, stdout and stderr to prevent accidentally printing invite codes into logs; no argv/env/password-file option. Failure of any certificate/chain/pin check refuses startup. No automatic dev certificate or HTTP.
3. Separately ensure the exact private public CA is trusted in the intended client **through trusted enrollment**. The app does not import it, or create trust on your system. Trusting a root can authorize other certificates from that CA, so use a narrowly scoped disposable profile and a dedicated CA for qualification. Never click through certificate warnings, disable validation, or use these instructions to add a root globally. A real portable owner enrollment flow and removal/recovery UX are open product work; private QA only.
4. Open only the displayed `https://127.0.0.1:PORT` in that authorized local browser. A phone's loopback is the phone, not the PC. A valid trusted connection to this address provides **server** authentication; it is not device or client-certificate authentication.
5. On the console type `invite`; enter the one-use 8-digit code in the HTTPS page. Code lives 90 seconds; reissue invalidates any pending request. It does not revoke existing sessions.
6. Compare the public request ID on both surfaces. A device label is only a display name, not an authenticated hardware identity. Only the local console can `approve ID`. The client may now read its own session status, check actual worker uptime, or disconnect.
7. Console `list` shows grants and pending requests; `revoke ID` ends a grant immediately. A subsequent status call returns denied, not stale success. UI refresh is explicit. Reload discards credentials; revoke the old grant (or let it expire), then re-pair. No persistent reconnect.

## Transport / trust boundary
- Fixed IPv4 loopback on a random port; no external endpoint switch, wildcard, proxy middleware, settings file or environment-defined endpoints. TLS1.2/1.3 only. Server PKCS#12 loaded with ephemeral key flags. Bounded file read, pin check against the loaded object, explicit local CA chain custom trust; certificate context constructed offline on Linux; on Windows synthetic fixture only direct leaf, with no explicit intermediate chain context to avoid certificate-store side effects. No AIA/downloads or CRL lookup. Expired cert rejected at startup, new handshake and request. The private root is not imported or used to change OS trust; no private root key is ever needed by the worker. Password is temporarily managed memory; no guaranteed physical memory zeroing. Neither this worker nor a synthetic fixture is production PKI software. Key compromise revocation/rotation product flow remains open: stop listener, revoke grants, remove compromised root/enrollment, reprovision; no online CRL.
- Strict exact HTTPS Host, Origin and (if present) Sec-Fetch-Site for requests. POST JSON only. No CORS. UI is three embedded resources; CSP disallows other sources, iframes, forms or inline scripts. No storage, cookies, clipboard, camera, microphone, telemetry export, private IP scans, filesystem requests or arbitrary URLs.
- At most one invitation/pending request, four grants, 90s invitation/pending lifetime, five incorrect code attempts, 15-minute absolute grant lifetime. Monotonic time, bounded server connection/header/body limits, global 80-request/10s API budget. Inputs bounded before use; no secrets in application logs. Code explicitly visible only to operator; owner console output must be treated as sensitive.
- One-use claim proof and separate session token from OS RNG. Only their hashes live in worker state; credentials temporarily exist in process/browser memory and travel inside the authenticated HTTPS connection. No credentials in URLs. A cancellation using the pending proof can revoke only its own grant if a claim raced the UI cancellation. A status read is idempotent and repeatable; this is **not** anti-replay for arbitrary commands.
- POST `/v1/pair` consumes invite; `claim` requests status or one-time grant; `cancel` withdraws; `status` returns the authenticated device's two read/disconnect capabilities, transport label and actual worker uptime; `disconnect` revokes. `X-Nexora-Proof` holds the stage-specific capability. No owner approval or device list HTTP endpoint. No fake media, power, transport, Aurora, or file controls.
- Not mTLS and no TLS-channel binding or hardware-backed device identity. A hostile same-user process with console access/debug privileges, an extension with page access or captured bearer credential is outside this rehearsal's protection. Numeric code alone is not device or transport identity. Do not expose this service through proxies/port-forwarding/tunnels. Per-device TLS-bound identities, approved local HTTPS certificate trust on iOS, secure storage, idle/resume/reconnect, role granularity for future actions and independent physical LAN qualification are required before LAN functionality. No remote keyboard, desktop capture, admin, UPnP or relay implementation.

## Verify (synthetic only)
```
dotnet build src/Nexora.Connect -c Release
dotnet run --project tests/Connect/ProtocolChecks -c Release
dotnet build tests/Connect/CertificateFixture -c Release
python tests/Connect/http_smoke.py --dll src/Nexora.Connect/bin/Release/net10.0/Nexora.Connect.dll
# Linux actual ordinary password prompt, with test-owned pseudo terminal
python tests/Connect/owner_console.py --dll src/Nexora.Connect/bin/Release/net10.0/Nexora.Connect.dll
# Linux Playwright and NSS certutil, temporary HOME and browser profile, no trust in system store
python tests/Connect/e2e.py --dll src/Nexora.Connect/bin/Release/net10.0/Nexora.Connect.dll --chromium PATH_TO_CHROMIUM --evidence LOCAL_PRIVATE_DIRECTORY
```
CertificateFixture creates test-only RSA-2048 CA and leaf; CA private key never exported, leaf PFX encrypted with random password passed through test-owned stdin pipe; private directory destroyed by context manager. No root key, password, PFX, browser profile or device sessions in QA materials. An explicitly marked `--synthetic-fixture-stdin` test invocation supports the hosted test-owned pipe (both leaf/CA have exact synthetic subjects and lifetimes <=2 h; identical chain, pin and TLS checks). Never use it to enter a real certificate password. Ordinary owner mode independently proved via PTY, using a distinct non-fixture CA.

The browser test verifies that unknown CA fails, then adds only the public ephemeral test CA to a new disposable NSS database, loads HTTPS with normal certificate checks, and verifies pairing/disconnect/revoke. No `ignore_https_errors`, proxy or TLS exception; no permanent trust change. Browser is a test dependency, never distributed in the app. No copied third-party UI assets; the separately pinned, licensed offline QR encoder is documented below.

## Build
`dotnet publish src/Nexora.Connect -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o PRIVATE_OUTPUT`.
Include .NET runtime and ASP.NET Core runtime LICENSE and THIRD-PARTY-NOTICES from exact packages when distributing. A cross-built Windows executable is unsigned and not installed/automatically run. Cross-publication is not a Windows or iOS hardware acceptance result.

## Synthetic TXT transfer rehearsal (P3.3, explicit test only)

No ordinary file transfer, local file picker, user data input, arbitrary output destination, execution/opening, or disk publication. A normal Connect session does not get this route/capability. The test-owned process must append `--synthetic-transfer-lab` **after** the existing `--synthetic-fixture-stdin` marker; the same short-lived synthetic PKI checks still run, Windows only GitHub-hosted and the ordinary Windows gate is unchanged.

- The only accepted manifest is authored `nexora-connect-fixture.txt` (4,416 bytes, MIME `text/plain`, exact uppercase SHA-256 `4BAA3334915D4BF9BA2B67DA1D9040617C0CBCF90081ADA758B025196B653C0E`); the literal content is deterministic and embedded in tests/UI/worker, **not read from any path**. Exact name match rejects path components, device names, ADS, Unicode/normalization aliases and alternate names. No representation of a destination path, link, file handle or execution permission exists.
- Authenticated session submits POST `/v1/transfer/request` JSON string fields `name,size,sha256,contentType`. Console shows public random transfer ID; operator must issue `transfer-approve ID` after reviewing `transfer-list` (device ID, fixed fixture name, received count, phase). `transfer-reject ID` cancels. Pair approval does not grant transfer approval. One job per grant, <=4 jobs; absolute 90s from request, grant expiration/revoke/disconnect also removes job.
- Client uses `/v1/transfer/status` (JSON ID) while pending. After approval, POST `/v1/transfer/chunk` with `application/octet-stream`, exact Content-Length (1–512), auth proof, public transfer ID, canonical offset headers. Offset, length, and bytes must match the next slice of fixed fixture. No append, rewind, duplicate or concurrent retry policy. Input response uses verified byte count; first partial request body timeout 5s. No request-body commit after revoked/expired/cancelled grant. Incomplete/truncated body once handler entered cancels the job. A TCP/TLS interruption before a request is actually received cannot identify a transfer; the existing state expires or can be explicitly cancelled. No success claim for incomplete data.
- The worker feeds bytes to incremental SHA-256, zeros its chunk buffer after handling; no payload file or retained chunk array. Verified digest field is only set after all bytes match. Receipt has `published:false, storage:"memory-only"`. Final browser shows “SHA-256 совпал. Файл не сохранён.” Closing receipt or POST `/v1/transfer/cancel` removes job. TLS/session protections are not bypassed.
- Pairing gate serializes transfer transitions with session expiry and revocation. Validating request body outside its lock does not authorize commit; token/ID/state checked again inside lock once body is received. On interrupted response the client never fabricates a receipt. No arbitrary network transfer or file-system parser.
- Actual symlink/hardlink sentinels in test-owned directory were untouched despite exact same fixture name: the worker never opened any output path. This is **absence of filesystem access**, not approval of Windows NTFS reparse/hardlink/TOCTOU security. Explicit safe publication remains BLOCKED until a reviewed handle-bound non-overwrite destination and independent Windows/physical tests. No real data or phone.

Additional verification (build fixture as in above TLS tests):
```
python tests/Connect/transfer_smoke.py --dll src/Nexora.Connect/bin/Release/net10.0/Nexora.Connect.dll
python tests/Connect/e2e.py --transfer --dll src/Nexora.Connect/bin/Release/net10.0/Nexora.Connect.dll --chromium PATH_TO_CHROMIUM --evidence LOCAL_PRIVATE_DIRECTORY
```

Actual Linux loopback tests verify transfer consent, path/alias exclusions, byte identity and streaming digest, cross-session denial, partial socket abort, in-flight revoke, no destination publication and browser session lifecycle. Windows CI plan adds transfer smoke under existing hosted synthetic temporary-key restrictions with the same exact cert-store/normal-exit side-effect gate; not a physical or production claim.

## Experimental Windows pre-provisioned owner certificate

This separate engineering path allows **read-only** selection of an already owner-provisioned certificate, not an installer or automatic trust enrollment:

`Nexora.Connect.exe --tls-current-user-cert CA.pem LEAF_SHA256 CA_SHA256`

- Obtain the two exact DER SHA-256 pins out-of-band from the reviewed owner provisioning process. The worker opens only CurrentUser/My, ReadOnly and OpenExistingOnly; find exactly one SHA-256 pinned leaf. All prior checks still apply: direct custom-root chain, validity, exact 127.0.0.1 SAN, serverAuth + signing key constraints, strong algorithm, no issuer/CRL lookup hints, no fallback to another certificate or HTTP.
- The initial narrow path accepts a pre-existing, persisted, current-user RSA CNG Microsoft Software Key Storage Provider key, associated public SPKI must match leaf. Reject machine keys, ephemeral keys, absent private key and other providers rather than silently importing/exporting/replacing credentials. The app does not create, install, export private material, delete or reassign a key, certificate or trust root. Public CA file is not imported. Direct-leaf Schannel path avoids the .NET intermediate context side effect; clients must independently trust the exact direct CA.
- Owner CLI requires real console input/output/error (no password in this path). A certificate removed/reassociated or expired after start fails closed at the next TLS handshake and HTTP request: reopen exact store lookup read-only and compare pinned raw leaf and persistent key identity. One observed disappearance/reassociation/expiry latches denial for this process lifetime, even if the exact certificate returns; restart explicitly and pair again. No background polling and no claimed detection of changes made/restored between requests. Per-request store read cost is unmeasured; normal functions remain low-volume loopback only. No claim of mTLS, durable clients, LAN or iPhone.
- Ordinary provisioning is outside this iteration: no instructions to install a root broadly or click through a certificate warning. Before any owner deployment, review safe creation/renewal/revocation, the dedicated CA, OS and client trust UX, privileges, signed package and real Windows client acceptance. No automatic import flow.
- Test-only `--synthetic-store-fixture` permits redirected synthetic console only on disposable hosted CI and only for exact marked short-lived fixture identity; read-only worker behavior identical. The **separate test fixture executable** explicitly provisions a random-name non-exportable software key and exact synthetic leaf in CurrentUser/My, not CA/Root stores. Root key never persists. It removes only the exact leaf it inserted and deletes only the owned CNG key handle it created, checks absence afterwards; no unrelated certificate or key cleanup. Crash recovery and physical device trust remain unproven.

Windows hosted qualification command (only in disposable CI, not an owner's PC):
`python tests/Connect/owner_store_smoke.py --dll src/Nexora.Connect/bin/Release/net10.0/Nexora.Connect.dll`

Expected test proves independent valid/untrusted CA handshakes, strict pins, normal session, no extra observed worker certificate/key writes, exact owner removal invalidates both established HTTP and new TLS, and fixture cleanup. Build/test on Linux alone is NOT Windows provider qualification. Do not mark ready until actual hosted output confirms each gate.

The CurrentUser/My certificate store path, including its synthetic fixture marker, never enables the synthetic transfer capability. Transfer remains exclusive to the existing marked PFX synthetic lab.

## Experimental private-LAN eligibility (P3.4, no actual LAN qualification)

**Opt-in narrow Windows x64 path; default remains no listener.** A separate explicit real operator console command (no synthetic/test marker, no hosted activation, no redirected console):

`Nexora.Connect.exe --tls-private-lan EXACT_IPV4 CA.pem LEAF_SHA256 CA_SHA256`

1. Provide the exact canonical assigned RFC1918 IPv4 address of the intended approved physical Ethernet/Wi-Fi adapter, not a guessed IP/hostname, wildcard, loopback, public, multicast, link-local, VPN or IPv6. Current scope intentionally allows actual observed private /24–/30 only; broader prefixes, point-to-point /31, /32 and network/broadcast addresses rejected. No fallback or automatic selection. Private address space does **not** make a shared network trusted.
2. The worker must independently observe exactly one matching assigned IPv4 on an up adapter, DAD preferred; read-only Windows x64 GetIfEntry2Ex(NormalWithoutStatistics) state confirms same index/GUID/LUID, nonempty network GUID, hardware interface and connector present, active connected/admin-up/oper-up, physical 802.3/native WLAN medium, no tunnel/filter/disconnected/paused/unauthenticated/endpoint indicators. Unknown/unavailable/ambiguous state fails closed. It does not claim ability to detect every VPN or unsafe routed/bridged network and does not change Windows network profile/category. Operator must independently identify the intended private subnet. API calls are synchronous, delayed observations refused (>2s recorded), no hard driver-call timeout or physical performance qualification.
3. Pre-provision one owner-controlled RSA CNG software-key leaf in CurrentUser/My; exact SHA256 and separate CA PEM pin obtained out of band from trusted provisioning. All previously documented read-only store checks apply, except leaf must have **one exact selected IPv4 SAN**. No CN, alternative IP, DNS, IPv6 or any other SAN GeneralName accepted. Direct root signing, EKU, key constraints, expiry, no network retrieval hints. No root install, automatic trust, transfer of private key or certificate exception. User must independently qualify client trust: if the phone/browser cannot authenticate the intended CA, stop, do not click through. iOS manual certificate/profile full trust can affect system trust and needs separate explicit owner authorization; no such action performed here.
4. Only after address/interface and cert eligibility succeed, the visible console displays scope, actual prefix, risks, and exact confirmation `BIND <selected IPv4>`. Anything else exits; no listener until this second consent. Recheck cert/interface after consent and before/after bind. HTTPS random port on exactly one selected IPv4, no UPnP, firewall change, proxy, relay, wildcard binding, DNS discovery or automatic network configuration. The operator gets the exact URL; type `qr` locally for an offline origin-only symbol (see below). No code, credential, trust pin or other data in URL/QR. If Windows firewall blocks reachability, do not automatically change it.
5. The experimental authorization lease lasts at most 15 minutes from successful interface eligibility acquisition, including confirmation time. Stop listener at expiry, observed interface invalidation or observed certificate invalidation; new explicit launch required. Exact local endpoint and private same-subnet usable host peer checked before TLS and HTTP; strict exact Host, HTTPS Origin and Fetch-Site remain. Lease checks exact address, prefix, index, GUID, LUID, network GUID and observed link flags per handshake/request. An observed mismatch, missing state or query error latches denial even if restored; no claim to detect network changes made/restored entirely between checks. No background interface polling or real adapter monitoring. A routed/spoofed peer appearing on same subnet is not trusted by address; TLS cert/authenticated bearer and explicit invitation+owner approval remain mandatory.
6. Only own session status and disconnect capabilities. LAN cannot enable synthetic transfer fixture or owner-store test flags; no commands, real files, clipboard, camera, microphone, system telemetry, remote input, process/power, desktop access. Peer IP is not a hardware identity; device label not trusted identity, no mTLS/channel binding/secure persistent device enrollment. Separate LAN-only monotonic budgets prefilter same-subnet peers and cap handshakes at 32/10s and all HTTP requests (including GET) at 80/10s before expensive native/store rechecks; rate pressure does not revoke the lease, and request throttling returns 429. Existing POST/connection budget and short one-use invitation remain; hostile shared peers may still cause denial of service.

**Validation scope**: deterministic address/subnet/adapter/flags/peer/consent/lease and actual generated certificate SAN tests, managed/native x64 buffer layout checks; actual hosted Windows probe reads only the known loopback interface state via GetIfEntry2Ex (no non-loopback listener or private interface query), existing real HTTPS/transfer/store qualification remains loopback-only. A redirected/test invocation of the LAN CLI must refuse before any adapter query or bind, even with synthetic credentials. Actual physical Windows 10 adapter/network/driver eligibility, selected LAN bind, firewall reachability, CA provisioning on iPhone, Safari TLS and phone pairing remain **NOT_RUN / BLOCKED for release**. No real LAN/IP, certificate/trust changes or owner hardware used in this work.

## Owner-console pairing QR (P3.5)

Once the exact listener has started and passed the identity/eligibility checks, type
`qr` in the same private operator console. The symbol encodes **only** the exact
HTTPS origin `https://<bound IPv4>:<assigned port>` (no trailing path, query, userinfo,
fragment, invite, ticket, session, certificate/CA fingerprint or credentials).
The printed URL is also visible. For loopback, scan/open only on the same host;
a phone scanning 127.0.0.1 would open its own device, not this PC. For the
experimental LAN path, an ordinary explicit qualified adapter + pre-provisioned
identity + separate BIND consent is still required. No discovery or new listener
is created by the QR command.

QR opens the page, **not an authenticated session or certificate trust**.
Independently verify the previously enrolled CA/server identity; never bypass
a TLS warning. Then issue the separate `invite` command, enter the short one-use
code in the trusted client, and explicitly approve the matching request ID on
the local console. QR rendering does not mutate pairing state. A new listening
port gets a new origin; an old QR is not a persistent reconnect grant.
No new web route, screenshot capture, outside QR service, automatic trust,
clipboard, file output, private-data reading, persistent QR cache or network
request is introduced.

The console renders QR Model 2 locally with black modules on white background
and four modules of quiet zone. For unsupported/no-color/redirected or narrow
terminals, the app prints the exact text URL and explains the fallback instead
of pretending a symbol is scannable. Color attributes are restored to previously
known Console colors (terminal defaults where unknown). Custom terminal palettes,
font glyph/physical display quality and a real iPhone camera scan are not qualified;
use the exact text URL if contrast or scan quality is inadequate.

The sole new app dependency is [Net.Codecrete.QrCodeGenerator 3.2.1](https://www.nuget.org/packages/Net.Codecrete.QrCodeGenerator/3.2.1),
MIT, zero declared transitive dependencies; official NuGet package, exact
version and content hash in framework-dependent, win-x64 and win-x64 single-file publish lock files.
The full upstream license `QR_LICENSE.txt` is copied into build/publish output.
See `QR_DEPENDENCY.md` for provenance. No runtime network access is needed for QR.

Linux synthetic owner-console reproduction (existing .NET SDK, Python stdlib
and independently available system libzbar, no install by the app):
```
dotnet build src/Nexora.Connect -c Release
dotnet build tests/Connect/CertificateFixture -c Release
python tests/Connect/qr_smoke.py --dll src/Nexora.Connect/bin/Release/net10.0/Nexora.Connect.dll
```
Optional `--qr-image PRIVATE_TEST_DIRECTORY/qr.png` saves a lossless diagnostic
raster of the QR actually printed to the **synthetic** PTY. It is not a physical
screenshot. The test decodes the observed terminal cells with independent ZBar,
confirms the exact bound origin, uses that verified loopback URL over normal
authenticated TLS, and checks consent, origin, query, revocation and terminal
fallbacks. No real LAN or mobile is activated; physical Windows terminal/camera
qualification remains NOT_RUN. Hosted redirected smoke confirms URL-only
fallback without printing QR art in captured logs.

## Windows owner panel (experimental standalone, not Studio installation)

After explicitly starting the existing approved certificate/identity route, run
`panel` in the same private owner console. This opens a native local window of
that **already running Connect worker**, not a second listener or companion
process. On private-LAN builds the normal read-only pre-provisioned store and
interface selection, typed BIND consent, TLS trust and 15-minute lease are
unchanged. No package is integrated into Studio, no root/firewall/certificate
is installed, no relay, no network changes, no automatic connection. This
window is available only in ordinary Windows owner-console use, with the
existing disposable hosted synthetic owner-store fixture as explicit test
exception. It is not available in the synthetic transfer/monitor laboratories.

- The QR on the native panel uses the actual HTTPS origin with the four-module
  quiet zone, integer-sized black/white modules and no invite/session/credential
  in that QR or URL. Validate the dedicated TLS trust independently; never
  dismiss a certificate warning. Loopback on a phone is **not the PC**.
- Explicitly create the 90-second invitation. Enter the code in the trusted
  browser, then select the request row with the exactly matching public ID and
  click «Одобрить совпавший ID». Client names are unverified display text.
  The list indicates requested/owner-approved/connected states and monotonic
  remaining lifetime. This does not grant system control; only the existing
  own-session status/disconnect scope.
- Select an exact row to revoke the matching request/session. A stale selection
  cannot approve or revoke another incarnation; the local owner model stores
  opaque lifetime fences, not session credentials. «Отозвать все» is an
  explicit cancellation of all existing/pending grants and invitations.
- Close the window or choose «Вернуться в консоль» to cancel any unused
  invitation and unclaimed request while preserving established connections.
  Open again explicitly; no duplicate panels. «Остановить Connect» revokes all
  and ends the current worker. Identity/interface/lease failure stops the
  worker. No arbitrary URL, file path, executable, account or action scope.

The owner surface uses native Windows controls with keyboard navigation and a
QR-only GDI draw routine, no extra runtime dependencies, system hooks,
clipboard access or new HTTP administration route. It carries temporary codes
in local process/window memory only; never logs them or stores them in settings.
The supplied label is inert, not interpreted as a path or command. Anyone with
physical access to the owner's already-authorized console/window is in the
existing owner trust boundary.

Hosted testing (only disposable Windows fixture):
`python tests/Connect/owner_store_smoke.py --owner-panel --panel-evidence PRIVATE_QA_DIR --dll src/Nexora.Connect/bin/Release/net10.0/Nexora.Connect.dll`.
Build the existing ProtocolChecks and CertificateFixture projects first.
The test owns the worker and provisions the fixture certificate, checks
trusted/untrusted HTTPS, existing pin restrictions, then explicitly opens the
panel, compares its actual owned PrintWindow QR cells to the exact HTTPS-origin
matrix, creates/approves/revokes real synthetic sessions using owned HWND
messages, closes/reopens and confirms certificate/key and worker cleanup.
The optional captured panel is synthetic and taken **before generating an invite**.
No system screen capture/global input, actual Wi-Fi/iPhone, physical keyboard,
publisher signing or installed Studio integration is asserted.

## V44 · actual NTFS publication of the fixed laboratory TXT (not personal transfer)

A **separate hosted synthetic lab** can now publish the previously verified
4,416-byte authored fixture. Ordinary Connect and private-LAN builds do not offer
file transfer. The ordinary synthetic memory-only lab retains its original
capability and receipt; it cannot invoke publication. No arbitrary client file,
name, path, user directory, auto-open, overwrite, shell execution or relay
has been enabled.

In a disposable Windows x64 GitHub-hosted fixture only, append
`--synthetic-publish-lab RECEIPT_DIR` after the existing
`--synthetic-fixture-stdin --synthetic-transfer-lab` markers, and set
`NEXORA_CONNECT_PUBLISH_HOSTED=1`. The chosen directory must already be empty
and exactly `RUNNER_TEMP/nexora-connect-receipt-*/receipt`, canonical local
fixed NTFS. The existing synthetic TLS certificate, pin and loopback gates
still apply. Normal owner and LAN routes reject this extra mode. The captured
directory identity is valid for one publication attempt within five minutes;
no destination is received over HTTPS. This guard is for disposable fixture
scope, not an external authentication boundary.

Pair the synthetic client in the usual way, request the fixed manifest,
approve the upload separately with `transfer-approve ID` and verify the
actual incoming bytes and SHA-256. Even in publication mode no file is
created by these steps. The uploaded bytes are retained only in this mode
in a bounded 4,416-byte memory buffer; abort/revoke/expiry/worker disposal
wipe it. Only a separate local `transfer-publish ID` for the verified
job may attempt publication. The browser has only a status-refresh button,
not a publish operation. It shows a saved receipt only after authenticated
`phase:"published", published:true, storage:"owner-file"` with the exact
digest. Cancellation/revocation after an already published result removes
that report, never the saved file. No retry on rejected/uncertain result.
The pairing lock orders approval, revoke, expiry, final publication and
cancellation; the job, session and server lease are checked again before
the atomic operation. A revoke arriving *after* publication cannot recall
an already completed file.

The destination identity is captured at startup and reopened/pinned with
directory/volume identity rechecks for the final commit. Reparse and
non-local/non-NTFS objects are rejected; ancestor pins deny rename/delete,
the exact destination handle is used for relative operations. The
temporary fixed-size verified stage is created with `NtCreateFile`
`FILE_CREATE` relative to this held directory and opened exclusively.
Validate its identity/type/volume/one link/unnamed stream before writing;
flush and verify the complete length and actual readback on the same
source handle. Publish to the fixed `nexora-connect-fixture.txt` basename
using native `NtSetInformationFile(FileRenameInformation)` on the exact
source handle, with a bare fixed basename and NULL RootDirectory: the
documented same-parent rename (not process CWD). ReplaceIfExists FALSE.
The parent/ancestor pins remain held; they are not relaxed to permit a
second target-directory open. No path-based rename, overwrite, file reopen, or
fallback deletion. Existing target names including links collide and
cannot be replaced. On pre-rename error, cancellation or collision the
only deletion request is for the exact newly created staging handle.
Unconfirmed cleanup/publication is a separate failure status; a successfully
renamed final file is never deleted. Directory emptiness is rechecked,
but not a namespace-wide transaction; any competing final basename is
atomically refused. Same-user hostile access is not a trusted external
security boundary.

Hard process/power failure between creation and rename may leave a
synthetic stage; this iteration does **not** claim crash-proof cleanup of
personal bytes and does not automatically sweep any directory. No partial
bytes are published under the final basename. Arbitrary user TXT, actual
phone/LAN, normal product destination/UI, recovery of real personal
transfers, and physical Windows acceptance remain separate gates.

Official Windows APIs:
[NtCreateFile](https://learn.microsoft.com/en-us/windows/win32/api/winternl/nf-winternl-ntcreatefile),
[FILE_RENAME_INFORMATION](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/ns-ntifs-_file_rename_information),
[NtSetInformationFile](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/nf-ntifs-ntsetinformationfile),
[RtlNtStatusToDosError](https://learn.microsoft.com/en-us/windows/win32/api/winternl/nf-winternl-rtlntstatustodoserror).
The explicit hosted owner console reports only bounded phase, NTSTATUS,
I/O status and mapped Win32 codes for publication attempts (no paths,
tokens, keys, or exception messages).
Hosted workflow `ecosystem-connect-publication-lab.yml` verifies actual
stage cancel, positive same-directory handle rename and injected final
collision (exact collision status, not merely arbitrary failure) in a
dedicated temp dir, actual
HTTPS loopback transfer/publish/receipt, cancellation/revoke, replaced
directory identity, reparse and hardlink sentinels, cleanup and baseline
memory-only tests. A blocked collision injection is explicitly NOT_RUN;
no filesystem PASS is fabricated from Linux or a compile-only run.

## V46 · guided Windows owner setup (standalone)

For an ordinary x64 Windows owner console, explicitly run the existing
standalone Connect executable with `--owner-setup`. No-argument behavior
remains help and exit; no startup/autostart, Studio integration, installer
shortcut or external service is enabled. Normal guided mode rejects hosted or
redirected invocation, and cannot be combined with synthetic flags.

The pre-bind native owner form begins with **no chosen mode** and blank
fields. Select the local browser (this PC only) or experimental phone/private
LAN. In the LAN mode enter the exact intended private IPv4; no address is
discovered or guessed by the setup window. Enter an existing public CA PEM
file's canonical local absolute path and both independently known DER SHA-256
fingerprints (64 hexadecimal digits). No certificate creation/import,
OS/iPhone trust changes, firewall changes, path browsing, processes,
credentials, data persistence, or network activity is initiated by editing the
form. Invalid input stays on the form; Cancel or window close exits without
starting a listener.

Only explicit **Проверить и продолжить** submits the selection. The new
path reader accepts an absolute DOS .pem path on a fixed local NTFS volume,
no shares, UNC, device aliases, relative/dot/trailing components or ADS
syntax. It opens each bare component relative to an already-held parent
directory handle without following reparse objects, verifies path and volume,
pins parent identities and reads at most 16 KiB from the same existing
single-link regular file handle with write/delete sharing denied. Other readers
are not excluded. It never opens named alternate streams or an arbitrary
network location. The exact byte snapshot flows to the existing parser,
CurrentUser/My pin, key, direct chain, SAN, validity and other identity checks;
no re-open via path or weakening of certificate policy. Invalid files fail
closed, including reparse/offline/changed objects.

For experimental private LAN the existing selected adapter and certificate
eligibility checks and separate visible typed `BIND <selected IPv4>` are
unchanged. No network trust inferred, no wildcard bind or automatic firewall
change. The local mode can start only after explicit submit and the existing
strict pre-provisioned owner certificate checks. After a successful authorized
listener bind the existing owner QR/device window opens directly in the same
worker. It does **not** create a pairing invitation or approve any client.
Separate invite and exact owner grant are still required. The QR contains only
the exact HTTPS origin; never accept an untrusted certificate. Panel close,
stop, lease, revoke and session limits remain existing behavior.

The new workflow publishes the exact ordinary app-local standalone executable
on a disposable Windows hosted runner (no binary upload), checks empty
invocation and hosted/redirected setup refusal, and exercises the same actual
form through a separate friend test executable which cannot start a server:
owned HWND buttons, invalid/cancel/close, explicit local and LAN selections,
stale IP clearing and no auto-submit. A dedicated owned directory tests the
actual selected-reader success and hardlink, junction, oversized, empty and
missing-file rejection. The synthetic form capture is taken blank via owned
PrintWindow, no personal windows or input. None of these checks enrolls a
certificate or binds a listener. Existing actual synthetic TLS tests remain
separate. Actual owner guided use, installed integration, certificate
provisioning, trusted mobile CA setup, private network bind and iPhone camera
pairing remain **NOT_RUN**; this is not product release approval.

## V49 · separate hosted Night preview request, not desktop control

A paired synthetic client may request one fixed built-in `night` appearance
preview, but only in a separately compiled hosted Windows WPF laboratory.
The normal Connect binary rejects the extra marker before binding, including
with the hosted environment set. The marked build rejects every ordinary
mode, including private LAN and regular guided owner setup; it accepts
exactly the existing synthetic TLS loopback certificate route plus
`--synthetic-preview-lab`, only on disposable hosted Windows with
`NEXORA_CONNECT_PREVIEW_HOSTED=1` and the explicit build marker
`NexoraConnectHostedPreviewBuild=true`. No new package, service, external
relay, LAN mode, account, Studio/Host launch or unrestricted command.

1. Complete ordinary authenticated TLS pairing and owner approval. That alone
   cannot request a preview. Owner issues `allow-preview DEVICE_ID` for one
   exact connected device (90-second monotonic capability, no implicit
   renew). Only this device sees the separate preview capability.
2. Client explicitly requests the fixed Night preview. It receives a public
   opaque request ID and pending receipt. No window is created and there is
   no remote owner-approval route. Only one active request across the worker;
   one request per short grant. Wrong kind/schema, another device, stale
   requests and replays are denied.
3. Owner compares exact ID and separately enters
   `approve-preview REQUEST_ID` (or `reject-preview REQUEST_ID`).
   Pending/opening lifetime 30 seconds; exact grant/device/request permit
   checked under Pairing's same gate before opening the local window. The
   marked build opens one actual WPF window in its own process. It uses
   the existing typed `ModePresetCatalog.Find("night").PreviewOn(new Preferences())`
   product calculation on the synthetic default, and **the same extracted
   WPF presentation source** used by the normal Studio preset preview:
   name, theme, accent swatch, reduced-motion text. No SettingsStore,
   user catalog, desktop setting, wallpaper, process or Apply action is used.
   The remote receipt says shown only after the actual WPF window's rendered
   event, visible owned handle and exact public fields/brush are verified.
   Nothing is applied to Studio or Windows.
4. Client may refresh its own bounded receipt or cancel. Local window Close,
   owner reject/revoke, session revoke/disconnect/expiration, identity loss,
   worker stop or 20-second visible lease ends the exact preview. The
   live WPF window alone reconciles every 250 ms; there is no idle preview
   timer and no automatic restart. Revocation serialized after a successful
   show cannot recall the already displayed public image. The visible window
   closes on the next responsive reconciliation. No claim of hard OS
   dispatcher watchdog. An explicit fresh grant is needed for another
   request. `preview-list` shows credential-free public IDs in the owner
   console; `revoke-preview DEVICE_ID` removes the preview grant without
   disconnecting the base session.

The WPF implementation is compiled only in the distinct marked build,
framework-dependent Windows x64, with a separately generated locked
restore. The normal project does not compile it or link the WPF presentation
source. The Studio's existing local preview/Apply/Undo behavior remains; no
new installed inbound interface is asserted. Hosted test exercises actual
TLS, grants, cancel/revoke/close/expiry and exact rendered WPF control
evidence. Any capture is limited to the owned fixed public preview window;
blank/unavailable PrintWindow is explicitly not visual evidence. Test binary
and installer are never uploaded. Actual owner pre-provisioned guided use,
installed Studio remote control, physical phone, private network binding and
all side-effecting remote actions remain NOT_RUN/outside this scope.

## Protected Studio package integration (V53)

The optional exact app-local protected package now stages this ordinary
self-contained worker and exposes a fixed explicitly owned launch in Studio
Settings. The standard unanchored installer and standalone CLI keep their
existing behavior; no listener is started merely by opening Studio. See
[Connect package boundary and qualification](../../docs/local-connect-package.md).
This is a source/hosted qualification path, not physical owner-phone acceptance
or an approval to distribute an unsigned installer.

## Normal protected shared monitor (V61 candidate)

Only the separately compiled exact protected normal app-local Connect package can offer read-only CPU/RAM, from the existing pinned same-slot Studio Host. Select the separate Studio **Пульт с мониторингом** route; the existing **Открыть Connect** console option remains pairing/status only. Protected windowed startup requires authenticated parent proof before setup and never falls back to console. LAN needs exact typed BIND in its second visible confirmation window. Closing the owner panel stops the listener and revokes all. Pairing alone never grants monitoring. The owner selects the exact connected row and separately grants 120 seconds. One manual demand only, no Host launch, no network/identity policy change, no metrics in logs, no arbitrary control. Ordinary unanchored builds and directly invoked guided/manual CLI remain status/disconnect only, even when a sibling Host is present. The normal capability requires a retained same-slot Studio creator and its bounded owned child job. See [normal shared monitor and distinct proof scopes](../../docs/connect-normal-shared-monitor.md).
