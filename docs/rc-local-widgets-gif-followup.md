# NEXORA 1.0 alternate integration verification

This private review draft layers the 0.3 local checklist and Ethernet/Wi-Fi counters, plus 0.2 GIF direct raster transfer and canceled preview handling, onto the alternative review build from #13. There are no network requests and no changes to system wallpaper, Defender, startup, installation policy, release signing or compatibility requirements.

- Widget sources: `6ec842bcfdf2355302a6d0285696171f07e56f4b`.
- GIF source: `ca3988ecd5869648e6c5144ea4cca46295ea0ebb`.
- Alternate base: `615642266919bda76de1c53e63c52c5edbcfd29e`.
- The designated client candidate remains #12 at `549736acf1c9e17c05400714eae00f2eb0358fca`. Neither #12 nor #13 is modified here.

Hosted verification includes read-only/normal WPF flows, local checklist persistence and dismissal, network counter arithmetic, GIF frame color/alpha and cancellation, and retention of a synthetic checklist across reinstall and removal. Hosted fixtures do not measure actual network traffic, actual decoding speed or physical client behavior. Do not merge or publish this draft.
