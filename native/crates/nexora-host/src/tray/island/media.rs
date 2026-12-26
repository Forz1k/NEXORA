//! Opt-in Windows GSMTC adapter. All WinRT calls and subscription removal run on
//! a single bounded MTA worker; the tray never queries COM or waits on shutdown.
use super::{PostMessageW, Raw};
use crate::island_model::media::{Action, Request, Snapshot, display_text};
use std::sync::{
    Arc, Mutex,
    atomic::{AtomicBool, AtomicUsize, Ordering},
    mpsc::{self, Receiver, SyncSender},
};
use std::time::{Duration, Instant};
use windows::{
    Foundation::TypedEventHandler,
    Media::Control::{
        GlobalSystemMediaTransportControlsSession as Session,
        GlobalSystemMediaTransportControlsSessionManager as Manager,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus as Status,
    },
    Win32::System::WinRT::{RO_INIT_MULTITHREADED, RoInitialize, RoUninitialize},
    core::RuntimeType,
};
use windows_future::{AsyncStatus, IAsyncOperation};

pub(super) const UPDATED: u32 = 0x8000 + 0x14a;
static ACTIVE: AtomicBool = AtomicBool::new(false);
static NEXT_COOKIE: AtomicUsize = AtomicUsize::new(1);
const DEADLINE: Duration = Duration::from_secs(3);
const COALESCE: Duration = Duration::from_millis(200);

struct Mailbox {
    hwnd: usize,
    cookie: usize,
    queued: bool,
    snapshot: Snapshot,
    request: Option<Request>,
    busy: bool,
}
impl Mailbox {
    fn notify(&mut self) {
        if self.hwnd != 0 && !self.queued {
            self.queued = unsafe { PostMessageW(self.hwnd as Raw, UPDATED, self.cookie, 0) } != 0;
        }
    }
}
struct Signal {
    stop: AtomicBool,
    dirty: AtomicBool,
    wake: SyncSender<()>,
}
impl Signal {
    fn mark(&self) {
        self.dirty.store(true, Ordering::Release);
        let _ = self.wake.try_send(());
    }
    fn stopped(&self) -> bool {
        self.stop.load(Ordering::Acquire)
    }
}
pub(super) struct Client {
    signal: Arc<Signal>,
    mailbox: Arc<Mutex<Mailbox>>,
    pub cookie: usize,
}
impl Client {
    pub(super) fn open(hwnd: Raw) -> Option<Self> {
        // If a synchronously wedged OS COM call ignores cancellation, refuse additional
        // workers until it really exits. No waiting, unsafe thread termination or retry loop.
        if ACTIVE
            .compare_exchange(false, true, Ordering::AcqRel, Ordering::Relaxed)
            .is_err()
        {
            return None;
        }
        let cookie = NEXT_COOKIE.fetch_add(1, Ordering::Relaxed);
        let (tx, rx) = mpsc::sync_channel(1);
        let signal = Arc::new(Signal {
            stop: AtomicBool::new(false),
            dirty: AtomicBool::new(true),
            wake: tx,
        });
        let mailbox = Arc::new(Mutex::new(Mailbox {
            hwnd: hwnd as usize,
            cookie,
            queued: false,
            snapshot: Snapshot {
                state: "Подключение к медиа…",
                ..Snapshot::default()
            },
            request: None,
            busy: false,
        }));
        let s = signal.clone();
        let m = mailbox.clone();
        if std::thread::Builder::new()
            .name("NexoraMedia".into())
            .spawn(move || {
                struct Active;
                impl Drop for Active {
                    fn drop(&mut self) {
                        ACTIVE.store(false, Ordering::Release);
                    }
                }
                let _guard = Active;
                let outcome = std::panic::catch_unwind(|| worker(&s, &m, &rx));
                if !matches!(outcome, Ok(Some(()))) && !s.stopped() {
                    publish(
                        &m,
                        Snapshot {
                            state: "Медиа недоступны",
                            ..Snapshot::default()
                        },
                        true,
                    );
                }
            })
            .is_err()
        {
            ACTIVE.store(false, Ordering::Release);
            return None;
        }
        Some(Self {
            signal,
            mailbox,
            cookie,
        })
    }
    pub(super) fn read(&self) -> Snapshot {
        let mut m = self.mailbox.lock().unwrap_or_else(|e| e.into_inner());
        m.queued = false;
        m.snapshot.clone()
    }
    pub(super) fn command(&self, req: Request) -> bool {
        let mut m = self.mailbox.lock().unwrap_or_else(|e| e.into_inner());
        if self.signal.stopped()
            || self.signal.dirty.load(Ordering::Acquire)
            || m.busy
            || !m.snapshot.accepts(req)
        {
            return false;
        }
        m.busy = true;
        m.request = Some(req);
        let _ = self.signal.wake.try_send(());
        true
    }
}
impl Drop for Client {
    fn drop(&mut self) {
        self.signal.stop.store(true, Ordering::Release);
        // Serialize HWND removal with notify; no callbacks can post to an invalid/reused HWND.
        let mut m = self.mailbox.lock().unwrap_or_else(|e| e.into_inner());
        m.hwnd = 0;
        m.request = None;
        m.snapshot = Snapshot::default();
        let _ = self.signal.wake.try_send(());
    }
}
fn publish(m: &Mutex<Mailbox>, snapshot: Snapshot, finished: bool) {
    let mut m = m.lock().unwrap_or_else(|e| e.into_inner());
    if m.hwnd == 0 {
        return;
    }
    m.snapshot = snapshot;
    if finished {
        m.busy = false;
    }
    m.notify();
}
struct Apartment;
impl Apartment {
    fn start() -> windows::core::Result<Self> {
        unsafe { RoInitialize(RO_INIT_MULTITHREADED) }?;
        Ok(Self)
    }
}
impl Drop for Apartment {
    fn drop(&mut self) {
        unsafe { RoUninitialize() }
    }
}
fn bounded<T: RuntimeType + 'static>(op: IAsyncOperation<T>, s: &Signal) -> Option<T> {
    // Poll only while a specific asynchronous WinRT operation is outstanding. No idle polling.
    let end = Instant::now() + DEADLINE;
    loop {
        if s.stopped() || Instant::now() >= end {
            let _ = op.Cancel();
            return None;
        }
        match op.Status().ok()? {
            AsyncStatus::Completed => {
                let result = op.GetResults().ok();
                let _ = op.Close();
                return result;
            }
            AsyncStatus::Started => std::thread::sleep(Duration::from_millis(20)),
            _ => return None,
        }
    }
}
// Tokens are revoked on the worker, including partial registration failures.
struct ManagerWatch {
    manager: Manager,
    current: Option<i64>,
    sessions: Option<i64>,
}
impl Drop for ManagerWatch {
    fn drop(&mut self) {
        if let Some(t) = self.current {
            let _ = self.manager.RemoveCurrentSessionChanged(t);
        }
        if let Some(t) = self.sessions {
            let _ = self.manager.RemoveSessionsChanged(t);
        }
    }
}
struct SessionWatch {
    session: Session,
    playback: Option<i64>,
    properties: Option<i64>,
}
impl Drop for SessionWatch {
    fn drop(&mut self) {
        if let Some(t) = self.playback {
            let _ = self.session.RemovePlaybackInfoChanged(t);
        }
        if let Some(t) = self.properties {
            let _ = self.session.RemoveMediaPropertiesChanged(t);
        }
    }
}
fn watch_session(session: Session, signal: &Arc<Signal>) -> Option<SessionWatch> {
    let s = signal.clone();
    let mut w = SessionWatch {
        session,
        playback: None,
        properties: None,
    };
    w.playback = Some(
        w.session
            .PlaybackInfoChanged(&TypedEventHandler::new(move |_, _| {
                s.mark();
                Ok(())
            }))
            .ok()?,
    );
    let s = signal.clone();
    w.properties = Some(
        w.session
            .MediaPropertiesChanged(&TypedEventHandler::new(move |_, _| {
                s.mark();
                Ok(())
            }))
            .ok()?,
    );
    Some(w)
}
fn current(manager: &Manager) -> windows::core::Result<Option<Session>> {
    // windows-core 0.62 maps a successful null interface (`Type::from_abi`) to
    // windows-result Error::empty(), whose public HRESULT is S_OK. Preserve actual failures.
    match manager.GetCurrentSession() {
        Ok(s) => Ok(Some(s)),
        Err(e) if e.code().0 == 0 => Ok(None),
        Err(e) => Err(e),
    }
}
fn playback(session: &Session) -> Option<(&'static str, u8)> {
    let p = session.GetPlaybackInfo().ok()?;
    let c = p.Controls().ok()?;
    let status = p.PlaybackStatus().ok()?;
    let (state, transport) = match status {
        Status::Playing => (
            "Воспроизводится",
            if c.IsPauseEnabled().ok() == Some(true) {
                Action::Pause.bit()
            } else {
                0
            },
        ),
        Status::Paused => (
            "На паузе",
            if c.IsPlayEnabled().ok() == Some(true) {
                Action::Play.bit()
            } else {
                0
            },
        ),
        Status::Stopped => (
            "Остановлено",
            if c.IsPlayEnabled().ok() == Some(true) {
                Action::Play.bit()
            } else {
                0
            },
        ),
        Status::Opened => (
            "Готово",
            if c.IsPlayEnabled().ok() == Some(true) {
                Action::Play.bit()
            } else {
                0
            },
        ),
        Status::Changing => ("Переключение", 0),
        Status::Closed => ("Закрыто", 0),
        _ => ("Состояние недоступно", 0),
    };
    let mut bits = transport;
    if matches!(
        status,
        Status::Playing | Status::Paused | Status::Stopped | Status::Opened
    ) {
        if c.IsPreviousEnabled().ok() == Some(true) {
            bits |= Action::Previous.bit();
        }
        if c.IsNextEnabled().ok() == Some(true) {
            bits |= Action::Next.bit();
        }
    }
    Some((state, bits))
}
fn describe(session: &Session, s: &Signal, generation: u64) -> Option<Snapshot> {
    let p = bounded(session.TryGetMediaPropertiesAsync().ok()?, s)?;
    let title = display_text(&p.Title().ok()?);
    let artist = display_text(&p.Artist().ok()?);
    let (state, mut actions) = playback(session)?;
    // Do not display a live command target without any identifying metadata.
    if title.is_empty() && artist.is_empty() {
        actions = 0;
    }
    Some(Snapshot {
        generation,
        title,
        artist,
        source: display_text(&session.SourceAppUserModelId().ok()?),
        state,
        actions,
        result: "",
    })
}
fn execute(
    manager: &Manager,
    selected: &Session,
    req: Request,
    visible: &Snapshot,
    s: &Signal,
) -> bool {
    if !visible.accepts(req) || s.stopped() || s.dirty.load(Ordering::Acquire) {
        return false;
    }
    // The local displayed generation can never be redirected by a Windows current-session switch.
    // Two sessions may publish same app/title. Compare COM object identity, not text or a PID.
    if current(manager).ok().flatten().as_ref() != Some(selected) {
        return false;
    }
    let Some((_, bits)) = playback(selected) else {
        return false;
    };
    if bits & req.action.bit() == 0 || s.stopped() || s.dirty.load(Ordering::Acquire) {
        return false;
    }
    let op = match req.action {
        Action::Previous => selected.TrySkipPreviousAsync(),
        Action::Play => selected.TryPlayAsync(),
        Action::Pause => selected.TryPauseAsync(),
        Action::Next => selected.TrySkipNextAsync(),
    };
    op.ok().and_then(|op| bounded(op, s)) == Some(true)
}
fn worker(s: &Arc<Signal>, m: &Mutex<Mailbox>, rx: &Receiver<()>) -> Option<()> {
    let _apartment = Apartment::start().ok()?;
    let manager = bounded(Manager::RequestAsync().ok()?, s)?;
    let mut mw = ManagerWatch {
        manager,
        current: None,
        sessions: None,
    };
    let signal = s.clone();
    mw.current = Some(
        mw.manager
            .CurrentSessionChanged(&TypedEventHandler::new(move |_, _| {
                signal.mark();
                Ok(())
            }))
            .ok()?,
    );
    let signal = s.clone();
    mw.sessions = Some(
        mw.manager
            .SessionsChanged(&TypedEventHandler::new(move |_, _| {
                signal.mark();
                Ok(())
            }))
            .ok()?,
    );
    let mut watched: Option<SessionWatch> = None;
    let mut generation = 0u64;
    let mut result = "";
    loop {
        if s.stopped() {
            return Some(());
        }
        if s.dirty.swap(false, Ordering::AcqRel) {
            let session = current(&mw.manager);
            if session.as_ref().ok().and_then(|v| v.as_ref())
                != watched.as_ref().map(|w| &w.session)
            {
                watched = None;
                if let Ok(Some(session)) = session.as_ref() {
                    watched = watch_session(session.clone(), s);
                }
            }
            generation = generation.checked_add(1)?;
            let mut view = if session.is_err() {
                Snapshot {
                    state: "Медиа недоступны",
                    ..Snapshot::default()
                }
            } else if matches!(session, Ok(None)) {
                Snapshot {
                    state: "Нет активной медиасессии",
                    ..Snapshot::default()
                }
            } else if let Some(w) = &watched {
                describe(&w.session, s, generation).unwrap_or(Snapshot {
                    state: "Медиа недоступны",
                    ..Snapshot::default()
                })
            } else {
                Snapshot {
                    state: "Медиа недоступны",
                    ..Snapshot::default()
                }
            };
            view.result = result;
            result = "";
            // Do not expose controls for a snapshot which was invalidated during its construction.
            if s.dirty.load(Ordering::Acquire) {
                view.actions = 0;
            }
            publish(m, view, false);
            // A 200ms cap applies only after dirty notifications, not a periodic idle timer.
            std::thread::sleep(COALESCE);
        }
        let command = {
            let mut q = m.lock().unwrap_or_else(|e| e.into_inner());
            q.request.take().map(|r| (r, q.snapshot.clone()))
        };
        if let Some((req, view)) = command {
            result = if watched
                .as_ref()
                .is_some_and(|w| execute(&mw.manager, &w.session, req, &view, s))
            {
                "Запрос принят"
            } else {
                "Команда недоступна или отклонена"
            };
            // A command never changes playback state locally; refresh the actual session.
            let mut q = m.lock().unwrap_or_else(|e| e.into_inner());
            s.mark();
            q.busy = false;
        }
        if !s.dirty.load(Ordering::Acquire) && !s.stopped() {
            rx.recv().ok()?;
        }
    }
}

#[cfg(test)]
mod hosted {
    use super::*;
    use crate::tray::{DispatchMessageW, Msg, TranslateMessage, island::Island};
    use windows::{
        Media::{
            MediaPlaybackStatus as LocalStatus, MediaPlaybackType,
            SystemMediaTransportControls as Smtc, SystemMediaTransportControlsButton as Button,
            SystemMediaTransportControlsButtonPressedEventArgs,
        },
        Win32::{Foundation::HWND, System::WinRT::ISystemMediaTransportControlsInterop},
        core::{HSTRING, factory},
    };
    #[link(name = "user32")]
    unsafe extern "system" {
        fn PeekMessageW(msg: *mut Msg, w: Raw, min: u32, max: u32, flags: u32) -> i32;
        fn UpdateWindow(w: Raw) -> i32;
        fn SendMessageW(w: Raw, m: u32, a: usize, b: isize) -> isize;
    }
    #[link(name = "shell32")]
    unsafe extern "system" {
        fn SetCurrentProcessExplicitAppUserModelID(id: *const u16) -> i32;
    }
    fn until(mut pred: impl FnMut() -> bool) -> bool {
        let end = Instant::now() + Duration::from_secs(8);
        while Instant::now() < end {
            let mut msg: Msg = unsafe { std::mem::zeroed() };
            // Bound handling even if a driver floods events.
            for _ in 0..64 {
                if unsafe { PeekMessageW(&mut msg, std::ptr::null_mut(), 0, 0, 1) } == 0 {
                    break;
                }
                unsafe {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
            }
            if pred() {
                return true;
            }
            std::thread::sleep(Duration::from_millis(25));
        }
        false
    }
    struct Fixture(Smtc, Option<i64>);
    impl Drop for Fixture {
        fn drop(&mut self) {
            let _ = self.0.SetIsEnabled(false);
            if let Some(token) = self.1 {
                let _ = self.0.RemoveButtonPressed(token);
            }
        }
    }
    #[test]
    #[ignore = "synthetic SMTC in an explicit hosted job only; never owner PC"]
    fn native_media_owned_fixture() {
        assert_eq!(
            std::env::var("RUNNER_ENVIRONMENT").as_deref(),
            Ok("github-hosted")
        );
        assert_eq!(std::env::var("GITHUB_ACTIONS").as_deref(), Ok("true"));
        assert_eq!(
            std::env::var("NEXORA_ISLAND_HOSTED_HWND").as_deref(),
            Ok("1")
        );
        let _apartment = Apartment::start().expect("test MTA");
        let app_id = format!("Nexora.QA.SMTC.{}", std::process::id());
        assert!(
            unsafe { SetCurrentProcessExplicitAppUserModelID(crate::tray::wide(&app_id).as_ptr()) }
                >= 0
        );
        let island = Island::open(false).expect("owned window");
        let w = island.data.window.get();
        assert!(
            island.data.media_client.borrow().is_none(),
            "default media off"
        );
        // First independently classify the empty/unavailable shell, without reading any
        // media metadata of an unexpected existing session. Check an actual adapter result.
        let (wake, _) = mpsc::sync_channel(1);
        let signal = Signal {
            stop: AtomicBool::new(false),
            dirty: AtomicBool::new(false),
            wake,
        };
        let initial = Manager::RequestAsync()
            .ok()
            .and_then(|op| bounded(op, &signal));
        let empty_confirmed = initial
            .as_ref()
            .is_some_and(|manager| matches!(current(manager), Ok(None)));
        if initial
            .as_ref()
            .is_some_and(|manager| matches!(current(manager), Ok(Some(_))))
        {
            println!("ISLAND_MEDIA_NOT_RUN=unexpected_current_session_preflight");
            return;
        }
        island.toggle_media();
        assert!(
            until(|| matches!(
                island.data.media_view.borrow().state,
                "Медиа недоступны" | "Нет активной медиасессии"
            )),
            "honest real empty/unavailable adapter state"
        );
        assert_eq!(island.data.media_view.borrow().actions, 0);
        if empty_confirmed {
            assert_eq!(
                island.data.media_view.borrow().state,
                "Нет активной медиасессии"
            );
        }
        island.toggle_media();
        assert!(
            until(|| !ACTIVE.load(Ordering::Acquire)),
            "empty adapter shuts down"
        );
        println!("ISLAND_MEDIA_EMPTY_PASS=honest_no_controls_and_shutdown");
        drop(initial);

        let setup = || -> windows::core::Result<Fixture> {
            let api = factory::<Smtc, ISystemMediaTransportControlsInterop>()?;
            let f = Fixture(unsafe { api.GetForWindow::<Smtc>(HWND(w)) }?, None);
            f.0.SetIsPlayEnabled(true)?;
            f.0.SetIsPauseEnabled(true)?;
            f.0.SetIsNextEnabled(false)?;
            f.0.SetIsPreviousEnabled(false)?;
            f.0.SetPlaybackStatus(LocalStatus::Playing)?;
            let d = f.0.DisplayUpdater()?;
            d.SetType(MediaPlaybackType::Music)?;
            let p = d.MusicProperties()?;
            p.SetTitle(&HSTRING::from("NEXORA synthetic cue (silent)"))?;
            p.SetArtist(&HSTRING::from("Synthetic QA"))?;
            d.Update()?;
            f.0.SetIsEnabled(true)?;
            Ok(f)
        };
        let mut fixture = match setup() {
            Ok(f) => f,
            Err(e) => {
                println!(
                    "ISLAND_MEDIA_NOT_RUN=fixture_api_hresult_{:08x}",
                    e.code().0
                );
                return;
            }
        };
        let (tx, rx) = mpsc::sync_channel(4);
        fixture.1 = Some(
            fixture
                .0
                .ButtonPressed(&TypedEventHandler::<
                    Smtc,
                    SystemMediaTransportControlsButtonPressedEventArgs,
                >::new(move |_, args| {
                    let a = args.as_ref().and_then(|a| a.Button().ok());
                    if let Some(a) = a {
                        let _ = tx.try_send(a);
                    }
                    Ok(())
                }))
                .expect("owned ButtonPressed"),
        );
        let manager = Manager::RequestAsync()
            .ok()
            .and_then(|op| bounded(op, &signal));
        let Some(manager) = manager else {
            println!("ISLAND_MEDIA_NOT_RUN=hosted_manager_unavailable");
            return;
        };
        // Preflight shell support independent of the adapter: never control an unqualified current session.
        if !until(|| {
            current(&manager).ok().flatten().is_some_and(|s| {
                s.SourceAppUserModelId()
                    .ok()
                    .is_some_and(|v| v.to_string_lossy() == app_id)
            })
        }) {
            println!(
                "ISLAND_MEDIA_NOT_RUN=synthetic_fixture_not_current_or_app_identity_unavailable"
            );
            return;
        }
        island.reduced();
        island.toggle_pin();
        island.data.toggle_media();
        assert!(
            until(|| {
                let v = island.data.media_view.borrow();
                v.title == "NEXORA synthetic cue (silent)"
                    && v.artist == "Synthetic QA"
                    && v.source == app_id
                    && v.state == "Воспроизводится"
                    && v.actions == Action::Pause.bit()
            }),
            "real metadata and pause-only capability from fixture"
        );
        let generation = island.data.media_view.borrow().generation;
        let d = &island.data;
        unsafe { UpdateWindow(w) };
        assert_eq!(
            d.media_presented.get(),
            generation,
            "actual owned WM_PAINT presented generation"
        );
        assert!(!d.media_client.borrow().as_ref().unwrap().command(Request {
            generation: generation.wrapping_add(1),
            action: Action::Pause
        }));
        assert!(!d.media_client.borrow().as_ref().unwrap().command(Request {
            generation,
            action: Action::Next
        }));
        assert!(
            rx.try_recv().is_err(),
            "no unsolicited or unsupported controls"
        );
        // Click exact owned controls through production WndProc, never global input.
        let press = |action: Action, button: Button, x: i32| {
            let mut shown = 0;
            assert!(
                until(|| {
                    unsafe { UpdateWindow(w) };
                    let v = d.media_view.borrow();
                    let req = Request {
                        generation: d.media_presented.get(),
                        action,
                    };
                    if v.source == app_id
                        && matches!(
                            v.title.as_str(),
                            "NEXORA synthetic cue (silent)" | "NEXORA synthetic cue 2"
                        )
                        && v.accepts(req)
                    {
                        shown = v.generation;
                        true
                    } else {
                        false
                    }
                }),
                "supported fixture control must be presented"
            );
            // Synchronous same-thread message to this test-owned HWND. Do not pump an
            // unrelated new snapshot between fixture identity qualification and command.
            assert!(current(&manager).ok().flatten().is_some_and(|session| {
                session
                    .SourceAppUserModelId()
                    .ok()
                    .is_some_and(|v| v.to_string_lossy() == app_id)
            }));
            assert_eq!(d.media_presented.get(), shown);
            assert_eq!(d.media_view.borrow().source, app_id);
            unsafe {
                SendMessageW(
                    w,
                    0x202,
                    0,
                    ((d.dip(218) as isize) << 16) | (d.dip(x) as isize),
                );
            }

            let mut received = None;
            assert!(
                until(|| match rx.try_recv() {
                    Ok(actual) => {
                        received = Some(actual);
                        true
                    }
                    Err(_) => false,
                }),
                "own fixture control event missing"
            );
            assert_eq!(
                received,
                Some(button),
                "no unexpected command instead of explicit action"
            );
            assert!(
                until(|| d.media_view.borrow().generation != shown),
                "actual session refreshed after command"
            );
            assert!(rx.try_recv().is_err(), "no extra fixture control events");
        };
        press(Action::Pause, Button::Pause, 150);
        fixture.0.SetPlaybackStatus(LocalStatus::Paused).unwrap();
        assert!(
            until(|| d.media_view.borrow().state == "На паузе"
                && d.media_view.borrow().actions == Action::Play.bit()),
            "actual playback-change event"
        );
        let p = fixture.0.DisplayUpdater().unwrap();
        p.MusicProperties()
            .unwrap()
            .SetTitle(&HSTRING::from("NEXORA synthetic cue 2"))
            .unwrap();
        p.Update().unwrap();
        assert!(
            until(|| d.media_view.borrow().title == "NEXORA synthetic cue 2"),
            "metadata-change event"
        );
        unsafe { UpdateWindow(w) };
        assert!(!d.media_client.borrow().as_ref().unwrap().command(Request {
            generation,
            action: Action::Pause
        }));
        press(Action::Play, Button::Play, 150);
        fixture.0.SetPlaybackStatus(LocalStatus::Playing).unwrap();
        // Start with Next/Previous disabled, then change advertised capability in our fixture.
        fixture.0.SetIsPreviousEnabled(true).unwrap();
        fixture.0.SetIsNextEnabled(true).unwrap();
        assert!(
            until(|| d.media_view.borrow().state == "Воспроизводится"
                && d.media_view.borrow().actions
                    == (Action::Previous.bit() | Action::Pause.bit() | Action::Next.bit())),
            "real changed capability set"
        );
        press(Action::Previous, Button::Previous, 55);
        press(Action::Next, Button::Next, 255);
        d.toggle_media();
        assert!(d.media_client.borrow().is_none());
        assert!(
            until(|| !ACTIVE.load(Ordering::Acquire)),
            "subscriptions and worker exit"
        );
        drop(fixture);
        drop(island);
        println!(
            "ISLAND_MEDIA_PASS=owned_silent_metadata_capability_explicit_all_four_controls_updates_and_teardown"
        );
    }
}
