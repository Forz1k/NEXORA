use super::{is_basic_render_fallback, model_text, supports_descriptor, HardwareGpuSnapshot};
use std::ffi::c_void;
use std::mem::{offset_of, size_of};
use std::ptr::{null_mut, NonNull};

#[repr(C)]
struct Guid {
    first: u32,
    second: u16,
    third: u16,
    tail: [u8; 8],
}

const IID_FACTORY1: Guid = Guid {
    first: 0x770aae78,
    second: 0xf26f,
    third: 0x4dba,
    tail: [0xa8, 0x29, 0x25, 0x3c, 0x83, 0xd1, 0xb3, 0x87],
};
const IID_ADAPTER3: Guid = Guid {
    first: 0x645967a4,
    second: 0x1392,
    third: 0x4310,
    tail: [0xa7, 0x98, 0x80, 0x53, 0xce, 0x3e, 0x93, 0xfd],
};

#[repr(C)]
struct UnknownVtable {
    query: unsafe extern "system" fn(*mut c_void, *const Guid, *mut *mut c_void) -> i32,
    add_ref: unsafe extern "system" fn(*mut c_void) -> u32,
    release: unsafe extern "system" fn(*mut c_void) -> u32,
}

#[repr(C)]
struct Factory1Vtable {
    unknown: UnknownVtable,
    inherited: [*const c_void; 9],
    enum_adapters1: unsafe extern "system" fn(*mut c_void, u32, *mut *mut c_void) -> i32,
}

#[repr(C)]
struct Adapter1Vtable {
    unknown: UnknownVtable,
    inherited: [*const c_void; 7],
    get_desc1: unsafe extern "system" fn(*mut c_void, *mut AdapterDesc1) -> i32,
}

#[repr(C)]
struct Adapter3Vtable {
    unknown: UnknownVtable,
    inherited_or_not_used: [*const c_void; 11],
    query_video_memory_info:
        unsafe extern "system" fn(*mut c_void, u32, i32, *mut VideoMemoryInfo) -> i32,
}

#[repr(C)]
struct AdapterDesc1 {
    description: [u16; 128],
    vendor_id: u32,
    device_id: u32,
    subsystem_id: u32,
    revision: u32,
    dedicated_video_memory: usize,
    dedicated_system_memory: usize,
    shared_system_memory: usize,
    luid_low: u32,
    luid_high: i32,
    flags: u32,
}

#[repr(C)]
#[derive(Default)]
struct VideoMemoryInfo {
    budget: u64,
    current_usage: u64,
    available_for_reservation: u64,
    current_reservation: u64,
}

const _: () = {
    assert!(size_of::<Guid>() == 16);
    assert!(size_of::<VideoMemoryInfo>() == 32);
    assert!(offset_of!(Factory1Vtable, enum_adapters1) == 12 * size_of::<usize>());
    assert!(offset_of!(Adapter1Vtable, get_desc1) == 10 * size_of::<usize>());
    assert!(offset_of!(Adapter3Vtable, query_video_memory_info) == 14 * size_of::<usize>());
    assert!(offset_of!(AdapterDesc1, dedicated_video_memory) == 272);
    assert!(offset_of!(AdapterDesc1, flags) == 280 + 3 * size_of::<usize>());
    assert!(
        size_of::<AdapterDesc1>()
            == if cfg!(target_pointer_width = "64") {
                312
            } else {
                296
            }
    );
};

#[link(name = "dxgi")]
extern "system" {
    fn CreateDXGIFactory1(iid: *const Guid, output: *mut *mut c_void) -> i32;
}

/// One strong reference returned by a successful DXGI call. No custom COM implementation.
struct ComRef(NonNull<c_void>);

impl ComRef {
    /// SAFETY: for each successful HRESULT the caller must provide exactly one owned DXGI COM
    /// reference with the interface it requested. A failed result transfers no ownership.
    unsafe fn from_out(hr: i32, ptr: *mut c_void) -> Option<Self> {
        (hr >= 0).then(|| NonNull::new(ptr)).flatten().map(Self)
    }

    /// SAFETY: V must be the vtable for this specific interface or its IUnknown prefix.
    unsafe fn vtable<V>(&self) -> &V {
        // SAFETY: the retained COM reference keeps the object alive; the first machine word
        // is the interface's immutable vtable pointer, with the layout promised by the caller.
        unsafe { &**self.0.as_ptr().cast::<*const V>() }
    }
}

impl Drop for ComRef {
    fn drop(&mut self) {
        // SAFETY: every retained interface derives IUnknown and owns exactly one live reference.
        // Release drops just that reference, after which this wrapper is not used.
        unsafe { (self.vtable::<UnknownVtable>().release)(self.0.as_ptr()) };
    }
}

const MAX_ADAPTERS: u32 = 16;
const DXGI_ERROR_NOT_FOUND: i32 = 0x887a0002u32 as i32;
const DXGI_MEMORY_SEGMENT_GROUP_LOCAL: i32 = 0;

fn local_usage(adapter: &ComRef) -> Option<VideoMemoryInfo> {
    let mut interface = null_mut();
    // SAFETY: QueryInterface uses the base vtable of a live adapter, a static documented IID,
    // and one exclusive valid output pointer. Only a successful result can transfer ownership.
    let adapter3 = unsafe {
        let hr = (adapter.vtable::<UnknownVtable>().query)(
            adapter.0.as_ptr(),
            &IID_ADAPTER3,
            &mut interface,
        );
        ComRef::from_out(hr, interface)?
    };
    let mut info = VideoMemoryInfo::default();
    // SAFETY: this live ref came from QueryInterface for IDXGIAdapter3. The out buffer matches
    // DXGI_QUERY_VIDEO_MEMORY_INFO; node 0 and LOCAL are documented and do not mutate settings.
    let hr = unsafe {
        (adapter3.vtable::<Adapter3Vtable>().query_video_memory_info)(
            adapter3.0.as_ptr(),
            0,
            DXGI_MEMORY_SEGMENT_GROUP_LOCAL,
            &mut info,
        )
    };
    (hr == 0).then_some(info)
}

pub(super) fn snapshot() -> Option<HardwareGpuSnapshot> {
    let mut interface = null_mut();
    // SAFETY: CreateDXGIFactory1 receives the documented IDXGIFactory1 IID and a valid exclusive
    // output location. On success, the wrapper takes responsibility for the returned reference.
    let factory = unsafe {
        let hr = CreateDXGIFactory1(&IID_FACTORY1, &mut interface);
        ComRef::from_out(hr, interface)?
    };
    for index in 0..MAX_ADAPTERS {
        let mut adapter = null_mut();
        // SAFETY: a live IDXGIFactory1, one bounded ordinal and an exclusive out pointer.
        let hr = unsafe {
            (factory.vtable::<Factory1Vtable>().enum_adapters1)(
                factory.0.as_ptr(),
                index,
                &mut adapter,
            )
        };
        if hr == DXGI_ERROR_NOT_FOUND {
            break;
        }
        // SAFETY: a successful EnumAdapters1 returns an owned IDXGIAdapter1 reference.
        let adapter = unsafe { ComRef::from_out(hr, adapter)? };
        // SAFETY: all fields of the Windows DXGI_ADAPTER_DESC1 layout accept all-zero bits.
        let mut descriptor: AdapterDesc1 = unsafe { std::mem::zeroed() };
        // SAFETY: a live IDXGIAdapter1 and an exclusive output matching DXGI_ADAPTER_DESC1.
        let hr = unsafe {
            (adapter.vtable::<Adapter1Vtable>().get_desc1)(adapter.0.as_ptr(), &mut descriptor)
        };
        if hr != 0 || !supports_descriptor(descriptor.flags) {
            continue;
        }
        let Some(model) = model_text(&descriptor.description) else {
            continue;
        };
        if is_basic_render_fallback(descriptor.vendor_id, descriptor.device_id, &model) {
            continue;
        }
        let local = local_usage(&adapter);
        return Some(HardwareGpuSnapshot {
            model,
            dedicated_video_bytes: descriptor.dedicated_video_memory as u64,
            process_local_current_bytes: local.as_ref().map(|m| m.current_usage),
            process_local_budget_bytes: local.as_ref().map(|m| m.budget),
        });
    }
    None
}

#[cfg(test)]
mod tests {
    #[test]
    fn windows_read_is_optional_and_process_counters_fail_together() {
        if let Some(reading) = super::snapshot() {
            assert!(!reading.model.is_empty());
            assert_eq!(
                reading.process_local_current_bytes.is_some(),
                reading.process_local_budget_bytes.is_some()
            );
        }
        // No physical adapter is expected on many CI images. A product probe reports
        // NOT_RUN in that case; this contract test alone is not a hardware result.
    }
}
