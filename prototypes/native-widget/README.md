# NEXORA V13 · isolated native widget preview

A small Rust/Win32/GDI executable independently buildable from the #38 source.
It does not load WPF, nexora_host, or the existing wallpaper/video engines.
It is not installed, enabled by default, registered for autostart, or part of
the normal desktop layer. No Explorer messages, subclassing, shell handles,
background service, overlay, desktop changes, personal files or persistent
configuration are involved.

On Windows 10 22H2 or later, x64, with Rust 1.100.1/MSVC:

    cargo build --manifest-path prototypes/native-widget/Cargo.toml --release --offline --locked --target x86_64-pc-windows-msvc
    prototypes/native-widget/target/x86_64-pc-windows-msvc/release/nexora-native-widget-preview.exe --self-test

The self-test paints the real card code into private memory bitmaps at 96 and 144
DPI; it opens no window. The machine-read memory/CPU inputs may be unavailable.
The proof identifies the source if NEXORA_SOURCE_COMMIT was supplied at build
time and explicitly states desktopAcceptance:false. The separate hosted job
requires physical-memory data but correctly does not require single-group CPU.
It runs only the offscreen switch, never the visible preview.

The --preview switch, only on explicit manual opt-in, opens a normal movable/
resizable top-level window without auto-activation or topmost status. It reads
CPU/RAM every two seconds while visible and shows unavailable metrics as dashes.
Minimizing clears the sampling baseline. The window closes after ten minutes
or on its regular Close control. It does not attach to the Windows desktop
or persist location, and this result is not physical validation.

The CPU aggregate is accepted only for one processor group, per
[GetSystemTimes](https://learn.microsoft.com/windows/desktop/api/processthreadsapi/nf-processthreadsapi-getsystemtimes).
No metrics are inferred for GPU, VRAM and network until a safe shared data
contract is integrated. Process video-memory use must not be presented as
system-wide VRAM. The GDI prototype uses normal message-driven painting and
scoped memory surfaces; offscreen writes are synchronized before inspection per
[CreateDIBSection](https://learn.microsoft.com/windows/win32/api/wingdi/nf-wingdi-createdibsection).
[Direct2D and DirectWrite](https://learn.microsoft.com/windows/win32/direct2d/direct2d-and-directwrite)
are a later candidate for crisp multilingual text and scalable graphics;
[DirectComposition](https://learn.microsoft.com/windows/win32/directcomp/architecture-and-components)
would address composition rather than provide a verified Explorer attachment
contract. No claimed CPU, GPU or memory savings came from choosing GDI or Rust.
