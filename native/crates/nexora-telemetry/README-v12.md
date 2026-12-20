# V12 telemetry and passive interface QA

The shared read-only sampler returns a combined raw snapshot and runtime counters. In-process `sample_shared()`, `runtime_snapshot_shared()`, and `runtime_counters()` use the same 300 ms cache. No thread or timer is created by the broker and an idle process makes no repeated query. An inherited-pipe Host may call the cached sampler when it receives a request; helpers and the Studio are different processes and caches are not automatically shared across them.

Additional counters: system uptime (not process uptime), commit usage and limit in bytes, counts of system processes and threads, this process's handle count and peak working set. Current working set, private bytes, and total process CPU time remain in the raw snapshot. GPU, VRAM, temperatures, own thread count, foreground app counters, energy/wakeup data, and physical-disk-only rates are not provided by this sampler. Process transfer bytes still include different I/O types and must not be relabeled as disk activity. No sensor is represented by a synthetic zero on unsupported hosts.

On Windows the runtime counters use [GetPerformanceInfo](https://learn.microsoft.com/en-us/windows/win32/api/psapi/nf-psapi-getperformanceinfo) and [PERFORMANCE_INFORMATION](https://learn.microsoft.com/en-us/windows/win32/api/psapi/ns-psapi-performance_information), [GetProcessHandleCount](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getprocesshandlecount), and [GetTickCount64](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-gettickcount64). It reuses the process-memory result from the raw sampler.

The network path uses [GetIfEntry2](https://learn.microsoft.com/en-us/windows-hardware/drivers/network/getifentry2) / [MIB_IF_ROW2](https://learn.microsoft.com/en-us/windows/win32/api/netioapi/ns-netioapi-mib_if_row2) on one explicitly selected nonzero interface index. It does not open sockets, inspect other processes, expose MAC/GUID strings, generate traffic, or change settings. Rates describe interface RX/TX only. A changed LUID/GUID/index, a disconnected adapter, a stale timestamp, or an observed counter reset discards the pair; no fallback to another interface. The Windows test discovers the IPv4 loopback index by a read-only route query, then checks one sample. That proves only an operating-system counter read, not bytes transferred by this application, packet loss, or physical Wi-Fi behavior. The deterministic pairing tests cover switch/reset/staleness/overflow.

## Isolated sampler evidence

Set `NEXORA_SOURCE_COMMIT` to the verified source before building Release. The optional fourth argument is an explicit Windows interface index; omit it for no network API calls.

```text
cargo run --manifest-path native/Cargo.toml --release -p nexora-telemetry --example snapshot_series -- shared 21 500
cargo run --manifest-path native/Cargo.toml --release -p nexora-telemetry --example snapshot_series -- direct 21 500
```

Capture stdout as TSV. A `series_finished` trailer indicates completion, not a passed performance target; missing values are empty fields. For actual Windows soak with standard one-second interval use 3601 samples if the owner approved the duration. `elapsed_ms` is measured, not inferred from requested cadence. Handle/private/WS/CPU describe the sampler executable, so its output is not valid for an application-wide Studio comparison, multi-process lifecycle proof, or a battery/thermal claim. Do not mix direct mode and shared mode as though they ran equal workloads if the cadence is shorter than the cache lifetime.
