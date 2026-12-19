# Product evolution integration

Base aff1a213b23c126970f7c87a0c4777f6be9429f3. Main cf6f688 contained README only.
151 remote branches excluding HEAD, 37 PR heads. PRs 1, 12, 16–18 and 21–37 are ancestors. PRs 2–11, 13–15 and 19–20 are not. Some features were selectively ported (see rc-wallpaper-port.md). No blanket merge or assumption of feature parity. Keep the existing installer, signing, release and physical evidence gates.

## Scope
- IMPLEMENTED: select one local project or a library such as steamapps/workshop/content/431960. Up to 128 direct children, 256 KiB JSON, 48 library directories. Read type, file, title, author and description. Only adjacent silent AVC MP4 meeting the existing probe (64 MiB, 1080p, 30 fps, 60 seconds). Content duplicates retain first metadata. No thumbnails, external references, Steam access, Web execution or PKG decoding. Cancellation between items preserves completed imports. Interrupted staging directories may occupy quota. No automatic pruning of imported media.
- CLIENT QA REQUIRED: Windows 10 build 19045 only, manually select imported clip and start primary-screen playback. Existing visible shell-owned WorkerW behind icons must be empty. No creation request, floating fallback, Explorer modification or desktop wallpaper API. Layer loss stops playback. Start manually after topology changes. In-process WPF decoding, no resource isolation or hardware decoding guarantee. Only use trusted local media in this draft.
- CLIENT QA REQUIRED: active widget host retries every two seconds for 30 seconds after retirement, and on display changes. Hide cancels recovery. A changed layout file blocks reapplication. No restoration from a prior process.
- IMPLEMENTED: Modes / Gaming Boost stops previews, cancels remaining imports, pauses the live clip and retires desktop cards. Return restores owned resources subject to layout and fullscreen checks. No service, process, network or power changes. No persistent recovery journal, game detection or performance claim.
- IMPLEMENTED: read-only System Care analysis of named NEXORA MP4 cache entries older than seven days. Logical bytes only. No deletion, quarantine, broad temp scan or claim of reclaimed space. Existing preview lifecycle cleanup is separate.

## Isolated acceptance on Windows 10 19045
1. Use a disposable standard-user session. Record build, DPI, available monitors and baseline idle CPU, working set, GPU, VRAM and disk. Import a known-good short silent H.264 project, a duplicate, a Web and a Scene project. Verify report, original hashes, repeated library listing and preview.
2. Start the clip, minimize Studio to tray, verify two loops behind icons, icon clicks, Win+D twice and no taskbar overlay. If unavailable, verify an explicit refusal and record the missing layer. Test fullscreen pause/resume, Stop, exit and unchanged Windows background.
3. Apply clock/calendar to different monitors. Disconnect and reconnect, restart Explorer in the disposable session, and verify one instance each. Repeat after Hide and after changing the layout externally. Expect no resurrection. Verify across 100/150% DPI.
4. Toggle Gaming Boost twice, also while fullscreen, hide widgets during pause, and compare owned activity before/during/after. Do not infer game FPS from these counters. Verify no service changes. Repeat cache analysis on synthetic data and verify byte-for-byte preservation.
5. Collect client screenshots, idle and playing resource traces and installer lifecycle evidence before signoff. No public release.

References: [Workshop folders](https://help.wallpaperengine.io/en/steam/backup.html), [Web properties](https://docs.wallpaperengine.io/en/web/customization/properties.html), [Windows cleanup](https://learn.microsoft.com/windows-server/administration/windows-commands/cleanmgr).
