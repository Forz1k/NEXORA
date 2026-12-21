# V13 optional DXGI video-memory read

`hardware_gpu_snapshot()` queries on demand. It does not create a render device, submit GPU work, enumerate running apps, change GPU settings or participate in the V12 periodic pulls. DXGI selects the first non-software, non-remote adapter with a usable descriptor in the first 16 ordinals. This can differ from the adapter an application chooses, and a virtual guest can expose an eligible virtualization adapter. It is not a hardware-verified gaming/owner-PC result.

- The adapter model and `dedicated_video_bytes` describe the DXGI descriptor. Zero is valid for an integrated GPU. They are not engine utilization or free VRAM.
- The optional current and budget fields come from `IDXGIAdapter3::QueryVideoMemoryInfo(0, DXGI_MEMORY_SEGMENT_GROUP_LOCAL)`. They describe the **calling process**, relative to physical node zero, not all apps or the whole machine. The local segment is not necessarily dedicated VRAM on UMA. A failed/unsupported query leaves both fields null while preserving valid descriptor data. Success can report zero allocation for a probe which creates no graphics resources.
- `gpu_snapshot` is a standalone diagnostic. Its numbers describe the probe, not Studio, Background Host, games or wallpapers. GPU utilization, temperatures, machine-wide VRAM use, and runtime IPC integration are outside this specific read.

Build the optional CLI for Windows x64 after setting `NEXORA_SOURCE_COMMIT` to the verified source used by the build:

```text
cargo build --manifest-path native/Cargo.toml --release --example gpu_snapshot -p nexora-telemetry --target x86_64-pc-windows-msvc
```

The example requires no arguments and emits one JSON line (`nexora.hardware-gpu.v13`). An executable that ran but had no eligible hardware read emits `NOT_RUN`, not zero or a pass. `MEASURED` only proves the adapter descriptor was retrieved; optional counters may be null. A development build can report source `unbound`; QA should require a digest and exact build identity. Use the same portable static CRT configuration as the other Runner executables if bundling this CLI.

Implemented against Microsoft's [CreateDXGIFactory1](https://learn.microsoft.com/en-us/windows/win32/api/dxgi/nf-dxgi-createdxgifactory1), [DXGI_ADAPTER_DESC1](https://learn.microsoft.com/en-us/windows/win32/api/dxgi/ns-dxgi-dxgi_adapter_desc1), [QueryVideoMemoryInfo](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_4/nf-dxgi1_4-idxgiadapter3-queryvideomemoryinfo), and [DXGI_QUERY_VIDEO_MEMORY_INFO](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_4/ns-dxgi1_4-dxgi_query_video_memory_info). Interface identities and inherited vtable slots are cross-checked against the [generated Windows bindings](https://github.com/microsoft/windows-rs/blob/master/crates/libs/windows/src/Windows/Win32/Graphics/Dxgi/mod.rs). No new Cargo packages.

## Network reading status

`interface_network_status(previous, current)` complements the existing optional rate API with an explicit reason: no data, waiting for the first matched pair, changed interface, too-close/stale readings, clock/counter reset, or unrepresentable result. Only `Measured` may report bytes/s, including a real zero. Rebaseline on a lost reading. This remains a read-only interface signal, not per-process traffic or a network action.
