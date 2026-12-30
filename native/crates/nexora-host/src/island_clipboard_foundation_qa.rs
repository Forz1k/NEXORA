//! Standalone compiler harness, never launches/read/writes real clipboard.
//! The Windows-only FFI adapter is type-checked and linked but not invoked.
mod island_model {
    pub(crate) mod clipboard;
    pub(crate) mod clipboard_worker_wire;
}
#[cfg(windows)]
#[path="tray/island/clipboard.rs"]
mod adapter;
