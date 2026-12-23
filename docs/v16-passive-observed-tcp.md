# V16: observed TCP traffic, not a per-application network total

**Studio → Diagnostics → «Измерить TCP-трафик по PID».** This is an explicit,
read-only two-snapshot operation. No outbound traffic, command, address logging,
counter enabling, ETW session, service change or elevation is required by the
product. Leaving the page, enabling game/safe mode, or closing Studio cancels
further reads. The existing Gaming load panel uses the same acquisition and
difference code instead of an independent native table walker.

Each available rate is a sum of measured byte deltas per second for
comparable, already-enabled established TCP IPv4/IPv6 connections owned by one
PID. Rows must retain the endpoint tuple, connection creation time and owner in
both captures; ownership is also rechecked after the per-connection OS call.
The two counters are data octets (including retransmitted data; excluding TCP
headers). A direction may genuinely be zero for an observed interval. Missing
permissions/counters, a replaced socket, stale interval or reset do not manufacture
zeroes. UDP, short-lived connections and unavailable counters are not estimated.
Neither a socket count nor a process I/O counter supplies a network byte rate.
The two snapshots, temporary join keys and results are not logged or persisted.
Rates are not attributed to an installed application's lifetime, nor to a game.

At most two attempts to allocate the (bounded) 1 MiB table per family; over
1,024 rows or over 256 established eligible rows, that family is omitted rather
than purporting to rank an arbitrary prefix. The displayed count covers only
valid owner rows; other families may be unavailable. A failed baseline is not
recoverable by a later good observation. No new dependencies.

Adapter monitor / desktop badge still share one sampler per selected adapter.
Three distinct unchanged observations after a baseline expand the time between
acquisitions from 2 seconds to 4. A changed counter including errors resets to
2 seconds; the final unsubscribe still cancels work. This can delay reporting
new activity by up to one idle interval; it does not change traffic or ping.

**Verification:** Foundation tests cover malformed/truncated IPv4/IPv6 tables,
copies to the Windows query row layout, disabled/unavailable versus a valid
zero, elapsed time per connection, reset/reused/stale identity, multiple
connections, cancellation and cadence. On Windows x64 the platform fixture
checks both exact endpoints of an owned loopback connection; if counters were
already enabled it also checks a 32 KiB transfer. Otherwise it prints
`NOT_RUN` for payload accuracy and never enables them. No physical Windows
validation, UDP measurement, or game performance benefit is inferred.

Sources: [owner IPv4](https://learn.microsoft.com/windows/win32/api/tcpmib/ns-tcpmib-mib_tcprow_owner_module),
[owner IPv6](https://learn.microsoft.com/windows/win32/api/tcpmib/ns-tcpmib-mib_tcp6row_owner_module),
[data ROD v0](https://learn.microsoft.com/windows/win32/api/tcpestats/ns-tcpestats-tcp_estats_data_rod_v0),
[read API](https://learn.microsoft.com/windows/win32/api/iphlpapi/nf-iphlpapi-getpertcpconnectionestats).
