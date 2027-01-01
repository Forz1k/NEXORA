# External cadence, from accepted intervals to an already-open Island

**Scope.** This does not start a game, take its focus or change the framework's visibility/hover policy. In Studio enable the frame display, optionally enable cadence notices, explicitly start the existing 30-second capture of the verified game generation, and independently grant the in-memory permission to send that context to its packaged Island. All switches start off. Clearing either cadence or live display during a sample is effective immediately and cannot rearm that sample. One source, one measurement arbiter, one bounded asynchronous display writer. No product ten-minute collector.

The aggregator receives actual intervals only after the filter accepted the executable generation, swapchain, positive QPC ordering and full interval coverage by same-window foreground observations (at most 250ms apart). This samples focus; it cannot detect every sub-sampling-period switch. A material persistent reduction, recurrent individually long intervals, and recovery after an announced reduction are the only notices sourced here. The underlying detection/baseline is shared with the local measured-window analysis. An advisory does not diagnose hardware, actual displayed frame rate, server latency or a game defect. Neither game names nor PID, window handles, paths, network destinations or arbitrary strings cross the Island channel. The PC page keeps existing host CPU/RAM semantics. Wide layout uses its existing lower strip for measured inter-Present-call interval and the advisory/baseline. Narrow PC page retains its normal layout. No graph of fabricated or duplicate samples.

**Transport.** The same protected package pair and its existing authenticated session handshake, no new endpoint. Every integer is little-endian. Read 8 bytes then exactly 24 bytes for NXG1/v1 or 48 bytes for NXG1/v2. Unknown version, malformed reserved bits, future source times, replay or truncation close and clear. The reader posts at most one outstanding wake; EOF overwrites pending values. The unmodified 32-byte v1 is used for context-only and explicit clear. Legacy v1 FPS is unchanged for already qualified callers.

| offset | v2 field |
|---|---|
|0–7|NXG1, version 2, context present=1, notice kind 0/slow/recovery/hitch, reserved zero|
|8–15|strictly increasing nonzero sequence|
|16–23|original observation in monotonic Windows uptime milliseconds|
|24–31|observed elapsed s, FPS in tenths or 65535, two reserved zero bytes|
|32–39|end of complete measured bin, uptime ms, or 0|
|40–47|original notice source ms or 0|
|48–51|notice baseline and observed ms in tenths, or two 65535 sentinels|
|52–55|mean inter-present milliseconds in hundredths, or 4294967295|

Context lasts **<6s**, a real ≈1s FPS/frametime bin **<2s**, advisory **<4s from original detection** AND **<2s from latest supporting bin or advisory measurement**. Repeating an old value never refreshes its age. Duration may remain visible after lack of fresh FPS. Every slot is dually guarded by monotonic timer and at-render-time source age; dropped source/consent/EOF clears rather than claiming recovery. No inputs or pixel readback are authorized by the snapshot. No screen grab or external print of live private HUD.

**Evidence boundaries.** The ordinary 30s real ETW hosted fixture remains unchanged. Foundation injects deterministic raw timestamped frames, focus change, loss and revocation into the actual accepted-interval path, including a sustained incident and recovery. C# and Rust validate the same byte layout independently. Windows tests on the E5 branch add a disposable own-HWND synthetic exercise (stable geometry, private print denial and cleanup); it is not an end-to-end live game or an anti-cheat qualification. On that run compare the separately retained 10 original PNGs (three compact and three expanded advisories plus public controls and clearing). Fixed-branch K regression reruns all 428 inactive images. Production acceptance still needs an independently verified installed pair, real games, user-approved physical testing, and the four-arm A/B benchmark. No live 60s graph or background no-consent monitoring claimed.
