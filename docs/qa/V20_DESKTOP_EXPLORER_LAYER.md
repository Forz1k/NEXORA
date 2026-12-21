# V20 Explorer layer and wallpaper QA

## What changed

The V19 physical receipt reported one icon root, no lower WorkerW and zero decoder work. The accepted MP4 was not the observed failure: the desktop worker stopped before opening it. V20 classifies the layer rejection, recognizes both classic Windows 10 19045 icon-root forms, and exposes the older one-shot Studio preparation safely to the isolated physical bundle. A prepared layer alone does not qualify as playing video.

| Strategy | Behavior |
|---|---|
| Classic Progman icon root, then an Explorer-owned lower WorkerW | Read-only discovery; attach only one validated NEXORA child on the selected monitor |
| Classic WorkerW icon root, then another Explorer-owned lower WorkerW | Read-only discovery; same validation, independent receipts |
| Classic Progman icon root with no lower WorkerW | One explicit, separately approved Explorer request; never run through Studio startup, a Worker start/reload, or unattended CI |
| Windows 11 raised desktop, unknown build, unknown shell, ambiguous, occupied, remote or unsupported state | Report and refuse; do not make a top-level overlay or hide/move other windows |

The resolver requires the child hierarchy, consistent Explorer ownership, Z order, a unique compatible candidate, valid monitor geometry and an empty or exclusively NEXORA-owned layer. It does not choose a fallback after a foreign, occupied or unsafe plausible candidate. The selected display is rechecked while opening and before showing a new frame. Playback uses the existing SilentVideo/Media Foundation path; the WPF render surface is not a hardware-decode probe. On a hold it hides the NEXORA child and detaches the image; `paused_resources_released` means the old decoder task completed and the child has no image, not that GPU or process memory returned to a particular value.

The production button remains a confirmation dialog with No selected by default. The operator path uses the same fixed classic request with a 1-second send deadline and stable post-observations. It checks the current input desktop, verified stock Explorer process generation, foreground window, selected monitor and competing requests. The shell may restructure desktop layers; a timeout or nonzero Win32 error is not proof that no change occurred. NEXORA does not restart Explorer, send a compensating private message, touch the registry/system files, alter wallpaper settings or overwrite an independent background change. Stop removes only its own child.

## Source boundaries

- [Microsoft GetShellWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getshellwindow), [FindWindowExW](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-findwindowexw), [GetWindowThreadProcessId](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getwindowthreadprocessid) and [GetWindowRect](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getwindowrect) describe the public observation APIs, not a desktop wallpaper render contract. GetWindowRect is DPI-virtualized; physical mixed-DPI support remains an independent test.
- [Microsoft SendMessageTimeoutW](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendmessagetimeoutw) documents how to bound delivery and interpret failures. It does not document the Explorer-specific message. [Microsoft IDesktopWallpaper](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nn-shobjidl_core-idesktopwallpaper) manages background images and monitor assignments; it is not a published video/HWND attachment API.
- [Lively pinned source](https://github.com/lively-community/lively/blob/d27589c821ed48248f2b9ff95e236400c20540a3/src/Lively/Lively/Core/WinDesktopCore.cs) distinguishes the classic top-level sibling from a raised desktop with layered DefView and a nested WorkerW; [developer explanation](https://github.com/lively-community/lively/discussions/3004) provides compatibility context. This is observation of upstream shell behavior, not a Windows compatibility guarantee. The upstream project is [GPLv3](https://github.com/lively-community/lively/blob/d27589c821ed48248f2b9ff95e236400c20540a3/LICENSE). No Lively code, assets, binary or dependency was incorporated. The classic request was already present in the accepted NEXORA V19 source.

## Isolated reproducible gate

Use the verified V20 app-local package staged in the existing isolated Desktop QA profile. Do not mix with installed Studio, V19 binaries, or personal media. Keep the primary monitor untouched. Record in order:

1. `Nexora.exe --qa-v20-wallpaper-layer` creates `profile/v20-wallpaper-layer-readonly.json` exactly once per run root. Exit 0 means the receipt was written, not that a layer exists. Unbound package/extra arguments/existing file: exit 2. `before.status` gives reason; `before.strategy` and `before.provenBelowIcons` describe the placement hypothesis.
2. Stage the fixed 1280×720, 30 fps, 8 s, silent MP4 with SHA-256 `9ff82c912b22f7c610061ed32c5fa0de33e993eb30da6654a8fd13675348148f` through the existing `--qa-v19-prepare-wallpaper-secondary` route. This imports and verifies generated content; it is not a shell request.
3. For the specific missing classic Progman layer only, after consent to the session-wide Explorer effect and before starting any QA Desktop workers, run `Nexora.exe --qa-v20-prepare-wallpaper-layer --confirm-explorer-layer-secondary`. Do not add it to default stages. It checks the exact synthetic import and readable fixed original background assignments for both screens. Only per-screen geometry and verdicts are serialized; not the personal assignments, files, titles, identities or pixels. The one-shot receipt is `profile/v20-wallpaper-layer-prepare.json`. Exit 0 = ready (existing or stable after request), 3 = refused/blocked. `requestSent` records an attempted delivery, not proof Explorer completed it. If the original backdrop comparison cannot be verified, stop: do not retry or auto-restore.
4. Only on a proven lower layer, start the common Desktop Worker using the actual verified Native Tray from QA Studio. Close Studio, verify the same single Worker and five widgets under coordinated idle/game/normal states, and recreate Studio from the Tray. Keep the existing desktop surface and media stop checks. Observe at least two full 8-second cycles before pausing; confirm counters, successful player-to-surface commits, verified child rectangle, continued visible frame changes and pause/stop/resume behavior separately. Windows/DWM placement and actual human-visible compositor output are not the same metric. A supported frame capture is limited to the renderer-owned synthetic image and needs the existing capture marker; black or unsupported D3DImage readback remains not evidenced. No full-desktop capture fallback.
5. Tear down only known process generations and own child HWNDs. Re-check the original desktop locally without exporting personal content. Never restart Explorer, change DPI or sleep as part of this flow.

Useful negative host checks: wrong/missing preparation flag, extra arguments, missing bound QA copy, missing/occupied/ambiguous layer and read-only without any Explorer mutation. Pure Foundation policy tests cover the latter rejection classifications and the two eligible shapes; the act of enumerating or changing the owner's real shell remains a physical gate.

## Current evidence

- Core policy and Windows-target implementation: IMPLEMENTED; guarded preparation remains experimental, opt-in and 19045-specific.
- Linux Foundation checks and Linux → Windows-target Release cross-build: see separate exact logs. A cross-build is not a Windows VM or physical PASS.
- Actual new WorkerW on Windows 10, mixed DPI, Windows 11, physical decoder mode and integrated wallpaper+widgets+Gaming Boost: NOT_RUN by this workstream. Preserve V19 blocker/result separately.
