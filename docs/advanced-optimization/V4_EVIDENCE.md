# NEXORA V4: evidence and remaining gates

This is a local QA candidate based on PR #38 (9d48b36) and PR #39 (3af9068). Neither main nor an existing PR head was changed in this pass.

- Video: preserve the existing RGB32 native decoder. An overdue frame can refresh the bitmap at least periodically while frames arrive, instead of leaving it on the first frame indefinitely. Normal cadence is not capped. WPF bitmap updates are not display-present observations, and this policy does not make an overloaded codec fast.
- Network: on-demand read-only protocol/socket counts by PID, with an explicit unavailable mask per family and transport. No bytes per PID, address/port retention, background ETW, artificial load, QoS policy, or download interference. TCP counts include endpoints irrespective of state. UDP entries are local bindings, not evidence of traffic.
- System Care: logical size and file count per verified plan category, skipped reasons and separate native Windows Storage entry. Stock Windows Settings owns any subsequent actions. No new automatic action touching Windows or application caches was added.
- Gaming: two in-window valid samples required for an alert about low approximate RAM availability, a busy core, busy GPU, or near-full VRAM. An alert is not a diagnosis of a hardware limit, thermal throttling, or the cause of slow frames. No external process, EcoQoS, power plan, or service mutator was added.
- Benchmark: verified Intel PresentMon metadata is distinguished from the bundled fallback and the manifest is written before the first capture. The unprivileged user token cannot start the PresentMon trace on this PC. No account membership, privileges, or security policies were changed.
- RGB, compatibility imports and production remain unchanged.
