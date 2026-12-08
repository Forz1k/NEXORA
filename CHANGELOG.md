# Changelog

- Widgets: added a local 1/5/10/25-minute timer with start, pause and reset. The countdown continues while the tab is closed without collecting data. It does not notify outside NEXORA.

- Widgets: show total CPU activity beside RAM using local Windows counters, only while the widget page is visible. Unsupported or incomplete readings are not presented as zero.

- Widgets: fixed English dates appearing in both clock surfaces of the Russian interface on English Windows.

- Widgets: opened the clock in an optional separate, non-topmost WPF window on the current monitor without modifying Explorer or Windows settings. It closes if its monitor disappears.

- Widgets: added a local display-privacy toggle for notes. It clears the editor while hidden, does not save or delete the note, and retains unsaved text for the current session. This is not encryption.

- Widgets: added local standard, outlined, and minimal card styles while honoring Windows high contrast. Note and layout data are untouched.

- Widgets: added two layout templates with session undo. Applying or undoing a template does not alter saved notes or commit unsaved text.

- Widgets: added a local Windows physical-memory card with a five-second refresh only while the widget page is visible. No system data is saved or sent.

## Draft — Widgets 0.3 groundwork
- Widgets: added a collapsed, offline checklist of up to 16 tasks; it clears the visible list on collapse and never writes to the note or layout document. Unavailable in safe/read-only mode.
- Widget builds use version 0.3.0. The sidebar reads the assembly version, and installer verification compares the installed assembly and Windows uninstall entry with the project version.
- Added a Russian offline month calendar with keyboard navigation and a Today command. Installer verification now checks the entire dedicated installation directory, Start menu shortcut and uninstall registration after removal.
- Added bounded local storage for clock and note tiles on a snapped grid. Added a local clock and explicit-save note in the NEXORA dashboard. The desktop editor, providers, and sharing are not enabled.

## Unreleased — Foundation 0.1.0
- Prioritize Windows 10 22H2 x64 (19045); verify a clean client in addition to Windows Server CI. Add an unattended, hash-checked client smoke and baseline measurement script.
- Added Windows desktop shell and live display topology, with overview, appearance and diagnostics sections.
- Added system/light/dark appearance, accent selection, reduced motion and high-contrast fallback.
- Added close-to-tray, explicit exit, opt-in per-user autostart, local logging and safe launch.
- Added validated versioned preferences, atomic write and a last-known-good backup.
- Prepared an Inno Setup per-user package and private Windows CI with build, test, install, launch and uninstall gates.
- Nothing has been tagged, merged or released. Native Windows acceptance remains required.

### Widget Studio layout editor
The clock, note and calendar use a 12-column dashboard grid. Edit handles move or resize with pointer dragging or arrow keys. Valid changes save locally; overlaps and out-of-bounds changes are rejected. Existing notes are retained and editing layout does not commit draft note text. Installed smoke checks WPF grid placement in safe mode. Interactive pointer/keyboard and DPI acceptance on Windows 10 22H2 x64 remains open, as does desktop placement outside the dashboard.
