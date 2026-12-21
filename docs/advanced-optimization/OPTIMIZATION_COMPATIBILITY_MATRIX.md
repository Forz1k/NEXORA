# Compatibility matrix

| Function | Windows 10 22H2 x64 | Windows 11 x64 | Other platforms |
|---|---|---|---|
| Smart Clean, System Care UI | Target; physical acceptance pending | The hosted runner is Windows Server; client acceptance is pending | Portable build/tests only; no native deletion |
| Deep/Gaming Clean | Fixed local directory reports only | Same | Internal fixture tests only |
| Disk Analyzer | Read-only, explicit folder | Same | Portable fixture tests |
| Gaming Boost | Existing own-process/rendering opt-in; no third-party control | Current app gate requires Windows 10 build 19045; not enabled on Windows 11 | Pure automation tests |
| Recovery journal | Synthetic adapter only; no OS administrator changes | Same | Pure tests only |
| RTT/loss/loaded latency | Diagnostics, not an optimization claim | Same | Synthetic tests only until physical check |
| PresentMon A/B | Requires controlled game on real hardware | Same, test separately | Offline fixture parsing only |

Xeon E5-2690 v3/GTX 1060 3 GB: capture sustained frequency and temperatures, GPU load/VRAM, frametime, memory, and disk activity together. Do not assign CPU throttling based on one clock sample or VRAM pressure based on RAM alone. Use a constant resolution (native QHD), render scale, replay/map, graphics settings, drivers, power state, and warmed shader caches. Keep NVIDIA/WDDM telemetry unavailable rather than substitute an estimate. Windows 11 windowed-graphics controls are not a Win10 optimization path.
