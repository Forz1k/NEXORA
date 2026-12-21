# V12 Wallpaper Studio: collections into playlist drafts

In Wallpaper Studio, open **Playlists**, choose or create a playlist, and select
a source collection. **Add collection** appends its visible wallpapers in title
order, breaking equal titles by catalogue key. Existing order and per-monitor
settings stay intact; repeated clicks never create duplicates. The playlist
holds 128 entries. The editor reports additions and eligible entries left out
when full. An unsaved draft survives switching between Gallery and Playlists;
explicitly selecting a different saved list or clicking New starts a new draft.
Only Save persists it. The collection button never opens or changes an Explorer
wallpaper layer. Existing controls to start and pause playback are unchanged.

Foundation checks cover hidden or missing choices, control characters, key
deduplication, and capacity. The isolated Windows UI fixture imports two owned
synthetic PNGs, drives the actual collection button twice, switches tabs, and
requires no player, no saved playlist or desktop changes. A real Windows
desktop/video/DXGI workload is a separate acceptance scenario.
