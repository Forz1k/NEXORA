# Independent desktop GIF wallpaper (P5)

The current Studio already imports/decodes GIF and can place a GIF while
Studio is open. This milestone adds an **independent GIF wallpaper in the
existing Host-owned desktop worker**, alongside the established MP4 route.
It does not replace the renderer, create a second host/service, install a codec,
execute imported web/scene projects, or change global Windows wallpaper.

## User flow and version compatibility
1. Explicitly import a local, bounded GIF into the existing Studio library.
   The existing preflight and GDI+/WIC native decoder still validate/preview
   it. Under Wallpapers choose the imported GIF, exact target monitor, fit,
   existing quality / GIF FPS and speed options.
2. In the existing **Desktop without Studio** section select **Save MP4/GIF
   for background mode**. This option requires the same packaged Native Host
   gate and actual supported desktop context as MP4. The ordinary unanchored
   Studio cannot save/start it through this control. Nothing applies merely
   by importing or selecting. The existing native tray **Start desktop** or
   **Reload desktop settings** activates the configured worker, not a second
   renderer. Select **Disable background wallpaper** then reload/stop to clear.
3. Exactly one selected media item and one bound display in the independent
   worker; actual Windows 10 19045 interactive default desktop and exact
   verified lower shell child placement required, unchanged. No implicit
   monitor re-selection or shell creation/restart. Studio can close.
4. Existing `desktop-worker-wallpaper-v19.json` schema 1 / MP4 reads and
   saves unchanged (default SourceKind omitted, legacy VideoHash content SHA
   member retained). A GIF saves schema 2 with explicit SourceKind=1 and
   Accelerated=false. New reader never reinterprets schema1 as GIF or schema2
   as MP4, rejects unknown kind/future/duplicate/malformed fields; reads do not
   silently rewrite older selection. Old workers fail closed on schema2 rather
   than opening the wrong media. Selecting MP4 again restores compatible
   schema1; disabling persists compatible schema1 null.

## Exact content and decoder boundary
- Fixed managed `gif-library-v1` import name and one unique uppercase content
  SHA, no arbitrary path/URL, no read of other files. At most 48 directory
  entries, missing/duplicate/changed source refused. Fixed local NTFS exact
  directory handles through the same shared package pin primitive; same
  source FileStream checks final path, plain object and single hardlink identity,
  read sharing denies writes/rename/deletion, actual SHA256 of bounded bytes.
  Source bytes remain immutable in the owned session, not reopened by name
  during playback/resume; file/directory pins remain until actual retirement.
  These are source consistency guards, not an adversarial same-user sandbox.
- Reuse the existing strict GIF preflight (8 MiB encoded, 120 frames, canvas
  <=1920 and <=2,073,600 pixels, aggregate decoded canvas <=24,000,000 pixels,
  bounded block inventory), exact GDI+ frame decoder and independent opaque
  WIC fallback. The shared decoder's preview behavior unchanged (existing
  preview raster size). Independent wallpaper uses actual native source
  canvas, no fake upscale/detail; reject original canvas beyond chosen
  quality geometry. The same decoded frozen 32-bit images have logical
  aggregate bound 96,000,000 bytes. This is not peak CLR/native/WPF process
  RAM: GDI+/WIC can temporarily retain additional native/internal frames
  and WPF may retain presentation caches. Existing bounded parser/decoder
  shapes govern accepted inputs; unsupported or failed decoder is refused,
  not silently replaced by static wallpaper or another image.
- CPU bitmap presentation, no GPU acceleration claim. Existing quality
  profile's GIF FPS cap intersected with user-selected 15/30/60, variable
  source delays, monotonic active wall time, source speed .5–2 with wall-clock
  FPS cap. A delayed dispatcher skips obsolete frames rather than queuing
  bursts; repeated single-frame GIF stays still with no frame timer.
  Source delay clamp and loop policy remain existing behavior (continuous
  wallpaper loop). Committed frame counter counts actual mounted bitmap
  updates, not hardware presentation or game FPS.

## Hold, recovery and retirement
The independent GIF shares the exact Worker session, placement, target token,
native control channel, game/manual/session/covered holds and topology recovery.
Before a hold, hide only its owned child; stop its dynamic frame timer and
active-time clock, clear Image.Source and release owned frozen-frame references.
Retain only bounded verified compressed source bytes (max 8 MiB) and the input
handles. Any in-flight native decoder is requested to cancel; a release receipt
requires the serial decoder tail to actually drain. Native codec calls are not
promised interruptible. The existing 1-second safety observation remains for
topology/coverage changes, but there is no active GIF frame polling, decode
retry, frame timer or reloading while held.

The last effective hold release schedules one fresh serialized decode from the
exact immutable source, never overlapping a previous generation. Repeated
hold/release cancels obsolete generation and disallows stale frame commit.
A fresh frozen frame is assigned while the HWND is still hidden; then recheck
effective holds, default desktop, exact target token and owned layer geometry
before showing. Hidden initial configuration may acknowledge configuration, not
decoded or displayed content; no attached GIF receipt before first verified
show. If decoder fails or fails to deliver a fresh frame within the existing
responsive bounded observation window (15 seconds on the 1s safety watcher),
hide/dispose and clear recovery request; explicit reload required. No forced
static fallback, no endless retry. Bounded stop waits for startup continuation
and serialized decoder tail; timeout is failed stop, not resource-release
proof. The native Host's existing process lifecycle stays unchanged.

MP4 Media Foundation/D3D and its decoder resume watchdog unchanged; original
physical V19/V20 synthetic-secondary capture/evidence additionally requires
explicit MP4 source kind and exact original fixture SHA. GIF cannot enter
that old physical evidence path, and no new capture permission for real media
is introduced.

The existing protected private app-local package and the same Nexora.exe
worker are used; no installer path change, new dependency or public binary.
The ordinary unanchored installer retains the previous restricted mode.

## QA boundary
- Foundation groups verify schema1 exact compatible save, schema2, unknown
  kind/schema, unique hashed library mapping, actual source bytes/delay/quality,
  cancellation, tamper/duplicate, native held-file rename/write denial and
  NTFS hardlink/reparse (where actual symlink creation permitted), plus monotonic
  speed/frame deadline/FPS/long-time checks.
- Exact hosted Windows actual Studio gallery import and preview; the
  unanchored desktop guard remains disabled, attempted direct click cannot
  persist selection. The same UI selection mapper forms typed schema2;
  no real screen selected or protected physical apply invoked. Verify actual
  shared Windows decoder and same renderer on a dedicated disabled child of
  the test's own WPF window, never Explorer. Real frames/pixel colors and
  synthetic WPF visual, actual transparent delta/disposal background/restore
  previous comparison, effective overlapping lock/Gaming/sleep holds,
  hidden/no-frames/timer/drain, fresh resumed decoder and one concurrent
  generation across rapid cancel/release during an actual large native
  decode/continuation, exact handle cleanup and source preservation.
  Only own synthetic frames and JSON proof may be retained by the focused
  workflow; no binary, user files, desktop capture or public installed package.
- Real owner Win10 Explorer child placement, actual native tray with closed
  Studio, physical monitor DPI/coverage/session notifications, active Gaming
  resource/performance, display topology, whole worker crash/recovery and
  physical 15-minute acceptance remain separate NOT_RUN. Hosted renderer
  success must not be relabeled physical desktop PASS or exact peak RAM.
