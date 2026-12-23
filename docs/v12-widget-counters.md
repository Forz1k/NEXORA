# V12 widget counters

The CPU, RAM and summary cards in Studio and on the desktop share one demand-driven
managed source per resource. CPU snapshots are reused for 750 ms, physical memory
for 4500 ms. No standalone background poll was added. Every CPU rate is calculated
from two distinct timed snapshots for that consumer; hiding the widget clears its
baseline, and a repeated snapshot is not a new reading. Missing data remains
unavailable. The Studio CPU/RAM widgets pause in Gaming Boost.

The CPU provider refuses multiple-group machines rather than showing one group's
counters as the whole system. See [GetSystemTimes](https://learn.microsoft.com/windows/desktop/api/processthreadsapi/nf-processthreadsapi-getsystemtimes).
This is a local managed fallback independently buildable in #38. No GPU/VRAM,
temperature or physical disk-activity measurement is inferred. No CPU/idle claim
for the whole application is implied.
