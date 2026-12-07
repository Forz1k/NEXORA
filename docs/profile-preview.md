# Profile and Smart Mode preview

Portable profiles contain a version, display name, theme, accent and reduce-motion flag only. JSON is capped at 4 KiB; unknown members, duplicate members, invalid colors and unsupported schema are rejected. Parsing/export and applying to an in-memory copy are separate from file selection and settings writes.

The rule evaluator receives explicit synthetic facts: fullscreen state, battery state and local time. No titles, processes, applications or notifications are inspected. Unknown facts cannot trigger rules. A higher numeric priority wins; ties use ordinal preset-ID order. Midnight windows are supported, with their end excluded. Invalid rules fail the whole evaluation.

This is core groundwork. There is no background switching, UI import, Windows configuration, RGB write, or real transaction/rollback in this candidate.
