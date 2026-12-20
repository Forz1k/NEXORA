# V14 managed desktop widget recovery

A live, previously verified Explorer icon view is identified by its HWND,
process and thread. A proven geometry change moves/resizes only the owned child
HWND and does not activate or reorder windows. A hidden parent still owns its
children; loss or ambiguity retires the children, rather than turning a widget
into a new top-level fallback. The supported Windows version remains 10 22H2.

The currently applied layout is recovered only while its stored bytes match the
accepted snapshot. Old-host callbacks cannot discard its replacement. Automatic
replacement retries at 0.5, 1, 2, 4, 8 and 15 seconds (30.5 seconds total), then
needs a separate topology event or explicit action. Recovery is skipped during
Gaming Boost, when desktop hosting is unavailable, after closing, and without an
applied layout. Mixed DPI/monitor identity and real Explorer restart still need
physical acceptance; this changes neither system settings nor renderer defaults.

Linux Foundation checks exercise the retry schedule and gating. The hosted
Windows test uses only an owned Studio fixture window, verifies a geometry
update preserves the existing HWNDs, and simulates rejection/replacement
without restarting or modifying Explorer. The hosted result is not proof of
real Explorer resilience.
