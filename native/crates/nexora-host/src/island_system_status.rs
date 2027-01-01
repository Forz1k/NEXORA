//! Read-only Home status seam. No desktop/UI mutation, socket, microphone stream,
//! permission request, remote Bluetooth discovery, background startup or history.
//! Caller may demand one bounded-rate sample only while a Home view is visible.
use nexora_telemetry::LocalLinks;
use std::sync::{
    atomic::{AtomicBool, Ordering},
    mpsc::{self, Receiver, TryRecvError},
};
use std::time::{Duration, Instant};

#[derive(Clone, Copy, Debug, Default, Eq, PartialEq)]
pub enum BluetoothAdapter {
    /// At least one local radio handle was returned by the documented enumeration.
    Enumerated,
    /// The local enumeration explicitly returned no more items. Not an Off switch.
    NotEnumerated,
    #[default]
    Unavailable,
}
#[derive(Clone, Copy, Debug, Default, Eq, PartialEq)]
pub enum CaptureEndpoint {
    /// Default multimedia capture endpoint's IAudioEndpointVolume mute bit.
    Muted,
    Unmuted,
    /// MMDevice returned E_NOTFOUND for this exact default role.
    NoDefaultEndpoint,
    #[default]
    Unavailable,
}
#[derive(Clone, Copy, Debug, Default, Eq, PartialEq)]
pub enum OutputEndpoint {
    Available {
        percent: u8,
        muted: bool,
    },
    #[default]
    Unavailable,
}
#[derive(Clone, Copy, Debug, Default, Eq, PartialEq)]
pub struct SystemStatus {
    pub links: LocalLinks,
    pub bluetooth: BluetoothAdapter,
    pub capture: CaptureEndpoint,
    pub output: OutputEndpoint,
}
impl BluetoothAdapter {
    pub const fn caption(self) -> &'static str {
        match self {
            Self::Enumerated => "Адаптер виден",
            Self::NotEnumerated => "Не найден",
            Self::Unavailable => "Нет данных",
        }
    }
}
impl CaptureEndpoint {
    pub const fn caption(self) -> &'static str {
        match self {
            Self::Muted => "Вход заглушён",
            Self::Unmuted => "Вход не заглушён",
            Self::NoDefaultEndpoint => "Нет входа по умолчанию",
            Self::Unavailable => "Нет данных",
        }
    }
}
pub const fn link_caption(value: nexora_telemetry::LocalLinkState) -> &'static str {
    use nexora_telemetry::LocalLinkState::*;
    match value {
        Active => "Локальная связь",
        Inactive => "Нет активной связи",
        NotEnumerated => "Не найден",
        Indeterminate | Unavailable => "Нет данных",
    }
}

/// Hosted/Windows real source. Uses the existing render/audio endpoint implementation.
/// Only the aggregate typed state crosses this boundary; no identifiers or paths.
pub fn collect() -> SystemStatus {
    #[cfg(windows)]
    {
        let links = nexora_telemetry::local_link_status();
        let bluetooth = bluetooth::availability();
        let (capture, output) = crate::tray::system_audio_status();
        SystemStatus {
            links,
            bluetooth,
            capture,
            output,
        }
    }
    #[cfg(not(windows))]
    SystemStatus::default()
}

const INTERVAL: Duration = Duration::from_secs(5);
const DEADLINE: Duration = Duration::from_secs(2);
const MAX_AGE: Duration = Duration::from_secs(8);
static BUSY: AtomicBool = AtomicBool::new(false);
struct BusyGuard;
impl Drop for BusyGuard {
    fn drop(&mut self) {
        BUSY.store(false, Ordering::Release);
    }
}
struct Pending {
    started: Instant,
    input: Receiver<(Instant, SystemStatus)>,
}

/// One current aggregate, one pending job, one global worker lease. The caller drives
/// this from a visible Home timer (e.g. 250–500ms while waiting); no internal poll thread.
/// Dropping/clearing the receiver suppresses late results. Windows API calls cannot be
/// forcibly interrupted safely, so a hung call keeps the sole BUSY lease and no second
/// worker is spawned. Do not construct this in a paint callback.
#[derive(Default)]
pub struct Sampler {
    latest: Option<(Instant, SystemStatus)>,
    pending: Option<Pending>,
    next_due: Option<Instant>,
}
impl Sampler {
    pub fn clear(&mut self) {
        self.latest = None;
        self.pending = None; /* Preserve the five-second admission interval across page/visibility churn. */
    }
    pub fn current(&self, now: Instant) -> Option<SystemStatus> {
        self.latest.and_then(|(at, value)| {
            now.checked_duration_since(at)
                .filter(|age| *age <= MAX_AGE)
                .map(|_| value)
        })
    }
    pub fn pending(&self) -> bool {
        self.pending.is_some()
    }
    /// Suggested one-shot visible timer interval. No timer is created by this module.
    pub fn next_delay(&self, now: Instant) -> Duration {
        if self.pending() {
            Duration::from_millis(250)
        } else {
            self.next_due.map_or(Duration::from_millis(20), |at| {
                at.saturating_duration_since(now)
                    .clamp(Duration::from_millis(20), INTERVAL)
            })
        }
    }
    /// Bounded demand; pass visible=false on hide/page exit/suspend/game and drop or
    /// clear on owner teardown. A failed or timed-out sample replaces any old value.
    pub fn refresh(&mut self, now: Instant, visible: bool) -> Option<SystemStatus> {
        self.refresh_with(now, visible, collect)
    }
    fn refresh_with(
        &mut self,
        now: Instant,
        visible: bool,
        source: fn() -> SystemStatus,
    ) -> Option<SystemStatus> {
        if !visible {
            self.clear();
            return None;
        }
        if let Some(p) = self.pending.as_ref() {
            let elapsed = now.saturating_duration_since(p.started);
            let result = p.input.try_recv();
            match result {
                Ok((finished, value)) => {
                    self.latest = (finished
                        .checked_duration_since(p.started)
                        .is_some_and(|age| age <= DEADLINE)
                        && now
                            .checked_duration_since(finished)
                            .is_some_and(|age| age <= MAX_AGE))
                    .then_some((finished, value));
                    self.pending = None;
                }
                Err(TryRecvError::Empty) if elapsed < DEADLINE => {}
                Err(_) => {
                    self.latest = None;
                    self.pending = None;
                }
            }
        }
        if self.current(now).is_none() {
            self.latest = None;
        }
        if self.pending.is_none() && self.next_due.is_none_or(|at| now >= at) {
            self.next_due = Some(now + INTERVAL);
            // This is a single bounded admission gate, even across views/instances.
            if BUSY
                .compare_exchange(false, true, Ordering::AcqRel, Ordering::Acquire)
                .is_ok()
            {
                let (send, input) = mpsc::sync_channel(1);
                let guard = BusyGuard;
                let result = std::thread::Builder::new()
                    .name("island-status-read".into())
                    .spawn(move || {
                        let _held = guard;
                        let value = source();
                        let _ = send.send((Instant::now(), value));
                    });
                if result.is_ok() {
                    self.pending = Some(Pending {
                        started: now,
                        input,
                    });
                } else {
                    self.latest = None;
                }
            } else {
                self.latest = None;
            }
        }
        self.current(now)
    }
}

#[cfg(windows)]
mod bluetooth {
    use super::BluetoothAdapter;
    use std::ffi::c_void;
    use std::ptr::null_mut;
    type Raw = *mut c_void;
    #[repr(C)]
    struct RadioParams {
        size: u32,
    }
    type FindFirst = unsafe extern "system" fn(*const RadioParams, *mut Raw) -> Raw;
    type FindClose = unsafe extern "system" fn(Raw) -> i32;
    const SEARCH_SYSTEM32: u32 = 0x800;
    const ERROR_NO_MORE_ITEMS: u32 = 259;
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn LoadLibraryExW(name: *const u16, file: Raw, flags: u32) -> Raw;
        fn GetProcAddress(module: Raw, name: *const u8) -> Raw;
        fn FreeLibrary(module: Raw) -> i32;
        fn CloseHandle(handle: Raw) -> i32;
        fn GetLastError() -> u32;
    }
    struct Module(Raw);
    impl Drop for Module {
        fn drop(&mut self) {
            unsafe { FreeLibrary(self.0) };
        }
    }
    pub(super) fn availability() -> BluetoothAdapter {
        // Classic local-radio enumeration is a documented desktop-client API; Server
        // may not ship it. Resolve only this system DLL and these two fixed exports.
        let name: Vec<u16> = "bthprops.cpl".encode_utf16().chain(Some(0)).collect();
        let raw = unsafe { LoadLibraryExW(name.as_ptr(), null_mut(), SEARCH_SYSTEM32) };
        if raw.is_null() {
            return BluetoothAdapter::Unavailable;
        }
        let module = Module(raw);
        let first = unsafe { GetProcAddress(module.0, c"BluetoothFindFirstRadio".as_ptr().cast()) };
        let close = unsafe { GetProcAddress(module.0, c"BluetoothFindRadioClose".as_ptr().cast()) };
        if first.is_null() || close.is_null() {
            return BluetoothAdapter::Unavailable;
        }
        // SAFETY: fixed names resolved from the documented System32 module and exact
        // SDK signatures. Module is kept until both handles have been closed.
        let first: FindFirst = unsafe { std::mem::transmute::<Raw, FindFirst>(first) };
        let close: FindClose = unsafe { std::mem::transmute::<Raw, FindClose>(close) };
        let params = RadioParams {
            size: std::mem::size_of::<RadioParams>() as u32,
        };
        let mut radio = null_mut();
        let found = unsafe { first(&params, &mut radio) };
        if found.is_null() {
            let code = unsafe { GetLastError() };
            return if code == ERROR_NO_MORE_ITEMS {
                BluetoothAdapter::NotEnumerated
            } else {
                BluetoothAdapter::Unavailable
            };
        }
        let radio_ok =
            !radio.is_null() && radio as isize != -1 && unsafe { CloseHandle(radio) } != 0;
        let found_ok = unsafe { close(found) } != 0;
        if radio_ok && found_ok {
            BluetoothAdapter::Enumerated
        } else {
            BluetoothAdapter::Unavailable
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::AtomicU32;
    static READS: AtomicU32 = AtomicU32::new(0);
    fn fixture() -> SystemStatus {
        READS.fetch_add(1, Ordering::Relaxed);
        SystemStatus {
            capture: CaptureEndpoint::Muted,
            ..Default::default()
        }
    }
    #[test]
    fn visible_demand_is_rate_limited_and_hidden_clears() {
        let mut s = Sampler::default();
        assert_eq!(s.refresh_with(Instant::now(), false, fixture), None);
        assert_eq!(READS.load(Ordering::Relaxed), 0);
        let now = Instant::now();
        assert_eq!(s.refresh_with(now, true, fixture), None);
        assert!(s.pending());
        assert_eq!(s.next_delay(now), Duration::from_millis(250));
        let limit = Instant::now() + Duration::from_secs(1);
        let value = loop {
            if let Some(v) = s.refresh_with(Instant::now(), true, fixture) {
                break v;
            }
            assert!(Instant::now() < limit);
            std::thread::sleep(Duration::from_millis(5));
        };
        assert_eq!(value.capture, CaptureEndpoint::Muted);
        for _ in 0..10 {
            assert_eq!(s.refresh_with(Instant::now(), true, fixture), Some(value));
        }
        assert_eq!(READS.load(Ordering::Relaxed), 1);
        assert_eq!(s.refresh_with(Instant::now(), false, fixture), None);
        assert_eq!(s.current(Instant::now()), None);
        assert!(!s.pending());
        assert_eq!(s.refresh_with(Instant::now(), true, fixture), None);
        assert!(!s.pending());
        assert_eq!(READS.load(Ordering::Relaxed), 1);
    }
    #[test]
    fn late_and_hidden_receipts_are_never_published() {
        let now = Instant::now();
        let started = now - Duration::from_secs(3);
        let (send, input) = mpsc::sync_channel(1);
        send.send((
            now,
            SystemStatus {
                capture: CaptureEndpoint::Muted,
                ..Default::default()
            },
        ))
        .unwrap();
        let mut s = Sampler {
            latest: Some((started, SystemStatus::default())),
            pending: Some(Pending { started, input }),
            next_due: Some(now + INTERVAL),
        };
        assert_eq!(s.refresh_with(now, true, fixture), None);
        assert!(!s.pending());
        let (send, input) = mpsc::sync_channel(1);
        s.pending = Some(Pending {
            started: now,
            input,
        });
        assert_eq!(s.refresh_with(now, false, fixture), None);
        assert!(send.send((now, SystemStatus::default())).is_err());
        assert_eq!(s.current(now), None);
        s.latest = Some((now - Duration::from_secs(9), SystemStatus::default()));
        assert_eq!(s.current(now), None);
    }
    #[test]
    fn labels_distinguish_unknown_and_absence_not_switches() {
        assert_ne!(
            BluetoothAdapter::Enumerated.caption(),
            BluetoothAdapter::NotEnumerated.caption()
        );
        assert_ne!(
            CaptureEndpoint::NoDefaultEndpoint.caption(),
            CaptureEndpoint::Muted.caption()
        );
        assert_eq!(
            link_caption(nexora_telemetry::LocalLinkState::Unavailable),
            "Нет данных"
        );
    }
    #[test]
    #[ignore = "explicit disposable hosted Windows read-only status probe only"]
    fn hosted_system_status_probe() {
        assert_eq!(std::env::var("GITHUB_ACTIONS").as_deref(), Ok("true"));
        assert_eq!(
            std::env::var("RUNNER_ENVIRONMENT").as_deref(),
            Ok("github-hosted")
        );
        assert_eq!(
            std::env::var("GITHUB_REPOSITORY").as_deref(),
            Ok("Forz1k/NEXORA")
        );
        assert!(matches!(
            std::env::var("GITHUB_REF").as_deref(),
            Ok("refs/heads/feature/island-system-status-v1"
                | "refs/heads/feature/island-system-ui-v1"
                | "refs/heads/integration/dynamic-island-2-p4-p5"
                | "refs/heads/integration/dynamic-island-2-p4-p5-toast-qa")
        ));
        assert_eq!(
            std::env::var("NEXORA_ISLAND_HOSTED_STATUS").as_deref(),
            Ok("1")
        );
        let started = Instant::now();
        let mut sampler = Sampler::default();
        let mut result = sampler.refresh(started, true);
        while result.is_none()
            && sampler.pending()
            && started.elapsed() < DEADLINE + Duration::from_millis(300)
        {
            std::thread::sleep(Duration::from_millis(20));
            result = sampler.refresh(Instant::now(), true);
        }
        // Only aggregate enum labels; no device IDs, addresses, audio data or names.
        if let Some(current) = result {
            println!(
                "NEXORA_ISLAND_STATUS=OBSERVED;ethernet={:?};wifi={:?};bluetooth={:?};capture={:?};output={:?};elapsed_ms={};network_traffic=NOT_SENT;recording=NOT_STARTED;settings_mutation=NONE",
                current.links.ethernet,
                current.links.wifi,
                current.bluetooth,
                current.capture,
                current.output,
                started.elapsed().as_millis()
            );
        } else {
            println!(
                "NEXORA_ISLAND_STATUS=UNAVAILABLE;worker_deadline_or_source_failure;network_traffic=NOT_SENT;recording=NOT_STARTED;settings_mutation=NONE"
            );
        }
        sampler.clear();
        assert!(sampler.current(Instant::now()).is_none());
    }
}
