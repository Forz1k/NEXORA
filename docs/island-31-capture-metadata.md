# Dynamic Island: opt-in capture-session metadata (optional media build)

The standard host remains unchanged. In the media-enabled candidate, open the
Island menu → «Индикатор сессий микрофона…». Only the panel opens. Its enable
button opens a default-No disclosure. Yes grants one local, volatile lease, up
to 600 seconds. Stop, hiding/suppression, pass-through, session disconnect/lock,
suspend or destruction revoke it. No automatic re-enable, preferences or name
history. Opening the panel alone does not create the provider.

**Observation, not a recording indicator.** The worker asks Windows for active
capture-endpoint audio-session *metadata*. It reads only the standard read-only
endpoint form-factor property: microphone, handset and headset on eCapture
qualify; line-in/digital display/SPDIF do not. Unknown or missing classifications
remain unqualified, rather than implying no microphone activity. This is a
driver-reported form factor, not proof that hardware is a physical microphone. It never opens an audio client or
capture stream, calculates levels, records audio or enables a device. It cannot
assert that anyone is speaking or sending audio. It does not examine tabs,
window titles, process memory or audio content. It never enumerates a global
process list. A full process path is retrieved only for an already-attributed
capture session, then discarded after taking a validated basename. It is not
logged, persisted or returned to the UI.

**Boundaries and identity.** One MTA worker at a time; one coalescing wake slot,
a bounded maximum of 8 endpoints and 64 session visits per sweep, no
unbounded callback queue. A session creation/change wakes reconciliation;
endpoint topology also refreshes at most every two seconds absent events.
Only an exact single-process S_OK, a still-active session, matching repeated PID,
a non-signalled limited-rights process handle and a creation time consistent
with the current session-instance binding allow a basename. Positive
AUDCLNT_S_NO_SINGLE_PROCESS, uninspectable or changing identity becomes
«Источник не установлен». A basename is **not** a trusted publisher.
No extraction of icons via unknown binaries or shell extensions. A generic
shield distinguishes the live source from branded synthetic examples. Verified
per-app icon artwork would require a separate trusted identity-to-asset map.

The panel distinguishes disabled, unavailable/updating, no active sessions in
the **observable** list, and positively observed activity (possibly incomplete).
Two process-name groups appear at a time; «Следующие» cycles through the rest.
No inference about background capture when a provider fails or returns a partial
list. In compact mode, an authorized but unavailable observer gets a neutral
«Нет данных» indicator rather than an orange active light. Display counts are
distinct basename groups (plus a possible unattributed group), not counts of
sessions or distinct processes with identical basenames. A confirmed observation on another endpoint survives a partial failure.
The right capsule keeps an independent timer hit area when both fit. Clipboard
feedback and media are independent; private frames are not put into motion caches.
Live capture-session views are not exported via the Island’s offscreen print
handler. Only test-compiled synthetic references can take that path. This does
not claim control over screen capture by the OS or other software.

**Freshness and limits.** Each callback invalidates the previous generation;
data older than four seconds is not displayed. Windows exposes sessions rather
than a complete OS privacy ledger. In particular a newly created session may
be absent from an enumerator snapshot. A synchronous hung provider call cannot
be forcibly cancelled, but expiration/revocation invalidates the view without
waiting for it; while that worker is wedged it holds the sole slot, so no
replacement loop is spawned. Releasing COM subscriptions may outlive the lease.

Source semantics: [Endpoint form factor](https://learn.microsoft.com/en-us/windows/win32/coreaudio/pkey-audioendpoint-formfactor), [GetProcessId](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessioncontrol2-getprocessid),
[GetSessionEnumerator](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessionmanager2-getsessionenumerator),
[RegisterSessionNotification](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessionmanager2-registersessionnotification).

The scoped Windows workflow tests state classification, stale generations, PID
reuse, and the production deadline algorithm with a short synthetic lease. An
explicit hosted fixture paints synthetic metadata into the actual Island HWND
and injects the lock message only into that HWND. It does not operate the
owner's desktop, enumerate real mic sessions, open third-party programs or
prove a physical ten-minute run or live Windows 10 app attribution. Those are
separate acceptance checks, requiring explicit owner approval.
