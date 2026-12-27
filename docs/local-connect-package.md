# Connect normal user-facing app-local package (V53 / P3)

Studio → Settings → **Phone remote / Local Connect pairing** now exposes an
explicit **Open Connect** and **Stop Connect** in the verified protected
package. The ordinary framework-dependent installer remains unchanged and
shows unavailability rather than searching for/downloading/launching arbitrary
programs. A paired phone still has only the previously implemented normal
connectivity/session-status/disconnect scope: no system control, real file
transfer, desktop/input/audio, arbitrary command or expanded network capability.

## Owner experience
1. Open the Settings panel and click Open Connect. No startup listener,
   discovery, credential prompt, certificate lookup or filesystem scan occurs
   before this action. The verified fixed package is checked on demand.
2. The exact normal self-contained Windows Connect app opens its existing
   interactive `--owner-setup` in a fresh console. No selected IP/path/pin is
   supplied by Studio. Connect's existing V46 guided form starts blank; the
   owner must independently choose Loopback or intended qualified private adapter
   and provide independently pre-enrolled certificate/CA pins. No change to
   the CA/leaf, certificate store, firewall, network or iPhone trust. LAN still
   requires separate exact `BIND <selected IPv4>` and existing lease.
3. Only after the existing explicit setup succeeds does its existing owner
   panel show the HTTPS-origin-only QR. No invite/session secret in URL/QR.
   Independently verify TLS trust; never bypass warnings. Create the separate
   one-use invitation and approve the matching request locally. No auto approval.
4. The Studio-launched Connect belongs to that Studio session; it may keep
   running while the window is minimized or another Settings page is open.
   Studio actual closing, observed lock/suspend, Gaming, lost session
   notifications or explicit Stop ends the exact owned job (connections revoke
   on process exit). No automatic reopening after unlock/resume or reset. An
   uncertain exit blocks relaunch; no other processes are terminated. This
   deliberately does not promise remote control with Studio closed.

The existing standalone CLI and owner panel remain unchanged. No new trusted
certificate provisioning or real phone acceptance is implied by packaging.

## Package and identity
- Only the existing same-job protected private runtime installer builds the
  included **normal** non-bundled self-contained win-x64 Connect once, then
  copies its exact immutable bytes into the fixed `connect/` subtree of both
  first/final app-local payloads. Hosted monitor/preview flags are forced off;
  existing synthetic lab restrictions remain. The QR dependency/license is
  included. The ordinary installer and stable user profile paths do not change.
- Reuse the existing `nexora-app-local.sha256` outer manifest and embedded
  `NexoraPortableRuntimeSha256`. The specific package marker is opt-in only
  for the app-local Windows x64 closure. No separate user-configurable path,
  digest, executable, command-line argument, environment or alternative
  launcher. Existing manifest limits (1024 leaves, 128 dirs, 64 MiB each,
  384 MiB total) are unchanged; build fails closed if combined closure exceeds
  them. Both normal Connect and production native Host/FFI retain exact source tree.
- The managed launch verifier accepts only the authenticated canonical outer
  manifest, pins the fixed local NTFS path and all Connect directories, checks
  exact file set and each SHA256 through the same live read handle, rejects
  reparse/hardlink/offline/unrepresented/missing/changed bytes. Read sharing
  permits other reads but denies file writes and rename/deletion. Exact subtree
  and same-handle identity are rechecked immediately before creation and before
  resuming. Old Connect bytes substituted into the current anchored closure
  fail; replacing the entire trusted Studio+manifest+slot is outside this
  package-consistency boundary. Directory handles stop replacement, not new
  insertion; this is not a same-user sandbox, publisher signature, or atomic
  anti-tamper CAS. No version/publisher authentication claim. Protected
  per-user slots remain subject to normal Windows access control.
- Windows x64 CreateProcessW uses a fixed absolute application path, one fixed
  `--owner-setup`, current directory exactly pinned Connect, fresh visible
  console, no inherited handles, only the Windows/System32-derived
  SystemRoot/WINDIR/PATH env and, in hosted runs, exact inert reject markers.
  No inherited DOTNET/ASPNETCORE/COMPLUS/provider/user secrets; no shell, arbitrary
  environment or user-defined command. Win10+ documented
  PROC_THREAD_ATTRIBUTE_JOB_LIST requests the job at process creation; then
  verifies membership and exact image via the original process handle before
  resuming. No breakaway/fallback. One active process maximum,
  JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE, private job handle. Creation-time
  association avoids deliberately starting a suspended unassigned child; no
  undocumented kernel transaction claim if parent is interrupted inside
  CreateProcessW. If association/identity/resume fails, only the exact created
  suspended child is stopped. Keep package pins while the live job is owned;
  release only when the exact original process signals with an observed exit.
  A failed wait or unconfirmed exit retains ownership and prevents retry; on
  actual process shutdown Windows closes handles, but cleanup must not be
  described as verified without receipt.
- Existing protected installer WMI refusal checks now also include
  Nexora.Connect.exe under the known package root; no PID/name kill. It refuses
  install/update/uninstall while an exact owned Connect is running, preserving
  source/user profile. A private installed migration run verifies Connect SHA,
  no startup and, on hosted only, actual normal owner-setup refusal (code 3).
  Normal installer behavior is unchanged. Current public repository runs
  source-only app-local qualification; no private installer upload, release,
  installation or real hardware acceptance claim.

## Validation and cost
- Managed Foundation grouped parser/actual Windows same-handle tests include
  exact manifest, wrong anchor, unsafe names/duplicate/CRLF/missing, tampered
  executable, extra/late inserted file, file-write and rename lock, native
  hardlink and optional reparse denial. Actual Windows branch must emit the
  native marker; Linux is parser-only.
- Separate direct-push hosted workflow builds both ordinary unanchored Studio
  (no executable launch) and the actual normal self-contained package using
  the same staging helper, original manifest generator and normal production
  Host/FFI. No installer or public binary artifact. Exact synthetic WPF
  controls test no autostart, repeated open denied, cancel/lock/sleep while
  preparing, no automatic retry, final authorization revoked in an actual
  suspended private job with exact exit verified, and two explicit launches of
  the actual verified normal Connect returning its existing hosted refusal 3
  **after successful resume**, even with an inert nonexistent parent-only DOTNET_STARTUP_HOOKS
  challenge, before form/identity/listener. This refusal is
  a real normal entrypoint proof, not successful hosted owner setup or pairing.
  Existing V46 independent owned form remains separate. Only synthetic WPF
  screenshot and proof (no active credentials) retained. No actual active
  normal owner session, certificate, LAN, iPhone, phone pairing, physical
  client/installation or remote commands are tested here.
- The self-contained subtree adds runtime payload and file pins; no first-run
  external installation. Package integrity hashing is on-demand (not startup
  from Studio), metadata rechecks are bounded, one wait while an explicitly
  launched child is live, no polling or background service. Native tray's
  existing whole-app-local verification also covers the new closure and can
  cost more; physical HDD timing/handle overhead and real owner UX remain
  separate measurement/acceptance.

Official Win32 references: Microsoft [UpdateProcThreadAttribute](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute),
[CreateProcessW](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-createprocessw),
[Job objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects),
[JOBOBJECT_BASIC_LIMIT_INFORMATION](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-jobobject_basic_limit_information).

V61 candidate adds an independently anchored optional normal read-only CPU/RAM capability; normal guided setup and protected owned process/trust constraints stay the same, and the optional monitor additionally requires the exact retained live Studio creator and one-member job. Direct guided owner remains status-only. See [normal shared monitor](connect-normal-shared-monitor.md). Hosted anchor-only proof and separately marked synthetic grant proof must not be conflated with real owner/LAN/phone use.
