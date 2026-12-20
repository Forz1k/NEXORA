# V11 desktop reliability

Network card: one named interface selected by a passive local Windows route-table
lookup, not aggregate traffic or internet availability. IPv4 route selected in preference
to IPv6 when both are available. Looking up the two reserved test addresses does not send
a packet. VPNs or split routing may route different destinations through different adapters.
No guessed adapter when routing data is absent.
[Windows route lookup API](https://learn.microsoft.com/en-us/windows/win32/api/netioapi/nf-netioapi-getbestinterfaceex).

The desktop hosts share at most one network counter query in flight, plus its recent result.
The next query is started by a visible consumer no earlier than two seconds after completion.
There is no polling service, and an in-flight call cannot apply after its host hides or retires.
Rates still reset after route/adapter changes, unusable counter deltas, and suspension.
This is the desktop network sampling broker only; it is not the native global telemetry API.

Wallpaper metadata edits reject stale snapshots under the same cooperative writer guard.
File replacement remains atomic; no media file changes. An obsolete app or unrelated editor
ignoring the guard is outside this concurrency guarantee. A contended write is rejected rather
than queued or silently combined. Windows hosted/physical exercise should include dual Ethernet/
Wi-Fi, disconnect/reconnect, Explorer hide/return, overlapping Studio state and read-only profiles.
