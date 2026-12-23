# Performance Center

Open **Diagnostics** in Studio. The card measures the current NEXORA process only. CPU
is the increase in accumulated process CPU time divided by the monotonic wall-time interval
and the number of logical processors available to the process. A first, reset or stale
sample is explicitly indeterminate. Working set and private memory are separate counters,
not two estimates of physical RAM. No other processes, GPU/VRAM, game FPS, drivers, or
system settings are queried.

Process metrics update every two seconds while the page is visible and Studio is not
minimized. Safe and read-only modes support only a snapshot, not periodic sampling; a
second manual refresh can produce interval CPU. Leaving the page or minimizing resets the
sampling interval. Disk capacity is read for the fixed drive containing the local profile:
it is available capacity of that drive, not NEXORA file size or disk I/O. It is refreshed
on page open and by the existing refresh button; no directory scan, file write or network request.

Windows acceptance: open Diagnostics and wait for a second sample; navigate away and
minimize/restore to verify stopping and fresh sampling. Confirm Disk unavailable handles
unsupported paths, and compare the reported numbers with Windows own-process counters
using an aligned interval rather than Task Manager whole-system CPU.
