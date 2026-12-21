# Release-candidate verification notes

- The short fixtures are deterministic synthetic CFR AVC. Report decoded frames, committed distinct bitmaps, decode/copy latency and inter-update timing independently. A completed decode is not an FPS pass. This does not claim capture at scanout.
- D3D11 candidate for later: use IMFDXGIDeviceManager + native NV12 output; validate actual IMFDXGIBuffer and measure video-decode/3D/copy engines. WPF D3DImage uses D3D9 surfaces; a D3D11 decoder alone does not establish zero copy. Preserve the existing RGB32 path pending comparative measurements.
- The V4 repeat physical probe does not cover simultaneous displays, monitor hot-plug, Explorer crash/restart, long desktop soak, or real games. Do not mark those passed based on earlier V3 screenshots.
- Use only a temporary explicitly approved elevated capture when the operator is available. Do not add a group or change local policy. Client-only game scenarios must control build, scene, warmup, QHD preset, frame caps and matching runs; don't treat synthetics as gaming gains.
- Official sources:
  - https://learn.microsoft.com/en-us/windows/win32/medfound/mf-source-reader-d3d-manager
  - https://learn.microsoft.com/en-us/windows/win32/api/mfobjects/nn-mfobjects-imfdxgibuffer
  - https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/performance-considerations-for-direct3d9-and-wpf-interoperability
  - https://learn.microsoft.com/en-us/windows/win32/api/iphlpapi/nf-iphlpapi-getextendedtcptable
  - https://learn.microsoft.com/en-us/windows/win32/api/iphlpapi/nf-iphlpapi-getextendedudptable
  - https://learn.microsoft.com/en-us/windows/win32/etw/controlling-event-tracing-sessions
  - https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings-app
  - https://learn.microsoft.com/en-us/nuget/consume-packages/managing-the-global-packages-and-cache-folders
  - https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.1
