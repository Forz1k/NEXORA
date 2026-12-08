# Changelog

## Unreleased — Wallpaper 0.2.0 candidate
- GIF preview discards an unfinished load when leaving the Wallpaper page or hiding the window. Returning to the page cannot show frames or errors from that selection; running decode cooperatively checks for cancellation between frames.
- GIF preview copies decoded frames directly into WPF instead of encoding and decoding a temporary PNG in memory for every frame. Existing GIF limits and foreground policy are unchanged.
- Added a local still-PNG library and preview with format, dimension and storage limits. Import makes a separate copy; duplicates are reused and removing a copy leaves the original intact.
- Added read-only screen discovery for per-display and multi-screen span preview, with fit/fill and screen outlines. No desktop settings are written.
- Added an opt-in experimental static wallpaper apply/restore path for one local display. It records an independent rollback image before requesting the change, refuses unsupported Windows backgrounds, and will not replace an externally changed background during recovery.
- Added local GIF preview with explicit play/pause, bounded decoded frame memory and a delay floor under 30 FPS. Hiding or leaving the page clears the preview. GIF is not installed as wallpaper.
- Added an experimental local MP4 preview entry point for bounded, self-contained silent H.264. Container and offsets are checked before the Windows decoder opens a private temporary copy. Native decoder acceptance is still required.
- Preview playback pauses on focus loss or another fullscreen window; a saved local clock window can constrain explicit play, including overnight ranges. It never autoplays.
- Added saved per-display drafts keyed by Windows device identity. A draft never applies wallpaper and protects its image copies until unassigned.
- Opt-in multi-display plan application takes every required rollback snapshot before its first write. It requires a static planned image for each connected display, and restores each still-eligible display without overwriting external changes. Native multi-display verification is still required.
- Static wallpaper recovery checks the SHA-256 of the current file at the applied path before a normal restore. Older snapshots without this hash can still be recovered explicitly.
- Added a standalone disposable Windows 10 VM probe for an existing desktop layer, using only two synthetic GIF frames. It does not enable moving wallpaper in the application.
- Video wallpaper, span application, scheduled wallpaper application, HTML and background playback remain out of scope for this draft.

## Unreleased — Foundation 0.1.0
- Prioritize Windows 10 22H2 x64 (19045); verify a clean client in addition to Windows Server CI. Add an unattended, hash-checked client smoke and baseline measurement script.
- Added Windows desktop shell and live display topology, with overview, appearance and diagnostics sections.
- Added system/light/dark appearance, accent selection, reduced motion and high-contrast fallback.
- Added close-to-tray, explicit exit, opt-in per-user autostart, local logging and safe launch.
- Added validated versioned preferences, atomic write and a last-known-good backup.
- Prepared an Inno Setup per-user package and private Windows CI with build, test, install, launch and uninstall gates.
- Nothing has been tagged, merged or released. Native Windows acceptance remains required.

### GIF preview frame rate
The GIF preview offers session limits of 15, 30 (default) and 60 FPS. Frames follow elapsed playback time across pauses and late timer ticks. The cap applies to preview scheduling. Actual client frame rates, GPU decoding and desktop playback require separate measurements.

### Windows 10 wallpaper library
Multi-select PNG import validates and decodes each selected file independently. A rejected file does not prevent later selections from being imported. Duplicate selections reuse the existing copy. Installed smoke exercises a mixed selection. Windows 10 22H2 x64 (19045) remains the primary client acceptance target; Windows 11 is secondary.
