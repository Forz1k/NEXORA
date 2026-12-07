# Profile and Smart Mode preview

Portable profiles contain a version, display name, theme, accent and reduce-motion flag only. JSON is capped at 4 KiB; unknown members, duplicate members, invalid colors and unsupported schema are rejected. Parsing/export and applying to an in-memory copy are separate from file selection and settings writes.

The rule evaluator receives explicit synthetic facts: fullscreen state, battery state and local time. No titles, processes, applications or notifications are inspected. Unknown facts cannot trigger rules. A higher numeric priority wins; ties use ordinal preset-ID order. Midnight windows are supported, with their end excluded. Invalid rules fail the whole evaluation.

The WPF Modes page previews five built-in palettes and simulates priorities for fullscreen, battery, and the 22:00–06:00 window. Controls are examples and are not tied to OS signals. The installed smoke changes the scenario inputs and verifies the actual app preferences are unchanged. A manual Apply button persists the selected appearance in NEXORA before changing the UI. Undo for the last application is available only in the same session and only while the UI and observed settings file still match. Protected mode does not permit writes. There is no background switching, UI import, Windows configuration or RGB write.
