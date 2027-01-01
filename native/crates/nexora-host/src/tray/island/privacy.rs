//! Session-scoped observation of Windows capture *metadata*. No stream, samples,
//! endpoint meter, volume changes, clipboard, shell, network, or process memory.
//! The worker owns all COM interfaces; a wedged driver cannot spawn replacement
//! workers. Disabling drops the receiver immediately, without blocking the HWND.
use std::{
    collections::HashMap,
    hash::{DefaultHasher, Hash, Hasher},
    sync::{
        Arc, Mutex,
        atomic::{AtomicBool, AtomicU64, Ordering},
        mpsc::{self, Receiver, SyncSender},
    },
    time::{Duration, Instant},
};
use windows::{
    Win32::{
        Foundation::{CloseHandle, FILETIME, HANDLE, WAIT_TIMEOUT},
        Media::Audio::*,
        System::{
            Com::{
                CLSCTX_INPROC_SERVER, COINIT_MULTITHREADED, CoCreateInstance, CoInitializeEx,
                CoTaskMemFree, CoUninitialize,
            },
            Threading::{
                GetProcessTimes, OpenProcess, PROCESS_NAME_FORMAT,
                PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SYNCHRONIZE, QueryFullProcessImageNameW,
                WaitForSingleObject,
            },
        },
    },
    core::{GUID, Interface, PCWSTR, PWSTR, Ref, Result as WinResult, implement},
};
pub(super) const TICK: usize = 0x4926;
const MAX_ENDPOINTS: u32 = 8;
const MAX_SESSIONS: usize = 64;
const MAX_BINDINGS: usize = 256;
const TTL: Duration = Duration::from_secs(4);
pub(super) const LEASE: Duration = Duration::from_secs(600);
static ACTIVE: AtomicBool = AtomicBool::new(false);
#[derive(Clone, Default, PartialEq, Eq)]
pub(super) enum View {
    #[default]
    Off,
    Unavailable,
    Observed,
    Active(Vec<String>, bool),
}
impl View {
    pub fn name(&self) -> Option<&str> {
        if let Self::Active(rows, ..) = self {
            rows.first().map(String::as_str)
        } else {
            None
        }
    }
    pub fn count(&self) -> usize {
        if let Self::Active(rows, ..) = self {
            rows.len()
        } else {
            0
        }
    }
}
struct Signal {
    stop: AtomicBool,
    done: AtomicBool,
    until: Instant,
    epoch: AtomicU64,
    wake: SyncSender<()>,
}
impl Signal {
    fn allowed(&self) -> bool {
        !self.stop.load(Ordering::Acquire) && Instant::now() < self.until
    }
    fn invalidate(&self) {
        self.epoch.fetch_add(1, Ordering::AcqRel);
        let _ = self.wake.try_send(());
    }
}
#[implement(IAudioSessionNotification, IAudioSessionEvents)]
struct Watch(Arc<Signal>);
impl IAudioSessionNotification_Impl for Watch_Impl {
    fn OnSessionCreated(&self, _: Ref<'_, IAudioSessionControl>) -> WinResult<()> {
        self.0.invalidate();
        Ok(())
    }
}
impl IAudioSessionEvents_Impl for Watch_Impl {
    fn OnStateChanged(&self, _: AudioSessionState) -> WinResult<()> {
        self.0.invalidate();
        Ok(())
    }
    fn OnSessionDisconnected(&self, _: AudioSessionDisconnectReason) -> WinResult<()> {
        self.0.invalidate();
        Ok(())
    }
    // No app-provided names, icon paths, or volume data are consumed by callbacks.
    fn OnDisplayNameChanged(&self, _: &PCWSTR, _: *const GUID) -> WinResult<()> {
        Ok(())
    }
    fn OnIconPathChanged(&self, _: &PCWSTR, _: *const GUID) -> WinResult<()> {
        Ok(())
    }
    fn OnSimpleVolumeChanged(
        &self,
        _: f32,
        _: windows::core::BOOL,
        _: *const GUID,
    ) -> WinResult<()> {
        Ok(())
    }
    fn OnChannelVolumeChanged(
        &self,
        _: u32,
        _: *const f32,
        _: u32,
        _: *const GUID,
    ) -> WinResult<()> {
        Ok(())
    }
    fn OnGroupingParamChanged(&self, _: *const GUID, _: *const GUID) -> WinResult<()> {
        Ok(())
    }
}
struct Registration {
    managers: Vec<IAudioSessionManager2>,
    sessions: Vec<IAudioSessionControl>,
    created: IAudioSessionNotification,
    changed: IAudioSessionEvents,
}
impl Drop for Registration {
    fn drop(&mut self) {
        unsafe {
            for s in &self.sessions {
                let _ = s.UnregisterAudioSessionNotification(&self.changed);
            }
            for m in &self.managers {
                let _ = m.UnregisterSessionNotification(&self.created);
            }
        }
    }
}
struct Handle(HANDLE);
impl Drop for Handle {
    fn drop(&mut self) {
        unsafe {
            let _ = CloseHandle(self.0);
        }
    }
}
struct ComMem(PWSTR);
impl Drop for ComMem {
    fn drop(&mut self) {
        unsafe {
            CoTaskMemFree(Some(self.0.0.cast()));
        }
    }
}
fn instance(c: &IAudioSessionControl2) -> Option<u64> {
    unsafe {
        let p = ComMem(c.GetSessionInstanceIdentifier().ok()?);
        if p.0.is_null() {
            return None;
        }
        let mut h = DefaultHasher::new();
        // Only a bounded, opaque identifier hash survives this iteration.
        for i in 0..1024 {
            let ch = *p.0.0.add(i);
            if ch == 0 {
                return (i != 0).then(|| h.finish());
            }
            ch.hash(&mut h);
        }
        None
    }
}
fn pid(c: &IAudioSessionControl2) -> Option<u32> {
    unsafe {
        let mut n = 0;
        let hr = (Interface::vtable(c).GetProcessId)(Interface::as_raw(c), &mut n);
        // The generated Result<u32> accessor would normalize a *positive* HRESULT.
        // AUDCLNT_S_NO_SINGLE_PROCESS is not an attributable PID.
        exact_pid(hr.0, n)
    }
}
fn exact_pid(hr: i32, n: u32) -> Option<u32> {
    (hr == 0 && n != 0).then_some(n)
}
#[derive(Clone, Copy, PartialEq, Eq, Hash)]
struct Key(u32, u64);
fn bind(known: &mut HashMap<u64, Key>, instance: u64, k: Key) -> bool {
    if let Some(old) = known.get(&instance) {
        return *old == k;
    }
    if known.len() >= MAX_BINDINGS {
        return false;
    }
    known.insert(instance, k);
    true
}
fn basename(path: &[u16]) -> Option<String> {
    let tail = path.rsplit(|x| *x == 92 || *x == 47).next()?;
    if tail.is_empty() || tail.len() > 64 {
        return None;
    }
    let name = String::from_utf16(tail).ok()?;
    // Display a process basename, never an asserted publisher or browser tab.
    if !name.to_ascii_lowercase().ends_with(".exe")
        || !name
            .chars()
            .all(|c| c.is_alphanumeric() || " ._-()".contains(c))
    {
        return None;
    }
    Some(name)
}
fn identity(
    signal: &Signal,
    c: &IAudioSessionControl,
    known: &mut HashMap<u64, Key>,
) -> Option<(Key, String)> {
    unsafe {
        if !signal.allowed() {
            return None;
        }
        let c2 = c.cast::<IAudioSessionControl2>().ok()?;
        let n = pid(&c2)?;
        let id = instance(&c2)?;
        if !signal.allowed() {
            return None;
        }
        let h = Handle(
            OpenProcess(
                PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SYNCHRONIZE,
                false,
                n,
            )
            .ok()?,
        );
        let (mut birth, mut exit, mut kernel, mut user) = (
            FILETIME::default(),
            FILETIME::default(),
            FILETIME::default(),
            FILETIME::default(),
        );
        GetProcessTimes(h.0, &mut birth, &mut exit, &mut kernel, &mut user).ok()?;
        let key = Key(
            n,
            (u64::from(birth.dwHighDateTime) << 32) | u64::from(birth.dwLowDateTime),
        );
        if key.1 == 0 {
            return None;
        }
        let mut buf = [0u16; 1024];
        let mut len = buf.len() as u32;
        if !signal.allowed() {
            return None;
        }
        QueryFullProcessImageNameW(
            h.0,
            PROCESS_NAME_FORMAT(0),
            PWSTR(buf.as_mut_ptr()),
            &mut len,
        )
        .ok()?;
        let label = basename(buf.get(..len as usize)?)?;
        if !signal.allowed()
            || pid(&c2) != Some(n)
            || c.GetState().ok()? != AudioSessionStateActive
            || WaitForSingleObject(h.0, 0) != WAIT_TIMEOUT
            || !bind(known, id, key)
        {
            return None;
        }
        Some((key, label))
    }
}
// PKEY_AudioEndpoint_FormFactor is VT_UI4. eCapture by itself also includes
// line-in, SPDIF and virtual inputs. Unknown classifications are not a mic.
fn mic_form(n: u32) -> Option<bool> {
    match n {
        4..=6 => Some(true),
        1..=3 | 8 | 9 => Some(false),
        _ => None,
    }
}
fn is_mic(device: &IMMDevice) -> Option<bool> {
    unsafe {
        use windows::Win32::System::{
            Com::{STGM_READ, StructuredStorage::PropVariantClear},
            Variant::VT_UI4,
        };
        let props = device.OpenPropertyStore(STGM_READ).ok()?;
        let mut val = props.GetValue(&PKEY_AudioEndpoint_FormFactor).ok()?;
        let raw = &val.Anonymous.Anonymous;
        let result = if raw.vt == VT_UI4 {
            mic_form(raw.Anonymous.ulVal)
        } else {
            None
        };
        let _ = PropVariantClear(&mut val);
        result
    }
}
// A failed identity lookup is NOT evidence that the previously active session
// is still active. Drivers can stop the stream or invalidate the device between calls.
#[derive(Debug, PartialEq, Eq)]
enum FinalActivity<T> {
    Known(T),
    Anonymous,
    Inactive,
    Indeterminate,
}
fn final_activity<T>(identity: Option<T>, last: Option<AudioSessionState>) -> FinalActivity<T> {
    match last {
        Some(s) if s == AudioSessionStateActive => {
            identity.map_or(FinalActivity::Anonymous, FinalActivity::Known)
        }
        Some(s) if s == AudioSessionStateInactive || s == AudioSessionStateExpired => {
            FinalActivity::Inactive
        }
        _ => FinalActivity::Indeterminate,
    }
}
struct Batch {
    view: View,
    _subscriptions: Registration,
}
fn snapshot(signal: &Arc<Signal>, known: &mut HashMap<u64, Key>) -> Option<Batch> {
    unsafe {
        if !signal.allowed() {
            return None;
        }
        let e: IMMDeviceEnumerator =
            CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_INPROC_SERVER).ok()?;
        let devices = e.EnumAudioEndpoints(eCapture, DEVICE_STATE_ACTIVE).ok()?;
        let count = devices.GetCount().ok()?;
        if count == 0 {
            return None;
        }
        let created: IAudioSessionNotification = Watch(signal.clone()).into();
        let changed = created.cast().ok()?;
        let mut reg = Registration {
            managers: vec![],
            sessions: vec![],
            created,
            changed,
        };
        let mut ids = HashMap::<Key, String>::new();
        let mut anonymous = false;
        let mut incomplete = count > MAX_ENDPOINTS;
        let mut microphone_seen = false;
        let mut visited = 0usize;
        for i in 0..count.min(MAX_ENDPOINTS) {
            if !signal.allowed() {
                return None;
            }
            let Ok(dev) = devices.Item(i) else {
                incomplete = true;
                continue;
            };
            match is_mic(&dev) {
                Some(true) => microphone_seen = true,
                Some(false) => continue,
                None => {
                    incomplete = true;
                    continue;
                }
            }
            if !signal.allowed() {
                return None;
            }
            let Ok(m) = dev.Activate::<IAudioSessionManager2>(CLSCTX_INPROC_SERVER, None) else {
                incomplete = true;
                continue;
            };
            if m.RegisterSessionNotification(&reg.created).is_err() {
                incomplete = true;
                continue;
            }
            reg.managers.push(m.clone());
            let Ok(list) = m.GetSessionEnumerator() else {
                incomplete = true;
                continue;
            };
            let Ok(total) = list.GetCount() else {
                incomplete = true;
                continue;
            };
            if total < 0 {
                incomplete = true;
                continue;
            }
            let budget = MAX_SESSIONS - visited;
            if total as usize > budget {
                incomplete = true
            }
            let take = total.min(budget as i32);
            visited += take as usize;
            for n in 0..take {
                if !signal.allowed() {
                    return None;
                }
                let Ok(c) = list.GetSession(n) else {
                    incomplete = true;
                    continue;
                };
                if c.RegisterAudioSessionNotification(&reg.changed).is_err() {
                    incomplete = true;
                    continue;
                }
                reg.sessions.push(c.clone());
                match c.GetState() {
                    Ok(s) if s == AudioSessionStateActive => {
                        let found = identity(signal, &c, known);
                        if !signal.allowed() {
                            return None;
                        }
                        match final_activity(found, c.GetState().ok()) {
                            FinalActivity::Known((k, label)) => {
                                ids.insert(k, label);
                            }
                            FinalActivity::Anonymous => anonymous = true,
                            FinalActivity::Inactive => {}
                            FinalActivity::Indeterminate => incomplete = true,
                        }
                    }
                    Ok(s) if s == AudioSessionStateInactive || s == AudioSessionStateExpired => {}
                    _ => incomplete = true,
                }
            }
        }
        let view = observation(
            ids.into_values().collect(),
            anonymous,
            incomplete || !microphone_seen,
        );
        Some(Batch {
            view,
            _subscriptions: reg,
        })
    }
}
fn observation(mut names: Vec<String>, anonymous: bool, incomplete: bool) -> View {
    names.sort();
    names.dedup();
    if anonymous {
        names.push("Источник не установлен".into());
    }
    if !names.is_empty() {
        View::Active(names, incomplete)
    } else if incomplete {
        View::Unavailable
    } else {
        View::Observed
    }
}
type Mail = Arc<Mutex<Option<(Instant, u64, View)>>>;
pub(super) struct Client {
    signal: Arc<Signal>,
    mail: Mail,
}
impl Client {
    pub fn open() -> Option<Self> {
        if ACTIVE
            .compare_exchange(false, true, Ordering::AcqRel, Ordering::Acquire)
            .is_err()
        {
            return None;
        }
        let until = Instant::now() + LEASE;
        let (signal, rx) = Self::channel(until);
        let mail: Mail = Default::default();
        let (s, m) = (signal.clone(), mail.clone());
        if std::thread::Builder::new()
            .name("NexoraCaptureMetadata".into())
            .spawn(move || {
                struct Release<'a>(&'a Signal);
                impl Drop for Release<'_> {
                    fn drop(&mut self) {
                        self.0.done.store(true, Ordering::Release);
                        self.0.invalidate();
                        ACTIVE.store(false, Ordering::Release);
                    }
                }
                let _release = Release(&s);
                worker(&s, &m, rx);
            })
            .is_err()
        {
            ACTIVE.store(false, Ordering::Release);
            return None;
        }
        Some(Self { signal, mail })
    }
    fn channel(until: Instant) -> (Arc<Signal>, Receiver<()>) {
        let (tx, rx) = mpsc::sync_channel(1);
        (
            Arc::new(Signal {
                stop: AtomicBool::new(false),
                done: AtomicBool::new(false),
                until,
                epoch: AtomicU64::new(0),
                wake: tx,
            }),
            rx,
        )
    }
    #[cfg(test)]
    pub(super) fn fixture(view: View, until: Instant) -> Self {
        let (signal, _) = Self::channel(until);
        Self {
            signal,
            mail: Arc::new(Mutex::new(Some((Instant::now(), 0, view)))),
        }
    }
    pub fn expired(&self) -> bool {
        Instant::now() >= self.signal.until
    }
    pub fn read(&self) -> View {
        let epoch = self.signal.epoch.load(Ordering::Acquire);
        if self.expired() || self.signal.stop.load(Ordering::Acquire) {
            return View::Off;
        }
        if self.signal.done.load(Ordering::Acquire) {
            return View::Unavailable;
        }
        self.mail
            .try_lock()
            .ok()
            .and_then(|m| {
                m.as_ref()
                    .filter(|(at, g, _)| *g == epoch && at.elapsed() <= TTL)
                    .map(|(_, _, v)| v.clone())
            })
            .unwrap_or(View::Unavailable)
    }
}
impl Drop for Client {
    fn drop(&mut self) {
        self.signal.stop.store(true, Ordering::Release);
        self.signal.invalidate();
        if let Ok(mut m) = self.mail.try_lock() {
            *m = None
        }
    }
}
fn worker(s: &Arc<Signal>, m: &Mail, rx: Receiver<()>) {
    if unsafe { CoInitializeEx(None, COINIT_MULTITHREADED) }.is_err() {
        return;
    }
    struct Com;
    impl Drop for Com {
        fn drop(&mut self) {
            unsafe { CoUninitialize() }
        }
    }
    let _com = Com;
    let mut known = HashMap::new();
    observe_loop(s, m, rx, || {
        let b = snapshot(s, &mut known);
        (b.as_ref().map_or(View::Unavailable, |b| b.view.clone()), b)
    });
}
fn observe_loop<T>(s: &Signal, m: &Mail, rx: Receiver<()>, mut scan: impl FnMut() -> (View, T)) {
    while s.allowed() {
        let started = Instant::now();
        let epoch = s.epoch.load(Ordering::Acquire);
        let (view, batch) = scan();
        if s.allowed()
            && s.epoch.load(Ordering::Acquire) == epoch
            && started.elapsed() < TTL
            && let Ok(mut slot) = m.lock()
        {
            *slot = Some((started, epoch, view));
        }
        // Reconcile topology (including endpoint/service changes) even with no
        // callback. Coalesce bursty notifications and never queue more than one.
        let _ = rx.recv_timeout(
            Duration::from_secs(2).min(s.until.saturating_duration_since(Instant::now())),
        );
        drop(batch);
        if s.allowed() {
            std::thread::sleep(
                Duration::from_millis(160)
                    .saturating_sub(started.elapsed())
                    .min(s.until.saturating_duration_since(Instant::now())),
            );
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn capture_rechecks_activity_even_when_identity_is_unknown() {
        for id in [None, Some(17)] {
            assert_eq!(
                final_activity(id, Some(AudioSessionStateInactive)),
                FinalActivity::Inactive
            );
            assert_eq!(
                final_activity(id, Some(AudioSessionStateExpired)),
                FinalActivity::Inactive
            );
            assert_eq!(final_activity(id, None), FinalActivity::Indeterminate);
        }
        assert_eq!(
            final_activity(None::<u32>, Some(AudioSessionStateActive)),
            FinalActivity::Anonymous
        );
        assert_eq!(
            final_activity(Some(17), Some(AudioSessionStateActive)),
            FinalActivity::Known(17)
        );
    }
    #[test]
    fn capture_inputs_do_not_all_mean_microphone() {
        for n in [Microphone.0, Headset.0, Handset.0] {
            assert_eq!(mic_form(n as u32), Some(true));
        }
        for n in [LineLevel.0, SPDIF.0, DigitalAudioDisplayDevice.0] {
            assert_eq!(mic_form(n as u32), Some(false));
        }
        for n in [RemoteNetworkDevice.0, UnknownFormFactor.0, 99] {
            assert_eq!(mic_form(n as u32), None);
        }
    }
    #[test]
    fn session_scope_is_not_an_app_identity() {
        assert_eq!(exact_pid(0x0889000d, 88), None);
        assert_eq!(exact_pid(-1, 2), None);
        assert_eq!(exact_pid(0, 0), None);
        assert_eq!(exact_pid(0, 32), Some(32));
    }
    #[test]
    fn reuse_cannot_relabel_a_session() {
        let mut m = HashMap::new();
        assert!(bind(&mut m, 8, Key(12, 7)));
        assert!(!bind(&mut m, 8, Key(12, 9)));
        assert!(!bind(&mut m, 8, Key(13, 7)));
        for i in 9..9 + MAX_BINDINGS as u64 {
            let _ = bind(&mut m, i, Key(i as u32, 2));
        }
        assert_eq!(m.len(), MAX_BINDINGS);
        assert!(!bind(&mut m, 10000, Key(3, 2)));
    }
    #[test]
    fn paths_are_not_display_names() {
        let b = |s: &str| basename(&s.encode_utf16().collect::<Vec<_>>());
        assert_eq!(b(r"C:\private\demo.exe").as_deref(), Some("demo.exe"));
        assert!(b("bad\u{202e}exe.exe").is_none());
        assert!(b("x\n.exe").is_none());
        assert!(b("song.mp3").is_none());
    }
    #[test]
    fn incomplete_endpoint_does_not_hide_confirmed_sessions() {
        assert!(matches!(
            observation(vec![], false, true),
            View::Unavailable
        ));
        assert!(matches!(observation(vec![], false, false), View::Observed));
        assert!(
            matches!(observation(vec!["Demo.exe".into(),"Demo.exe".into()],false,true),View::Active(rows,true) if rows.len()==1)
        );
        assert!(
            matches!(observation(vec![],true,true),View::Active(rows,true) if rows[0]=="Источник не установлен")
        );
    }
    #[test]
    fn expired_or_invalidated_metadata_cannot_render() {
        let c = Client::fixture(
            View::Active(vec!["demo.exe".into()], false),
            Instant::now() + LEASE,
        );
        assert_eq!(c.read().name(), Some("demo.exe"));
        c.signal.invalidate();
        assert!(matches!(c.read(), View::Unavailable));
        c.mail.lock().unwrap().replace((
            Instant::now() - TTL - Duration::from_secs(1),
            1,
            View::Observed,
        ));
        assert!(matches!(c.read(), View::Unavailable));
        c.mail
            .lock()
            .unwrap()
            .replace((Instant::now(), 1, View::Observed));
        c.signal.done.store(true, Ordering::Release);
        assert!(matches!(c.read(), View::Unavailable));
    }
    #[test]
    fn short_lease_expires_without_ui_ticks_and_cannot_restart() {
        assert_eq!(LEASE.as_secs(), 600);
        let (s, rx) = Client::channel(Instant::now() + Duration::from_millis(150));
        let c = Client {
            signal: s.clone(),
            mail: Default::default(),
        };
        let mut samples = 0;
        observe_loop(&s, &c.mail, rx, || {
            samples += 1;
            (View::Observed, ())
        });
        assert_eq!(samples, 1);
        assert!(c.expired());
        assert!(matches!(c.read(), View::Off));
        s.invalidate();
        assert!(!s.allowed());
        assert!(matches!(c.read(), View::Off));
    }
}
