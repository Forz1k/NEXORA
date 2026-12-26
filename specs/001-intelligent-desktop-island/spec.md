# Native Island · first vertical slice (not a release)
As an ordinary Windows user I can explicitly open a small, reversible Island without keeping Studio running. I can check the real power source or start/cancel a five-minute timer. Nothing installs, autostarts, listens on a port, reads notifications, captures the desktop or microphone, or calls an AI provider.

## User entry points
1. In a trusted NEXORA package that already has the opt-in Rust runtime running, right-click its tray icon → **Показать NEXORA Island**. Default is off. Studio can close; the session's Rust Host owns the new top-level HWND. Exit that Runtime to close it. Native tray menu commands retain keyboard operability while the overlay is click-through. This does not ship/replace the existing installer.
2. In the private standalone test build run `nexora-host.exe --island-session`. Only this user action opens an Island, in an independent Rust process. It leaves no startup entries or settings; right-click the Island → **Закрыть Island**. Two same-session instances must not coexist. Standalone is not assumed to be attached to a separately running Host.
3. Hover to reveal; click the heading to pin; click the timer row to start/cancel. Right-click for pin, timer, three horizontal anchors, reduced motion and exit. Existing Runtime tray additionally offers moving to the monitor under the pointer and click-through with a reversible tray command. No hidden persistent options or global hotkeys.

## Engineering
- `island_model`: monotonic timer deadline and reversible 180ms ease-out. Repeated state notifications do not restart the curve. A late tick calculates elapsed time instead of counting messages.
- One GDI-backed native HWND on the existing tray UI thread. NOACTIVATE + TOOLWINDOW, MA_NOACTIVATE + SWP_NOACTIVATE, round window region, double buffering, high-contrast palette and per-monitor DPI handling. Session mutex admits a single owner; it grants no authority.
- A strong Rc belongs to the HWND until non-client destruction. The object holds extra refs around reentrant message calls; callers do not borrow mutable state across menus. Hook/callback dispatch is thread-bound. Only exact owned handles are closed. No terminating foreign processes or Explorer modifications.
- Compact idle uses no animation or polling timers. Animation wakes only during transition; the second timer exists only during a visible countdown. Source: GetSystemPowerStatus (unknown NOT converted to zero); elapsed timer is local. No invented playback, audio wave, device, transfer or assistant state.
- Foreground and foreground thread's top-level location changes use out-of-context WinEvents; the monitor-covering foreground window hides the Island without reading title/content or installing a DLL. This conservative heuristic is not proof of game detection. A late notification or unavailable location hook can defer reaction. WM_POWERBROADCAST suspend/resume and manual existing tray Gaming controls are independent of Studio.
- No new Rust or runtime dependencies. 1.100.1 is the checked-in Rust toolchain.
- Liquid Aurora semantic ink/violet/panel and system high-contrast fallback; no borrowed artwork, leaked content, third-party executables or assets.

## Acceptance / non-goals
Real Windows HWND, default off, compact/expanded/control hit, cancel and lifecycle; screenshot is an application print surface only. Physical focus/input, mixed DPI, full-screen games, actual battery callbacks, shell restart and observer-rated movement/60 FPS require a separate approved physical run. GDI timings or width samples are not compositor frametime. Device-wide VRAM is not attributed to this window.

GSMTC transport, volume, Bluetooth/notifications, arbitrary reminders, saved dimensions/drag, comprehensive UI Automation, Bridge, speech, Connect, and the complete 17-state surface are not delivered by this slice. No placeholder buttons or fake media. Future live media adapter should consume Windows.Media.Control session changes, unsubscribe on shutdown, support missing sessions/capabilities and handle playback commands only after local explicit action. Do not copy closed Visual Winda components.
