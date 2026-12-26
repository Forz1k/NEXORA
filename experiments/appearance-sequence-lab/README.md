# Appearance Sequence Lab — isolated P4 prototype

An executable editor/runner for **typed, reversible NEXORA appearance sequences**. It is not a second assistant, desktop macro engine, timed scheduler, automatic trigger, or production feature. This experiment uses only a fresh owned temporary profile seeded with synthetic nonempty appearance settings. It cannot target the actual NEXORA profile or any caller-supplied path. Existing WPF, `ModeProfile`, `ModePresetCatalog`, `ModeRulePreview`, `ModeProfileTransaction` and `SettingsStore` remain unchanged.

## Use the local terminal

```sh
dotnet run --project experiments/appearance-sequence-lab -- --capabilities
dotnet run --project experiments/appearance-sequence-lab -- --create
dotnet run --project experiments/appearance-sequence-lab -- --import
```

A private interactive terminal is mandatory for creation/import/consent. Redirected streams, extra args and arbitrary paths are rejected. The default screen just lists capabilities, with no profile creation. `--create` accepts a sequence name and up to eight ordered operations. Enter a line from the allowed list; `list` reviews the draft; `remove-last` edits it; `done` previews; `cancel` discards it. Three-minute whole interactive session limit and bounded input/attempts; Esc or Ctrl+C cancels. No operations execute while editing.

| Kind | Exact values | Effect on hypothetical appearance preview |
| --- | --- | --- |
| `preset` | `games`, `work`, `stream`, `night`, `music` | Calls existing `ModePresetCatalog.Find` and `ModeProfile.PreviewOn`; sets all three appearance fields |
| `theme` | `Dark`, `Light`, `System` | Change only NEXORA theme |
| `accent` | `#RRGGBB` | Change only NEXORA accent (normalized uppercase hex) |
| `motion` | `reduce`, `normal` | Change only NEXORA reduced motion |

A named sequence is V1 JSON, max 4096 UTF-8 bytes, explicit case-sensitive properties, bounded depth, no duplicate/unknown fields or numeric/unknown operation types. A name is 1–48 chars, trimmed, no control, format or invalid surrogate characters. Example one-line document for `--import`:

```json
{"schema":1,"name":"Evening","steps":[{"kind":"preset","value":"games"},{"kind":"accent","value":"#112233"},{"kind":"motion","value":"normal"}]}
```

`--import` takes pasted JSON, **not** an arbitrary file path. After a valid document/edited sequence, a new randomly named OS temp fixture is created and its `ISOLATED_PROFILE` printed. Exported `sequence.json` in that directory is the actual validated declarative document; paste it in a future isolated run. Named sequence editing and import never read existing user profiles, scripts, executable arguments, files, apps, browser or network. Windows UNC/non-local roots and linked temp directories are refused. The existing profile settings store is used on the freshly created fixture only.

## Preview / one-shot consent / rollback

The preview displays before, every ordered hypothetical result, and final appearance. Steps are composed in memory; each earlier setting may be intentionally superseded by a later operation. Only the exact final result is eligible for a **single** `ModeProfileTransaction.Apply` using `SettingsStore.SaveIfUnchanged`. It never performs intermediate on-disk stages, timers, side effects or live appearance changes. A no-op is reported `Unchanged`, not rewritten. User explicitly presses Y + Enter after this preview (60 seconds monotonic from preview, finite waiting; decline/expiry/cancellation never applies). A pasted JSON field such as `approved` is invalid, and a forged/cross-session preview is not authority. All state is in-process; no serialized approval; same-process code and private terminal remain trusted.

Before applying, it reads the fixture's current **loaded** preferences and compares the before-state. It refuses missing, corrupt, future or backup-recovered profiles, and a changed value returns `Conflict`. On successful commit, the actual existing undo snapshot is retained in memory and the UI explicitly offers one `ModeProfileTransaction.Undo`. Before undo it checks the applied state again. A newer observed modification returns `Conflict`, preserves current bytes and consumes the undo opportunity (no automatic retry, no merge/overwrite). A cancelled undo intentionally keeps the committed fixture. Cancellation checked before synchronous commit/undo boundary; a save already started is reported by its actual result, not retroactively called cancelled. A Windows client/profile is never opened, no system settings are touched.

`history.json` is written once into the fresh fixture, contains bounded status/time entries only, never raw input, path or credentials; fixed `CreateNew` filenames refuse overwrite; failure is explicit (`HISTORY_UNAVAILABLE`, exit 4). Existing `SettingsStore` still writes normal fixture `settings.json.bak` upon a save. This is a local session record, not a tamperproof security log, cross-process transaction journal, crash recovery or persistent undo across process restart. The fixture intentionally remains for inspection, not hidden persistent execution. No startup or background job exists.

**Important boundary:** existing `SettingsStore.SaveIfUnchanged` compares semantic settings and rechecks before write; still not a kernel-level compare-and-swap/file identity generation fence against simultaneous arbitrary same-user writers or an ABA edit back to identical values. The test-owned directory is newly created, no production path, no cross-process app concurrency guarantee. Unit and CLI evidence show newer values observed before apply/undo are preserved. Future installed automation must separately solve shared-writer fencing, journal/restart semantics, product UI and new operation-specific consent. Do not expose this trusted session to a remote caller or LLM and do not claim a general automation engine.

Exit: 0 capabilities, saved or unchanged (including expressly declined undo); 2 malformed/unknown/redirected, 3 declined/cancelled/expired apply, 4 blocked/unavailable/conflict or missing history. Test profile creation/export itself is part of the explicit lab mode and does not change Windows settings.

## Reproduction

```sh
dotnet build experiments/appearance-sequence-lab/tests -c Release -m:1 -nr:false
dotnet run --no-build --project experiments/appearance-sequence-lab/tests -c Release
python experiments/appearance-sequence-lab/tests/entrypoint.py experiments/appearance-sequence-lab/bin/Release/net10.0/Nexora.AppearanceSequenceLab
```

The CLI fixture runs in Linux pseudoterminals, changes only its own synthetic temporary profiles, includes a full real 60-second consent timeout, and verifies actual on-disk settings and history. No physical Windows/user PC, personal data, model, process launch (except our own test CLI), shell, game, network, or external provider is used. Linux-only test execution here; Windows running and integrated GUI are not claimed. New experiment uses existing .NET 10/Core only, no additional package/model dependency.
