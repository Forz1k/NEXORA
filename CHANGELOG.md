# Changelog

## Unreleased — Customizer 0.4.0
- Added an opt-in standalone dock that stays within the current monitor work area. No Explorer changes or taskbar replacement.
- Added local search for Explorer, Notepad, Paint and Calculator. Entries are fixed Windows executables; absent apps are disabled. No arbitrary commands, elevated launch, file association changes or web requests.
- Added local ordering for the four launcher buttons, including reset and preservation of unknown preference formats.
- Added a temporary pointer-trail preview backed by the documented Windows API, with guarded automatic recovery. Windows profile settings are not persisted; the snapshot is written before applying. Experimental Explorer, Start menu and taskbar effects remain unavailable.
- The Dock hides after a display fit failure, retries the selected display for a bounded period, and closes if it stays unavailable. It never seeks a different monitor.
- Added shortcuts to the Windows Settings pages for the taskbar, Start, colors, desktop background and mouse pointer. They do not apply settings or expose experimental shell changes.
- Added shell-independent second-display QA and installed WPF search/click smoke. Hosted Windows CI additionally checks a genuine Notepad window from the start route; physical client launch and display detach remain separate gates.
- This candidate is an independent branch from Foundation; it does not bundle unfinished wallpaper and widget branches.

## Unreleased — Foundation 0.1.0
- Prioritize Windows 10 22H2 x64 (19045); verify a clean client in addition to Windows Server CI. Add an unattended, hash-checked client smoke and baseline measurement script.
- Added Windows desktop shell and live display topology, with overview, appearance and diagnostics sections.
- Added system/light/dark appearance, accent selection, reduced motion and high-contrast fallback.
- Added close-to-tray, explicit exit, opt-in per-user autostart, local logging and safe launch.
- Added validated versioned preferences, atomic write and a last-known-good backup.
- Prepared an Inno Setup per-user package and private Windows CI with build, test, install, launch and uninstall gates.
- Nothing has been tagged, merged or released. Native Windows acceptance remains required.

### Dock search and keyboard navigation
The launcher retries a missed query using the alternate Russian/English keyboard layout. Literal matches retain priority and saved order. Left/Right moves between available results, Home/End selects the first/last; Enter retains its existing launch behavior. Installed WPF checks cover the alternate layout and routed navigation keys. Physical keyboard and screen-reader acceptance on Windows 10 remain separate.
