//! Scoped, explicit endpoint-volume transactions. No audio streams, callbacks,
//! background polling, arbitrary COM classes, shell keys, or device selection.
use crate::island_model::volume::{self, Change, Command, Outcome, Snapshot, State};
use std::ffi::c_void;
use std::marker::PhantomData;
use std::ptr::{NonNull, null, null_mut};

type Raw = *mut c_void;
type Hr = i32;

#[repr(C)]
struct Guid(u32, u16, u16, [u8; 8]);
const CLSID_ENUMERATOR: Guid = Guid(
    0xbcde0395,
    0xe52f,
    0x467c,
    [0x8e, 0x3d, 0xc4, 0x57, 0x92, 0x91, 0x69, 0x2e],
);
const IID_ENUMERATOR: Guid = Guid(
    0xa95664d2,
    0x9614,
    0x4f35,
    [0xa7, 0x46, 0xde, 0x8d, 0xb6, 0x36, 0x17, 0xe6],
);
const IID_VOLUME: Guid = Guid(
    0x5cdf2c82,
    0x841e,
    0x4546,
    [0x97, 0x22, 0x0c, 0xf7, 0x40, 0x78, 0x22, 0x9a],
);
const EVENT_CONTEXT: Guid = Guid(
    0x9d2f3ce1,
    0x497e,
    0x44c6,
    [0x8b, 0x16, 0x3e, 0x62, 0x90, 0x41, 0x11, 0xac],
);
const CLSCTX_INPROC_SERVER: u32 = 1;
const E_RENDER: i32 = 0;
const E_CAPTURE: i32 = 1;
const E_NOTFOUND: Hr = 0x8007_0490_u32 as i32;
const E_FAIL: Hr = 0x8000_4005_u32 as i32;
const E_MULTIMEDIA: i32 = 1;
const ID_LIMIT: usize = 2048;
#[link(name = "ole32")]
unsafe extern "system" {
    fn CoInitializeEx(reserved: Raw, mode: u32) -> Hr;
    fn CoUninitialize();
    fn CoCreateInstance(
        class: *const Guid,
        outer: Raw,
        context: u32,
        iid: *const Guid,
        out: *mut Raw,
    ) -> Hr;
    fn CoTaskMemFree(p: Raw);
}
#[repr(C)]
struct Unknown {
    query: usize,
    add_ref: usize,
    release: unsafe extern "system" fn(Raw) -> u32,
}
#[repr(C)]
struct EnumeratorVtbl {
    base: Unknown,
    enumerate: usize,
    default_endpoint: unsafe extern "system" fn(Raw, i32, i32, *mut Raw) -> Hr,
}
#[repr(C)]
struct DeviceVtbl {
    base: Unknown,
    activate: unsafe extern "system" fn(Raw, *const Guid, u32, *const c_void, *mut Raw) -> Hr,
    property_store: usize,
    get_id: unsafe extern "system" fn(Raw, *mut *mut u16) -> Hr,
}
#[repr(C)]
struct VolumeVtbl {
    base: Unknown,
    before_scalar: [usize; 4],
    set_scalar: unsafe extern "system" fn(Raw, f32, *const Guid) -> Hr,
    get_db: usize,
    get_scalar: unsafe extern "system" fn(Raw, *mut f32) -> Hr,
    channels: [usize; 4],
    set_mute: unsafe extern "system" fn(Raw, i32, *const Guid) -> Hr,
    get_mute: unsafe extern "system" fn(Raw, *mut i32) -> Hr,
}
#[cfg(feature = "gsmtc-media")]
#[repr(C)]
struct MeterVtbl {
    base: Unknown,
    peak: unsafe extern "system" fn(Raw, *mut f32) -> Hr,
}
#[cfg(feature = "gsmtc-media")]
const IID_METER: Guid = Guid(
    0xc022_16f6,
    0x8c67,
    0x4b5b,
    [0x9d, 0x00, 0xd0, 0x08, 0xe7, 0x3e, 0x00, 0x64],
);
/// Read-only aggregate render peak, fenced to the exact current default endpoint.
#[cfg(feature = "gsmtc-media")]
pub(super) struct Meter {
    meter: Com<MeterVtbl>,
    enumerator: Com<EnumeratorVtbl>,
    id: Box<[u16]>,
    _apartment: Apartment,
}
#[cfg(feature = "gsmtc-media")]
impl Meter {
    pub(super) fn open() -> Option<Self> {
        let apartment = Apartment::open()?;
        let enumerator = Com::<EnumeratorVtbl>::new()?;
        let device = enumerator.default_render()?;
        let id = device.id()?;
        let mut p = null_mut();
        let hr = unsafe {
            (device.table().activate)(
                device.raw(),
                &IID_METER,
                CLSCTX_INPROC_SERVER,
                null(),
                &mut p,
            )
        };
        Some(Self {
            meter: Com::exact(hr, p)?,
            enumerator,id,
            _apartment: apartment,
        })
    }
    fn still_default(&self)->bool{self.enumerator.default_render().and_then(|dev|dev.id()).is_some_and(|id|id==self.id)}
    pub(super) fn peak(&self) -> Option<f32> {
        if !self.still_default(){return None}
        let mut value = f32::NAN;
        let hr = unsafe { (self.meter.table().peak)(self.meter.raw(), &mut value) };
        (hr >= 0 && value.is_finite() && (0. ..=1.).contains(&value) && self.still_default()).then_some(value)
    }
}
struct Apartment;
impl Apartment {
    fn open() -> Option<Self> {
        // Balance both S_OK and S_FALSE. A different existing apartment is
        // unavailable, not a reason to alter its mode or uninitialize it.
        if unsafe { CoInitializeEx(null_mut(), 2) } >= 0 {
            Some(Self)
        } else {
            None
        }
    }
}
impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe { CoUninitialize() }
    }
}
struct Com<V> {
    ptr: NonNull<c_void>,
    _v: PhantomData<V>,
}
impl<V> Com<V> {
    fn exact(hr: Hr, ptr: Raw) -> Option<Self> {
        if hr < 0 {
            return None;
        }
        Some(Self {
            ptr: NonNull::new(ptr)?,
            _v: PhantomData,
        })
    }
    fn raw(&self) -> Raw {
        self.ptr.as_ptr()
    }
    fn table(&self) -> &V {
        // SAFETY: created only by the exact typed interface ID and retained
        // counted reference on its original COM apartment/thread.
        unsafe { &**(self.raw().cast::<*const V>()) }
    }
}
impl<V> Drop for Com<V> {
    fn drop(&mut self) {
        // SAFETY: all these COM vtables start with IUnknown.
        unsafe {
            ((**(self.raw().cast::<*const Unknown>())).release)(self.raw());
        }
    }
}
struct Id(*mut u16);
impl Drop for Id {
    fn drop(&mut self) {
        unsafe { CoTaskMemFree(self.0.cast()) }
    }
}
impl Com<EnumeratorVtbl> {
    fn new() -> Option<Self> {
        let mut p = null_mut();
        let hr = unsafe {
            CoCreateInstance(
                &CLSID_ENUMERATOR,
                null_mut(),
                CLSCTX_INPROC_SERVER,
                &IID_ENUMERATOR,
                &mut p,
            )
        };
        Self::exact(hr, p)
    }
    fn default_flow(&self, flow:i32) -> Result<Com<DeviceVtbl>,Hr> {
        let mut p=null_mut();
        let hr=unsafe{(self.table().default_endpoint)(self.raw(),flow,E_MULTIMEDIA,&mut p)};
        Com::exact(hr,p).ok_or(if hr<0{hr}else{E_FAIL})
    }
    fn default_render(&self) -> Option<Com<DeviceVtbl>> {
        self.default_flow(E_RENDER).ok()
    }
}
impl Com<DeviceVtbl> {
    fn id(&self) -> Option<Box<[u16]>> {
        let mut p = null_mut();
        let hr = unsafe { (self.table().get_id)(self.raw(), &mut p) };
        if hr < 0 || p.is_null() {
            return None;
        }
        let owned = Id(p);
        let mut data = Vec::new();
        // The API contract supplies a NUL-terminated COM-owned ID. Bound input
        // length; never interpret it as a path or issue GetDevice on that text.
        for n in 0..ID_LIMIT {
            let ch = unsafe { *owned.0.add(n) };
            if ch == 0 {
                return (!data.is_empty()).then(|| data.into_boxed_slice());
            }
            data.push(ch);
        }
        None
    }
    fn endpoint(&self) -> Option<Com<VolumeVtbl>> {
        let mut p = null_mut();
        let hr = unsafe {
            (self.table().activate)(
                self.raw(),
                &IID_VOLUME,
                CLSCTX_INPROC_SERVER,
                null(),
                &mut p,
            )
        };
        Com::exact(hr, p)
    }
}
impl Com<VolumeVtbl> {
    fn state(&self) -> Option<State> {
        let mut level = f32::NAN;
        let mut muted = -1;
        if unsafe { (self.table().get_scalar)(self.raw(), &mut level) } < 0
            || unsafe { (self.table().get_mute)(self.raw(), &mut muted) } < 0
        {
            return None;
        }
        State::new(level, muted != 0)
    }
    fn write(&self, change: Change) -> bool {
        // No setting other than the chosen field is written. One call only.
        unsafe {
            match change {
                Change::Level(level) if level.is_finite() && (0.0..=1.0).contains(&level) => {
                    (self.table().set_scalar)(self.raw(), level, &EVENT_CONTEXT) >= 0
                }
                Change::Mute(muted) => {
                    (self.table().set_mute)(self.raw(), i32::from(muted), &EVENT_CONTEXT) >= 0
                }
                _ => false,
            }
        }
    }
}
struct Current {
    endpoint: Com<VolumeVtbl>,
    _device: Com<DeviceVtbl>,
    enumerator: Com<EnumeratorVtbl>,
    id: Box<[u16]>,
    // Drop references before ending the current thread's COM apartment.
    _apartment: Apartment,
}
impl Current {
    fn open() -> Option<Self> {
        let apartment = Apartment::open()?;
        let enumerator = Com::<EnumeratorVtbl>::new()?;
        let device = enumerator.default_render()?;
        let id = device.id()?;
        let endpoint = device.endpoint()?;
        Some(Self {
            endpoint,
            _device: device,
            enumerator,
            id,
            _apartment: apartment,
        })
    }
    fn still_default(&self) -> bool {
        self.enumerator
            .default_render()
            .and_then(|dev| dev.id())
            .is_some_and(|id| id == self.id)
    }
    fn snapshot(&self) -> Option<Snapshot> {
        let state = self.endpoint.state()?;
        self.still_default().then(|| Snapshot {
            endpoint: self.id.clone(),
            state,
        })
    }
}
pub(super) fn query() -> Option<Snapshot> {
    #[cfg(test)]
    if let Some(result) = fake::query() {
        return result;
    }
    Current::open()?.snapshot()
}
/// Read the default multimedia capture endpoint mute bit. This opens no stream,
/// requests no permission, enumerates no other device, and writes no setting.
fn capture_error(hr:Hr)->crate::island_system_status::CaptureEndpoint {
    use crate::island_system_status::CaptureEndpoint as State;
    if hr==E_NOTFOUND {State::NoDefaultEndpoint}else{State::Unavailable}
}
fn capture_result(hr:Hr,muted:i32,same_default:bool)->crate::island_system_status::CaptureEndpoint {
    use crate::island_system_status::CaptureEndpoint as State;
    if hr<0 || !same_default {State::Unavailable}else if muted==0{State::Unmuted}else{State::Muted}
}
fn capture_mute_status()->crate::island_system_status::CaptureEndpoint {
    use crate::island_system_status::CaptureEndpoint as State;
    let Some(_apartment)=Apartment::open() else{return State::Unavailable};
    let Some(enumerator)=Com::<EnumeratorVtbl>::new() else{return State::Unavailable};
    let device=match enumerator.default_flow(E_CAPTURE){
        Ok(device)=>device,
        Err(hr)=>return capture_error(hr),
    };
    // The identifier stays ephemeral and never leaves this exact endpoint fence.
    let Some(id)=device.id() else{return State::Unavailable};
    let Some(endpoint)=device.endpoint() else{return State::Unavailable};
    let mut muted=0i32;
    let hr=unsafe{(endpoint.table().get_mute)(endpoint.raw(),&mut muted)};
    if hr<0{return capture_result(hr,muted,false);}
    let same=enumerator.default_flow(E_CAPTURE).ok().and_then(|next|next.id()).as_deref()==Some(id.as_ref());
    capture_result(hr,muted,same)
}
/// Existing output query reused, with its identity fence and no setter call.
pub(crate) fn system_audio_status()->(crate::island_system_status::CaptureEndpoint,crate::island_system_status::OutputEndpoint) {
    use crate::island_system_status::OutputEndpoint as Output;
    let capture=capture_mute_status();
    let output=query().map_or(Output::Unavailable,|value|Output::Available{percent:value.state.display_percent() as u8,muted:value.state.muted()});
    (capture,output)
}
pub(super) fn apply(expected: &Snapshot, command: Command, valid: impl Fn() -> bool) -> Outcome {
    if !valid() {
        return Outcome::Stale;
    }
    #[cfg(test)]
    if let Some(outcome) = fake::apply(expected, command, &valid) {
        return outcome;
    }
    let Some(current) = Current::open() else {
        return Outcome::Unavailable;
    };
    let Some(snapshot) = current.snapshot() else {
        return Outcome::Unavailable;
    };
    let change = match volume::plan(expected, &snapshot, command) {
        Ok(change) => change,
        Err(e) => return e,
    };
    // Revalidate the exact default, user-visible state, and owning UI after
    // all potentially reentrant COM calls, immediately before the single write.
    // Core Audio has no atomic compare-and-set/default+state transaction.
    // Any final race still targets this exact held endpoint, never a new one.
    if current.endpoint.state() != Some(expected.state) || !current.still_default() || !valid() {
        return Outcome::Stale;
    }
    if !current.endpoint.write(change) {
        return Outcome::Unconfirmed;
    }
    match current.snapshot() {
        Some(after) if valid() && command.confirms(expected.state, after.state) => {
            Outcome::Applied(after.state)
        }
        _ => Outcome::Unconfirmed,
    }
}

// The test seam exists only in cfg(test), only for the calling hosted test thread.
#[cfg(test)]
pub(super) mod fake {
    use super::*;
    use std::cell::RefCell;
    #[derive(Clone)]
    struct Fixture {
        state: Option<Snapshot>,
        queries: u32,
        writes: u32,
    }
    thread_local! {static ACTIVE:RefCell<Option<Fixture>>=const{RefCell::new(None)};}
    pub(in crate::tray::island) struct Scope;
    impl Scope {
        pub(in crate::tray::island) fn install(state: Option<Snapshot>) -> Self {
            ACTIVE.with(|cell| {
                assert!(
                    cell.replace(Some(Fixture {
                        state,
                        queries: 0,
                        writes: 0
                    }))
                    .is_none()
                )
            });
            Self
        }
        pub(in crate::tray::island) fn replace(&self, state: Option<Snapshot>) {
            ACTIVE.with(|c| c.borrow_mut().as_mut().unwrap().state = state)
        }
        pub(in crate::tray::island) fn counts(&self) -> (u32, u32) {
            ACTIVE.with(|c| {
                let v = c.borrow();
                let f = v.as_ref().unwrap();
                (f.queries, f.writes)
            })
        }
    }
    impl Drop for Scope {
        fn drop(&mut self) {
            ACTIVE.with(|cell| cell.replace(None));
        }
    }
    pub(super) fn query() -> Option<Option<Snapshot>> {
        ACTIVE.with(|cell| {
            cell.borrow_mut().as_mut().map(|f| {
                f.queries += 1;
                f.state.clone()
            })
        })
    }
    pub(super) fn apply(
        expected: &Snapshot,
        command: Command,
        valid: impl Fn() -> bool,
    ) -> Option<Outcome> {
        ACTIVE.with(|cell| {
            cell.borrow_mut().as_mut().map(|f| {
                let Some(state) = &mut f.state else {
                    return Outcome::Unavailable;
                };
                let change = match volume::plan(expected, state, command) {
                    Ok(c) => c,
                    Err(e) => return e,
                };
                if !valid() {
                    return Outcome::Stale;
                }
                let old = state.state;
                state.state = match change {
                    Change::Level(n) => State::new(n, old.muted()).unwrap(),
                    Change::Mute(v) => State::new(old.level(), v).unwrap(),
                };
                f.writes += 1;
                Outcome::Applied(state.state)
            })
        })
    }
}

#[cfg(test)]
mod hosted {
    use super::*;
    #[test]
    fn capture_result_never_treats_failure_or_stale_endpoint_as_mute_state() {
        use crate::island_system_status::CaptureEndpoint as State;
        assert_eq!(capture_error(E_NOTFOUND),State::NoDefaultEndpoint);
        assert_eq!(capture_error(E_FAIL),State::Unavailable);
        assert_eq!(capture_result(0,1,true),State::Muted);
        assert_eq!(capture_result(0,0,true),State::Unmuted);
        assert_eq!(capture_result(0,1,false),State::Unavailable);
        assert_eq!(capture_result(E_FAIL,0,true),State::Unavailable);
    }
    #[test]
    fn volume_vtable_slots_match_sdk() {
        use std::mem::{offset_of, size_of};
        let p = size_of::<Raw>();
        assert_eq!(size_of::<Guid>(), 16);
        assert_eq!(offset_of!(Unknown, release), 2 * p);
        assert_eq!(offset_of!(EnumeratorVtbl, default_endpoint), 4 * p);
        assert_eq!(offset_of!(DeviceVtbl, activate), 3 * p);
        assert_eq!(offset_of!(DeviceVtbl, get_id), 5 * p);
        assert_eq!(offset_of!(VolumeVtbl, set_scalar), 7 * p);
        assert_eq!(offset_of!(VolumeVtbl, get_scalar), 9 * p);
        assert_eq!(offset_of!(VolumeVtbl, set_mute), 14 * p);
        assert_eq!(offset_of!(VolumeVtbl, get_mute), 15 * p);
    }
    #[test]
    #[ignore = "explicit hosted disposable Windows endpoint only"]
    fn native_volume_hosted_default_query_restore() {
        assert_eq!(
            std::env::var("RUNNER_ENVIRONMENT").as_deref(),
            Ok("github-hosted")
        );
        assert_eq!(std::env::var("GITHUB_ACTIONS").as_deref(), Ok("true"));
        assert_eq!(
            std::env::var("NEXORA_ISLAND_HOSTED_VOLUME").as_deref(),
            Ok("1")
        );
        // Test guard owns the *original* interface. Never restore through a
        // new default endpoint. No audio streams or source opened by this test.
        let Some(current) = Current::open() else {
            println!("NEXORA_VOLUME_ACTUAL_NOT_RUN=no_render_endpoint_or_core_audio_unavailable");
            return;
        };
        let Some(baseline) = current.snapshot() else {
            println!("NEXORA_VOLUME_ACTUAL_NOT_RUN=endpoint_not_stable");
            return;
        };
        println!(
            "NEXORA_VOLUME_ACTUAL_QUERY=PASS;scalar={};muted={}",
            baseline.state.level(),
            baseline.state.muted()
        );
        let Some(command) = (if baseline.state.level() > 0.0 {
            Some(Command::Down)
        } else if !baseline.state.muted() {
            Some(Command::Mute)
        } else {
            None
        }) else {
            println!("NEXORA_VOLUME_ACTUAL_WRITE_NOT_RUN=zero_and_muted_no_safe_decrease");
            return;
        };
        struct Restore<'a> {
            current: &'a Current,
            original: State,
            command: Command,
            observed: Option<State>,
            armed: bool,
        }
        impl Restore<'_> {
            fn restore(&mut self) -> bool {
                if !self.armed {
                    return true;
                }
                self.armed = false; // no retry, including from Drop
                let Some(now) = self.current.endpoint.state() else {
                    return false;
                };
                if now == self.original {
                    return true;
                }
                // Unrecognized external state wins; don't overwrite a different
                // field or retarget another endpoint merely to make QA green.
                if self.observed != Some(now) || !self.command.confirms(self.original, now) {
                    return false;
                }
                let change = match self.command {
                    Command::Up | Command::Down => Change::Level(self.original.level()),
                    Command::Mute | Command::Unmute => Change::Mute(self.original.muted()),
                };
                self.current.endpoint.write(change)
                    && self.current.endpoint.state() == Some(self.original)
            }
        }
        impl Drop for Restore<'_> {
            fn drop(&mut self) {
                if self.armed && !self.restore() {
                    eprintln!("NEXORA_VOLUME_ACTUAL_CLEANUP_UNCONFIRMED");
                }
            }
        }
        let mut restore = Restore {
            current: &current,
            original: baseline.state,
            command,
            observed: None,
            armed: true,
        };
        let outcome = apply(&baseline, command, || true);
        let after = current.endpoint.state();
        // Production Stale/Unavailable outcomes are entirely pre-write. Do
        // not restore someone else's newer value in that case.
        if matches!(outcome, Outcome::Stale | Outcome::Unavailable) {
            restore.armed = false;
            println!(
                "NEXORA_VOLUME_ACTUAL_WRITE_NOT_RUN=endpoint_changed_or_unavailable_before_write"
            );
            return;
        }
        restore.observed = after;
        // Always verify exact baseline restoration even for an unconfirmed setter.
        assert!(
            restore.restore(),
            "hosted endpoint baseline restore not confirmed"
        );
        assert_eq!(current.endpoint.state(), Some(baseline.state));
        match outcome {
            Outcome::Applied(state) if after == Some(state) => {
                println!(
                    "NEXORA_VOLUME_ACTUAL_WRITE=PASS;baseline_restored=true;source_audio=NOT_RUN;physical=NOT_RUN"
                );
            }
            _ if after == Some(baseline.state) => println!(
                "NEXORA_VOLUME_ACTUAL_WRITE_NOT_RUN=endpoint_declined_or_no_effect;baseline_restored=true"
            ),
            _ => panic!(
                "endpoint changed without a confirmed production transaction; baseline restored"
            ),
        }
    }
}
