//! Optional DXGI adapter descriptor and querying-process local memory counters.
//! No device creation, command submission, worker, polling, or hardware setting changes.

#[cfg(windows)]
mod windows;

/// First non-software, non-remote adapter reported by DXGI. This is not a GPU load reading
/// and need not be the same adapter selected by an application or video renderer.
#[derive(Clone, Debug, Eq, PartialEq)]
pub struct HardwareGpuSnapshot {
    pub model: String,
    /// Dedicated video memory reported by the adapter descriptor. On integrated GPUs this can be zero.
    pub dedicated_video_bytes: u64,
    /// Node 0 local segment, only for the process making the DXGI call.
    pub process_local_current_bytes: Option<u64>,
    /// Node 0 local segment, OS budget for that same process. Not total physical VRAM.
    pub process_local_budget_bytes: Option<u64>,
}

pub fn hardware_gpu_snapshot() -> Option<HardwareGpuSnapshot> {
    #[cfg(windows)]
    return windows::snapshot();
    #[cfg(not(windows))]
    None
}

#[cfg(any(windows, test))]
fn model_text(name: &[u16]) -> Option<String> {
    // DXGI strings are bounded by the fixed descriptor length. Never search beyond the array.
    let prefix = name.split(|&v| v == 0).next()?;
    let text: String = String::from_utf16_lossy(prefix)
        .chars()
        .filter(|c| !c.is_control())
        .collect();
    let text = text.trim();
    (!text.is_empty()).then(|| text.to_owned())
}

#[cfg(any(windows, test))]
fn supports_descriptor(flags: u32) -> bool {
    const DXGI_ADAPTER_FLAG_REMOTE: u32 = 1;
    const DXGI_ADAPTER_FLAG_SOFTWARE: u32 = 2;
    (flags & (DXGI_ADAPTER_FLAG_REMOTE | DXGI_ADAPTER_FLAG_SOFTWARE)) == 0
}

#[cfg(any(windows, test))]
fn is_basic_render_fallback(vendor: u32, device: u32, model: &str) -> bool {
    // Microsoft documents both a render-only WARP device and a primary NULL fallback
    // whose software flag is not set. A fallback is not hardware telemetry.
    // https://learn.microsoft.com/windows/win32/direct3ddxgi/d3d10-graphics-programming-guide-dxgi
    (vendor == 0x1414 && device == 0x008c)
        || model.eq_ignore_ascii_case("Microsoft Basic Render Driver")
        || model.eq_ignore_ascii_case("Microsoft Basic Display Adapter")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_remote_and_software_flags_but_allows_other_flags() {
        for flags in [1, 2, 3, 5, 6, 7] {
            assert!(!supports_descriptor(flags));
        }
        assert!(supports_descriptor(0));
        assert!(supports_descriptor(4));
    }

    #[test]
    fn rejects_basic_render_with_or_without_the_software_flag() {
        assert!(is_basic_render_fallback(
            0x1414,
            0x008c,
            "Localized fallback"
        ));
        assert!(is_basic_render_fallback(
            0,
            0,
            "Microsoft Basic Render Driver"
        ));
        assert!(is_basic_render_fallback(
            0x1414,
            0,
            "MICROSOFT BASIC DISPLAY ADAPTER"
        ));
        assert!(!is_basic_render_fallback(
            0x10de,
            0x1c02,
            "NVIDIA GeForce GTX 1060 3GB"
        ));
        assert!(!is_basic_render_fallback(
            0x8086,
            0x9a49,
            "Intel Iris Xe Graphics"
        ));
    }

    #[test]
    fn descriptor_name_is_bounded_and_control_free() {
        assert_eq!(model_text(&[]), None);
        assert_eq!(model_text(&[b' ' as u16, 0, b'A' as u16]), None);
        let mut name: Vec<_> = "  Адаптер\u{7}  ".encode_utf16().collect();
        name.extend([0, b'X' as u16]);
        assert_eq!(model_text(&name).as_deref(), Some("Адаптер"));
        assert_eq!(model_text(&[b'x' as u16; 128]).unwrap().len(), 128);
    }

    #[test]
    #[cfg(not(windows))]
    fn non_windows_has_no_synthetic_adapter_or_vram() {
        assert!(hardware_gpu_snapshot().is_none());
    }
}
