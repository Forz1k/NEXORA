//! Opt-in Windows GSMTC adapter. All WinRT calls and subscription removal run on
//! a single bounded MTA worker; the tray never queries COM or waits on shutdown.
pub(super) mod artwork;
use super::{PostMessageW, Raw};
use crate::island_media_center::{Seek, Timeline};
use crate::island_model::media::{
    Action, Choice, Listed, MAX_SESSIONS, Mode, Request, Select, Snapshot, display_text,
};
use std::sync::{
    Arc, Mutex,
    atomic::{AtomicBool, AtomicU64, AtomicUsize, Ordering},
    mpsc::{self, Receiver, SyncSender},
};
use std::time::{Duration, Instant};
use windows::Storage::Streams::IRandomAccessStreamReference;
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

#[derive(Clone, Copy)]
enum Intent {
    Command(Request),
    Select(Select),
    Seek(Seek),
}
struct Mailbox {
    hwnd: usize,
    cookie: usize,
    queued: bool,
    snapshot: Snapshot,
    art: Option<Arc<artwork::Art>>,
    request: Option<Intent>,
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
    timeline_dirty: AtomicBool,
    // Distinct from ordinary playback, metadata and current-session notifications.
    topology: AtomicU64,
    track_revision: AtomicU64,
    art_window: std::sync::Weak<Mutex<Mailbox>>,
    wake: SyncSender<()>,
}
impl Signal {
    fn mark(&self) {
        self.dirty.store(true, Ordering::Release);
        let _ = self.wake.try_send(());
    }
    fn mark_timeline(&self) {
        self.timeline_dirty.store(true, Ordering::Release);
        let _ = self.wake.try_send(());
    }
    fn changed_track(&self) {
        if self
            .track_revision
            .try_update(Ordering::AcqRel, Ordering::Acquire, |v| v.checked_add(1))
            .is_err()
        {
            self.stop.store(true, Ordering::Release);
        }
        // The stale cover must disappear even while the worker is awaiting new
        // metadata. Post coalesced WM only to our existing pinned client window.
        if let Some(mail) = self.art_window.upgrade() {
            let mut m = mail.lock().unwrap_or_else(|e| e.into_inner());
            if m.art.take().is_some() {
                m.notify();
            }
        }
        self.mark();
    }
    fn changed_sessions(&self) {
        if self
            .topology
            .try_update(Ordering::AcqRel, Ordering::Acquire, |v| v.checked_add(1))
            .is_err()
        {
            self.stop.store(true, Ordering::Release);
        }
        self.changed_track();
    }
    fn epoch(&self) -> u64 {
        self.topology.load(Ordering::Acquire)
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
    pub(super) fn open(hwnd: Raw, follow_windows: bool) -> Option<Self> {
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
        let mailbox = Arc::new(Mutex::new(Mailbox {
            hwnd: hwnd as usize,
            cookie,
            queued: false,
            art: None,
            snapshot: Snapshot {
                state: "Подключение к медиа…",
                mode: if follow_windows {
                    Mode::FollowWindows
                } else {
                    Mode::ChooseAgain
                },
                ..Snapshot::default()
            },
            request: None,
            busy: false,
        }));
        let signal = Arc::new(Signal {
            stop: AtomicBool::new(false),
            dirty: AtomicBool::new(true),
            timeline_dirty: AtomicBool::new(false),
            topology: AtomicU64::new(1),
            track_revision: AtomicU64::new(1),
            art_window: Arc::downgrade(&mailbox),
            wake: tx,
        });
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
                let outcome = std::panic::catch_unwind(|| worker(&s, &m, &rx, follow_windows));
                if !matches!(outcome, Ok(Some(()))) && !s.stopped() {
                    publish(
                        &m,
                        Snapshot {
                            state: "Медиа недоступны",
                            mode: Mode::ChooseAgain,
                            ..Snapshot::default()
                        },
                        true,
                        None,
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
    pub(super) fn art(&self, generation: u64, revision: u64) -> Option<Arc<artwork::Art>> {
        if !self.track_is_current(revision) {
            return None;
        }
        let m = self.mailbox.try_lock().ok()?;
        (m.hwnd != 0
            && generation != 0
            && m.snapshot.generation == generation
            && m.snapshot.track_revision == revision
            && self.track_is_current(revision))
        .then(|| m.art.clone())
        .flatten()
    }
    pub(super) fn command(&self, req: Request) -> bool {
        self.submit(Intent::Command(req))
    }
    // Narrow integration point for the owner-drawn player's seek control.
    #[allow(
        dead_code,
        reason = "the separate renderer integration must bind only the visible generation"
    )]
    pub(super) fn seek(&self, req: Seek) -> bool {
        self.submit(Intent::Seek(req))
    }
    pub(super) fn select(&self, req: Select) -> bool {
        self.submit(Intent::Select(req))
    }
    pub(super) fn track_is_current(&self, revision: u64) -> bool {
        revision != 0
            && !self.signal.stopped()
            && self.signal.track_revision.load(Ordering::Acquire) == revision
    }
    pub(super) fn refresh(&self) {
        self.signal.mark();
    }

    fn submit(&self, req: Intent) -> bool {
        let mut m = self.mailbox.lock().unwrap_or_else(|e| e.into_inner());
        if self.signal.stopped()
            || self.signal.dirty.load(Ordering::Acquire)
            || m.busy
            || !match req {
                Intent::Command(r) => m.snapshot.accepts(r),
                Intent::Seek(r) => m.snapshot.accepts_seek(r),
                Intent::Select(r) => m.snapshot.accepts_selection(r),
            }
        {
            return false;
        }
        m.busy = true;
        if matches!(req, Intent::Select(_)) && m.art.take().is_some() {
            m.notify();
        }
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
        m.art = None;
        m.snapshot = Snapshot::default();
        let _ = self.signal.wake.try_send(());
    }
}
fn publish(m: &Mutex<Mailbox>, snapshot: Snapshot, finished: bool, art: Option<Arc<artwork::Art>>) {
    let mut m = m.lock().unwrap_or_else(|e| e.into_inner());
    if m.hwnd == 0 {
        return;
    }
    m.snapshot = snapshot;
    m.art = art;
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
    timeline: Option<i64>,
}
impl Drop for SessionWatch {
    fn drop(&mut self) {
        if let Some(t) = self.playback {
            let _ = self.session.RemovePlaybackInfoChanged(t);
        }
        if let Some(t) = self.timeline {
            let _ = self.session.RemoveTimelinePropertiesChanged(t);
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
        timeline: None,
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
                s.changed_track();
                Ok(())
            }))
            .ok()?,
    );
    let s = signal.clone();
    // Optional: sources without timeline events retain normal play/pause and metadata.
    w.timeline = w
        .session
        .TimelinePropertiesChanged(&TypedEventHandler::new(move |_, _| {
            s.mark_timeline();
            Ok(())
        }))
        .ok();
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
fn read_timeline(session: &Session) -> Option<Timeline> {
    let t = session.GetTimelineProperties().ok()?;
    let info = session.GetPlaybackInfo().ok()?;
    let window = if matches!(
        info.PlaybackStatus().ok(),
        Some(Status::Playing | Status::Paused | Status::Stopped | Status::Opened)
    ) && info
        .Controls()
        .and_then(|x| x.IsPlaybackPositionEnabled())
        .ok()
        == Some(true)
    {
        t.MinSeekTime()
            .ok()
            .zip(t.MaxSeekTime().ok())
            .map(|(a, b)| (a.Duration, b.Duration))
    } else {
        None
    };
    Timeline::from_ticks(
        t.StartTime().ok()?.Duration,
        t.EndTime().ok()?.Duration,
        t.Position().ok()?.Duration,
        window,
    )
}
fn describe(
    session: &Session,
    s: &Signal,
    generation: u64,
    thumbnail: Option<&mut Option<IRandomAccessStreamReference>>,
) -> Option<Snapshot> {
    let revision = s.track_revision.load(Ordering::Acquire);
    let p = bounded(session.TryGetMediaPropertiesAsync().ok()?, s)?;
    let title = display_text(&p.Title().ok()?);
    let artist = display_text(&p.Artist().ok()?);
    let (state, mut actions) = playback(session)?;
    // Do not display a live command target without any identifying metadata.
    if title.is_empty() && artist.is_empty() {
        actions = 0;
    }
    if let Some(slot) = thumbnail {
        *slot = p.Thumbnail().ok();
    }
    Some(Snapshot {
        generation,
        title,
        artist,
        album: p
            .AlbumTitle()
            .ok()
            .map_or_else(String::new, |v| display_text(&v)),
        timeline: read_timeline(session),
        track_revision: revision,
        source: display_text(&session.SourceAppUserModelId().ok()?),
        state,
        actions,
        result: "",
        ..Snapshot::default()
    })
}
/// A short immutable worker-side list of the actual COM objects; never expose or persist handles.
struct SessionList {
    sessions: Vec<Session>,
    truncated: bool,
}
fn sessions(manager: &Manager) -> windows::core::Result<SessionList> {
    let v = manager.GetSessions()?;
    let count = v.Size()? as usize;
    let mut list = Vec::with_capacity(MAX_SESSIONS);
    for i in 0..count.min(MAX_SESSIONS) {
        let session = v.GetAt(i as u32)?;
        if !list.contains(&session) {
            list.push(session);
        }
    }
    Ok(SessionList {
        sessions: list,
        truncated: count > MAX_SESSIONS,
    })
}
fn execute(
    manager: &Manager,
    selected: &Session,
    req: Request,
    visible: &Snapshot,
    pinned_epoch: Option<u64>,
    s: &Signal,
) -> bool {
    if !visible.accepts(req) || s.stopped() || s.dirty.load(Ordering::Acquire) {
        return false;
    }
    // Current mode still requires canonical IUnknown equality with Windows's actual
    // current object. Fixed mode invokes only the retained exact list object, never
    // rebinds via a fresh wrapper, title or app ID. WinRT does not promise that two
    // different GetSessions/GetCurrentSession wrapper instances compare identical.
    // Any documented SessionsChanged event disarms the fixed object's epoch.
    let live = match visible.mode {
        Mode::FollowWindows => current(manager).ok().flatten().as_ref() == Some(selected),
        Mode::Fixed => pinned_epoch == Some(s.epoch()),
        Mode::ChooseAgain => false,
    };
    if !live {
        return false;
    }
    let Some((_, bits)) = playback(selected) else {
        return false;
    };
    if bits & req.action.bit() == 0
        || s.stopped()
        || s.dirty.load(Ordering::Acquire)
        || (visible.mode == Mode::Fixed && pinned_epoch != Some(s.epoch()))
    {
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
fn execute_seek(
    manager: &Manager,
    selected: &Session,
    req: Seek,
    visible: &Snapshot,
    pinned_epoch: Option<u64>,
    s: &Signal,
) -> bool {
    let fresh = || {
        !s.stopped()
            && !s.dirty.load(Ordering::Acquire)
            && s.track_revision.load(Ordering::Acquire) == visible.track_revision
            && match visible.mode {
                Mode::FollowWindows => current(manager).ok().flatten().as_ref() == Some(selected),
                Mode::Fixed => pinned_epoch == Some(s.epoch()),
                Mode::ChooseAgain => false,
            }
    };
    if !visible.accepts_seek(req) || !fresh() {
        return false;
    }
    // Re-read from that very COM object. Never retarget by display name or app ID.
    let Some(now) = describe(selected, s, visible.generation, None) else {
        return false;
    };
    if (
        now.title.as_str(),
        now.artist.as_str(),
        now.album.as_str(),
        now.source.as_str(),
    ) != (
        visible.title.as_str(),
        visible.artist.as_str(),
        visible.album.as_str(),
        visible.source.as_str(),
    ) {
        return false;
    }
    let Some(ticks) = now.timeline.and_then(|timeline| {
        if !visible
            .timeline
            .is_some_and(|old| old.same_item_extent(&timeline))
        {
            return None;
        }
        timeline.seek_ticks(req.elapsed_ms)
    }) else {
        return false;
    };
    if !fresh() {
        return false;
    }
    selected
        .TryChangePlaybackPositionAsync(ticks)
        .ok()
        .and_then(|op| bounded(op, s))
        == Some(true)
}
fn worker(
    s: &Arc<Signal>,
    m: &Mutex<Mailbox>,
    rx: &Receiver<()>,
    mut follow_windows: bool,
) -> Option<()> {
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
                signal.changed_track();
                Ok(())
            }))
            .ok()?,
    );
    let signal = s.clone();
    mw.sessions = Some(
        mw.manager
            .SessionsChanged(&TypedEventHandler::new(move |_, _| {
                signal.changed_sessions();
                Ok(())
            }))
            .ok()?,
    );
    let mut watched: Option<SessionWatch> = None;
    // `pinned` is intentionally never serialized or shared with UI. None in fixed mode
    // means selection is unavailable; a new/returning current session never replaces it.
    let mut pinned: Option<(Session, u64)> = None;
    let mut listed: Vec<Session> = Vec::new();
    let mut listed_epoch = 0u64;
    let mut list_known = false;
    let mut truncated = false;
    let mut generation = 0u64;
    let mut result = "";
    // Cache only the last exact watched object/revision (including a missing cover).
    // No persistent keys based on an app name, artist, title or album.
    struct CachedCover {
        session: Session,
        revision: u64,
        title: String,
        artist: String,
        album: String,
        image: Option<Arc<artwork::Art>>,
    }
    let mut last_art: Option<CachedCover> = None;
    let mut next_timeline_sample = Instant::now();
    loop {
        if s.stopped() {
            return Some(());
        }
        if s.dirty.swap(false, Ordering::AcqRel) {
            let actual = current(&mw.manager);
            let epoch = s.epoch();
            // Hold the exact list wrappers until the topology generation changes.
            // Comparing canonical IUnknown of fresh *different instances* of WinRT
            // wrappers is not a documented stable media-session identifier.
            if listed_epoch != epoch || !list_known {
                let available = sessions(&mw.manager);
                list_known = available.is_ok();
                truncated = available.as_ref().is_ok_and(|l| l.truncated);
                listed = available.map_or_else(|_| Vec::new(), |l| l.sessions);
                listed_epoch = epoch;
            }
            // Conservative: ANY membership-change event invalidates fixed selection.
            // Old handles are discarded before displaying/authorizing new candidates.
            if !follow_windows
                && pinned
                    .as_ref()
                    .is_some_and(|(p, rev)| *rev != epoch || !list_known || !listed.contains(p))
            {
                pinned = None;
            }
            let mut target = if follow_windows {
                actual.as_ref().ok().and_then(|v| v.clone())
            } else {
                pinned.as_ref().map(|(p, _)| p.clone())
            };
            if target.as_ref() != watched.as_ref().map(|w| &w.session) {
                watched = target
                    .as_ref()
                    .and_then(|session| watch_session(session.clone(), s));
                if !follow_windows && target.is_some() && watched.is_none() {
                    pinned = None;
                    target = None;
                }
            }
            generation = generation.checked_add(1)?;
            let mode = if follow_windows {
                Mode::FollowWindows
            } else if pinned.is_some() {
                Mode::Fixed
            } else {
                Mode::ChooseAgain
            };
            let mut thumbnail = None;
            let mut view = if mode == Mode::ChooseAgain {
                Snapshot {
                    state: "Выберите медиасессию",
                    ..Snapshot::default()
                }
            } else if follow_windows && actual.is_err() {
                Snapshot {
                    state: "Медиа недоступны",
                    ..Snapshot::default()
                }
            } else if target.is_none() {
                Snapshot {
                    state: "Нет активной медиасессии",
                    ..Snapshot::default()
                }
            } else if let Some(w) = &watched {
                describe(&w.session, s, generation, Some(&mut thumbnail)).unwrap_or(Snapshot {
                    state: "Медиа недоступны",
                    ..Snapshot::default()
                })
            } else {
                Snapshot {
                    state: "Медиа недоступны",
                    ..Snapshot::default()
                }
            };
            view.generation = generation;
            view.mode = mode;
            view.list_known = list_known;
            view.truncated = truncated;
            view.listed = listed
                .iter()
                .enumerate()
                .map(|(i, session)| Listed {
                    id: i as u8,
                    source: session
                        .SourceAppUserModelId()
                        .ok()
                        .map_or_else(String::new, |v| display_text(&v)),
                    current: actual.as_ref().ok().and_then(|v| v.as_ref()) == Some(session),
                    selected: target.as_ref() == Some(session),
                })
                .collect();
            view.current_unmapped = list_known
                && !listed.is_empty()
                && actual.as_ref().is_ok_and(|v| v.is_some())
                && !view.listed.iter().any(|r| r.current);
            view.result = result;
            result = "";
            // If any source event arrived while collecting the list or describing the
            // chosen session, this generation cannot authorize either selection or control.
            if s.dirty.load(Ordering::Acquire) || s.epoch() != epoch {
                view.actions = 0;
                view.track_revision = 0;
                view.timeline = None;
                view.list_known = false;
                view.listed.clear();
            }
            let revision = view.track_revision;
            let owner = watched
                .as_ref()
                .filter(|_| revision != 0 && (!view.title.is_empty() || !view.artist.is_empty()));
            let cached = last_art.as_ref().filter(|c| {
                c.revision == revision
                    && owner.is_some_and(|w| w.session == c.session)
                    && view.title == c.title
                    && view.artist == c.artist
                    && view.album == c.album
            });
            let recheck = cached.is_none();
            publish(m, view, false, cached.and_then(|c| c.image.clone()));
            if recheck {
                last_art = None;
                if let Some(w) = owner {
                    let current = || {
                        !s.stopped()
                            && !s.dirty.load(Ordering::Acquire)
                            && s.epoch() == epoch
                            && s.track_revision.load(Ordering::Acquire) == revision
                            && m.lock().is_ok_and(|q| {
                                q.hwnd != 0 && !q.busy && q.snapshot.generation == generation
                            })
                    };
                    let image = thumbnail
                        .as_ref()
                        .and_then(|r| artwork::read(r, &current))
                        .map(Arc::new);
                    if current() {
                        let mut q = m.lock().unwrap_or_else(|e| e.into_inner());
                        if q.hwnd != 0
                            && !q.busy
                            && q.snapshot.generation == generation
                            && q.snapshot.track_revision == revision
                            && !s.dirty.load(Ordering::Acquire)
                            && s.track_revision.load(Ordering::Acquire) == revision
                        {
                            if image.is_some() {
                                q.art = image.clone();
                                q.notify();
                            }
                            last_art = Some(CachedCover {
                                session: w.session.clone(),
                                revision,
                                title: q.snapshot.title.clone(),
                                artist: q.snapshot.artist.clone(),
                                album: q.snapshot.album.clone(),
                                image,
                            });
                        }
                    }
                }
            }
            std::thread::sleep(COALESCE);
        }
        let command = {
            let mut q = m.lock().unwrap_or_else(|e| e.into_inner());
            q.request.take().map(|r| (r, q.snapshot.clone()))
        };
        if let Some((intent, view)) = command {
            result = match intent {
                Intent::Command(req) => {
                    if watched.as_ref().is_some_and(|w| {
                        execute(
                            &mw.manager,
                            &w.session,
                            req,
                            &view,
                            pinned
                                .as_ref()
                                .filter(|(p, _)| p == &w.session)
                                .map(|(_, rev)| *rev),
                            s,
                        )
                    }) {
                        "Предыдущий запрос принят"
                    } else {
                        "Команда недоступна или отклонена"
                    }
                }
                Intent::Seek(req) => {
                    if watched.as_ref().is_some_and(|w| {
                        execute_seek(
                            &mw.manager,
                            &w.session,
                            req,
                            &view,
                            pinned
                                .as_ref()
                                .filter(|(p, _)| p == &w.session)
                                .map(|(_, rev)| *rev),
                            s,
                        )
                    }) {
                        "Перемотка принята"
                    } else {
                        "Перемотка недоступна"
                    }
                }
                Intent::Select(req) => {
                    let choice = if !view.accepts_selection(req)
                        || s.stopped()
                        || s.dirty.load(Ordering::Acquire)
                    {
                        None
                    } else {
                        match req.choice {
                            Choice::FollowWindows => Some(None),
                            Choice::Session(id) if list_known && listed_epoch == s.epoch() => {
                                listed
                                    .get(id as usize)
                                    .map(|p| Some((p.clone(), listed_epoch)))
                            }
                            Choice::Session(_) => None,
                        }
                    };
                    if let Some(choice) = choice.filter(|v| {
                        !s.stopped()
                            && !s.dirty.load(Ordering::Acquire)
                            && v.as_ref().is_none_or(|(_, rev)| *rev == s.epoch())
                    }) {
                        follow_windows = choice.is_none();
                        pinned = choice;
                        s.changed_track();
                        "Выбор медиасессии принят"
                    } else {
                        "Список изменился. Выберите снова"
                    }
                }
            };
            let mut q = m.lock().unwrap_or_else(|e| e.into_inner());
            s.mark();
            q.busy = false;
        }
        // Timeline events can be frequent. Coalesce independently; don't re-query all
        // metadata, rotate command generations or starve/retarget commands on every tick.
        if !s.dirty.load(Ordering::Acquire)
            && !s.stopped()
            && s.timeline_dirty.load(Ordering::Acquire)
        {
            let now = Instant::now();
            if now < next_timeline_sample {
                let _ = rx.recv_timeout(next_timeline_sample - now);
                continue;
            }
            s.timeline_dirty.store(false, Ordering::Release);
            next_timeline_sample = now + COALESCE;
            if let Some(w) = &watched {
                let timeline = read_timeline(&w.session);
                let mut mailbox = m.lock().unwrap_or_else(|e| e.into_inner());
                if !s.stopped()
                    && !s.dirty.load(Ordering::Acquire)
                    && mailbox.hwnd != 0
                    && mailbox.snapshot.track_revision != 0
                    && mailbox.snapshot.track_revision == s.track_revision.load(Ordering::Acquire)
                    && mailbox.snapshot.generation == generation
                    && mailbox.snapshot.timeline != timeline
                {
                    mailbox.snapshot.timeline = timeline;
                    mailbox.notify();
                }
            }
        }
        if !s.dirty.load(Ordering::Acquire)
            && !s.stopped()
            && !s.timeline_dirty.load(Ordering::Acquire)
        {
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
        core::{HSTRING, Interface, factory},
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
    #[ignore = "hosted explicit original artwork rendered in our own layered HWND only"]
    fn native_island_artwork_owned_frames() {
        use crate::tray::island::{Focus, liquid_qa::capture_art, scene::Page};
        for (k, v) in [
            ("GITHUB_ACTIONS", "true"),
            ("RUNNER_ENVIRONMENT", "github-hosted"),
            ("GITHUB_REPOSITORY", "Forz1k/NEXORA"),
            ("NEXORA_ISLAND_ART_QA", "1"),
            ("NEXORA_ISLAND_HOSTED_HWND", "1"),
        ] {
            assert_eq!(std::env::var(k).as_deref(), Ok(v));
        }
        assert!(matches!(
            std::env::var("GITHUB_REF").as_deref(),
            Ok("refs/heads/design/island-31-media-art"
                | "refs/heads/design/island-3-1-liquid-motion"
                | "refs/heads/design/island-3-1-1-physical-polish"
                | "refs/heads/design/island-3-1-2-living-glass"
                | "refs/heads/design/island-3-1-3-art-qa"
                | "refs/heads/design/island-3-1-4-premium-motion-living-glass"
                | "refs/heads/design/island-3-1-5-motion-composition-final-art"
                | "refs/heads/design/island-3-1-6-final-readiness"
                | "refs/heads/design/island-3-1-7-visual-perfection"
                | "refs/heads/design/island-3-1-8-visual-performance")
        ));
        let _apt = Apartment::start().expect("test MTA");
        let reference = artwork::fixture_reference()
            .expect("synthetic PNG reference")
            .cast::<IRandomAccessStreamReference>()
            .unwrap();
        assert!(artwork::read(&reference, &|| false).is_none());
        let image = Arc::new(artwork::read(&reference, &|| true).expect("bounded WIC decode"));
        let dir = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
            .join("nx31-art-frames");
        std::fs::create_dir(&dir).unwrap();
        let island = Island::open(false).unwrap();
        let d = &island.data;
        d.reference_clock.set(Some([2026, 12, 0, 30, 22, 48, 0, 0]));
        d.no_motion.set(true);
        let hwnd = d.window.get();
        let (wake, _rx) = mpsc::sync_channel(1);
        let snap = Snapshot {
            generation: 2,
            track_revision: 9,
            title: "О".into(),
            artist: "NEXORA QA".into(),
            source: "Локальный тест".into(),
            state: "На паузе",
            ..Snapshot::default()
        };
        let mail = Arc::new(Mutex::new(Mailbox {
            hwnd: hwnd as usize,
            cookie: 19,
            queued: false,
            snapshot: snap.clone(),
            request: None,
            busy: false,
            art: Some(image),
        }));
        let signal = Arc::new(Signal {
            stop: AtomicBool::new(false),
            dirty: AtomicBool::new(false),
            timeline_dirty: AtomicBool::new(false),
            topology: AtomicU64::new(1),
            track_revision: AtomicU64::new(9),
            art_window: Arc::downgrade(&mail),
            wake,
        });
        *d.media_client.borrow_mut() = Some(Client {
            signal: signal.clone(),
            mailbox: mail.clone(),
            cookie: 19,
        });
        d.media_enabled.set(true);
        *d.media_view.borrow_mut() = snap;
        use crate::tray::island::privacy::View;
        d.reference_privacy.set(3);
        d.focus.set(Focus::Paused(Duration::from_secs(300)));
        let compact_width = d.compact_activity_widths().0;
        assert_eq!(compact_width, 200);
        let narrow = d.rest_layout(340);
        d.media_view.borrow_mut().title = "Длинный синтетический заголовок для сравнения".into();
        assert_eq!(d.compact_activity_widths().0, compact_width);
        let second = d.rest_layout(340);
        assert_eq!(
            (narrow.core.l, narrow.core.r),
            (second.core.l, second.core.r)
        );
        assert!(
            second.media.is_some_and(|s| s.r <= second.core.l)
                && second.activity.is_some_and(|a| a.l >= second.core.r)
        );
        d.paint_layout(true);
        assert!(
            capture_art(d, &dir, "compact") > 2,
            "synthetic red signature in compact art"
        );
        // An actual metadata client, even when synthetic, is never exported
        // through the native layer recording hook. Qualify layout and actual
        // presentation here. Explicit owned WM_PRINTCLIENT views in the separate
        // privacy fixture test the mixed panels and the live-mode denial.
        d.reference_privacy.set(0);
        for (v, activity) in [
            (View::Active(vec!["ExampleA.exe".into()], false), 200),
            (View::Unavailable, 200),
        ] {
            d.privacy.inject_fixture(v);
            d.paint_layout(true);
            assert_eq!(d.compact_activity_widths(), (200, activity));
            assert!(d.present(hwnd, None));
        }
        d.privacy.stop(hwnd);
        d.paint_layout(true);
        assert_eq!(d.compact_activity_widths(), (200, 86));
        assert!(d.present(hwnd, None));
        d.reference_privacy.set(3);
        d.paint_layout(true);
        d.no_motion.set(false);
        d.system_reduced.set(false);
        d.origin.set(0);
        d.pinned.set(true);
        d.to_page(Page::Music);
        d.target();
        // Sample the genuine production curve at deterministic points and independently
        // present the resulting native window. Instrumentation does not move controls,
        // fake pixels or change drawing; no flaky host wall-clock timing assertion.
        let curve = d.curve.get();
        for (name, desired) in [
            ("opening-early", 0.22),
            ("opening-middle", 0.46),
            ("opening-late", 0.88),
        ] {
            let offset = (0..=330)
                .find(|&ms| curve.value(curve.start + Duration::from_millis(ms)) >= desired)
                .unwrap();
            let mut c = curve;
            c.start = Instant::now() - Duration::from_millis(offset);
            d.curve.set(c);
            d.paint_layout(true);
            let g = d.frame.get().unwrap();
            assert!(g.morph && (f64::from(g.progress) - desired).abs() < 0.09);
            assert!(
                capture_art(d, &dir, name) > 2,
                "visible shared cover at {name}"
            );
        }
        let mut done = curve;
        done.start = Instant::now() - Duration::from_secs(1);
        d.curve.set(done);
        d.paint_layout(true);
        assert!(!d.frame.get().unwrap().morph);
        let active = capture_art(d, &dir, "player");
        assert!(active > 200, "signature occupies player artwork");
        let old_behavior = d.behavior.get();
        d.set_behavior(crate::tray::island::behavior::Behavior {
            border: 14,
            ..old_behavior
        });
        capture_art(d, &dir, "album-colors");
        let album_tint = d
            .media_client
            .borrow()
            .as_ref()
            .unwrap()
            .art(2, 9)
            .unwrap()
            .tint;
        assert_ne!(
            d.behavior.get().color_context(0.25, 0.2, Some(album_tint)),
            d.behavior.get().color_context(0.25, 0.2, None)
        );
        d.set_behavior(old_behavior);
        let v316 = matches!(
            std::env::var("GITHUB_REF").as_deref(),
            Ok("refs/heads/design/island-3-1-6-final-readiness"
                | "refs/heads/design/island-3-1-7-visual-perfection"
                | "refs/heads/design/island-3-1-8-visual-performance")
        );
        let prior_layout = d.media_layout.get();
        if v316 {
            // Original synthetic text on the existing in-memory fixture client.
            // Do not open a file, request media projection, read names, or export this client.
            use crate::island_media_center::{Format, LocalLyrics, MediaLayout};
            d.media_layout.set(MediaLayout::LyricsOnly);
            let key = d.track_key().expect("current reference-only client");
            let source = "Проверка строк\nВторая строка проверки";
            let doc = LocalLyrics::load(source.as_bytes(), Format::Plain).unwrap();
            assert!(d.local_lyrics.borrow_mut().attach(key, d.track_key(), doc));
            for p in [0.5f32, 0.75, 0.85, 0.95, 1., 0.8, 0.6, 0.8] {
                d.qa_morph_progress.set(Some(p));
                d.paint_layout(true);
                assert!(d.present(hwnd, None));
                let g = d.frame.get().unwrap();
                assert_eq!(g.progress, p);
                assert_eq!(g.morph, p < 1.);
                assert!(
                    d.local_lyrics
                        .borrow_mut()
                        .reconcile(d.track_key())
                        .is_some()
                );
            }
        }
        signal.changed_track();
        assert!(
            mail.lock().unwrap().art.is_none(),
            "immediate revocation before new metadata arrives"
        );
        if v316 {
            assert!(
                d.track_key().is_none()
                    && d.local_lyrics
                        .borrow_mut()
                        .reconcile(d.track_key())
                        .is_none()
            );
            assert!(d.frame.get().unwrap().morph && d.present(hwnd, None));
            d.qa_morph_progress.set(None);
            d.media_layout.set(prior_layout);
            d.paint_layout(true);
            println!(
                "NX316_ATTACHED_LYRICS=PASS;owned_presentations=8;source=synthetic_in_memory;changed_track_revoked;export=NONE"
            );
        }
        assert!(
            d.media_client
                .borrow()
                .as_ref()
                .unwrap()
                .art(2, 9)
                .is_none()
        );
        let stale = capture_art(d, &dir, "changed-track-no-cover");
        assert!(
            active > stale + 200,
            "old art must disappear, including its palette"
        );
        d.set_behavior(crate::tray::island::behavior::Behavior {
            border: 14,
            ..old_behavior
        });
        capture_art(d, &dir, "album-colors-fallback");
        d.set_behavior(old_behavior);
        d.media_enabled.set(false);
        d.media_client.borrow_mut().take();
        assert_eq!(d.compact_activity_widths().0, 0);
        println!(
            "ISLAND_ART_WINDOW_PASS=bounded_real_png;original_art;compact_and_player;stale_fallback;narrow_lanes;mixed_active_unknown_off_timer;no_audio"
        );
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
            timeline_dirty: AtomicBool::new(false),
            topology: AtomicU64::new(1),
            track_revision: AtomicU64::new(1),
            art_window: Default::default(),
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
            p.SetAlbumTitle(&HSTRING::from("NEXORA silent album"))?;
            if std::env::var("NEXORA_ISLAND_ART_QA").as_deref() == Ok("1") {
                let image = artwork::fixture_reference().expect("owned original poster stream");
                d.SetThumbnail(&image)?;
            }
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
                    && v.album == "NEXORA silent album"
                    && v.source == app_id
                    && v.state == "Воспроизводится"
                    && v.actions == Action::Pause.bit()
            }),
            "real metadata and pause-only capability from fixture"
        );
        let d = &island.data;
        if std::env::var("NEXORA_ISLAND_ART_QA").as_deref() == Ok("1") {
            let expected = artwork::fixture_reference()
                .unwrap()
                .cast::<IRandomAccessStreamReference>()
                .unwrap();
            let expected = artwork::read(&expected, &|| true).unwrap().tint;
            assert!(
                until(|| {
                    let v = d.media_view.borrow();
                    d.media_client
                        .borrow()
                        .as_ref()
                        .and_then(|c| c.art(v.generation, v.track_revision))
                        .is_some_and(|a| {
                            [0, 8, 16].into_iter().all(|shift| {
                                ((expected >> shift) & 255u32).abs_diff((a.tint >> shift) & 255u32)
                                    <= 12
                            })
                        })
                }),
                "real GSMTC synthetic thumbnail from our owned session"
            );
            println!("ISLAND_ART_GSMTC_PASS=owned_silent_smtc_metadata_thumbnail");
        }
        let fixed_supported = until(|| {
            sessions(&manager).ok().is_some_and(|l| {
                l.sessions
                    .iter()
                    .filter(|s| {
                        s.SourceAppUserModelId()
                            .ok()
                            .is_some_and(|v| v.to_string_lossy() == app_id)
                    })
                    .count()
                    == 1
            })
        });
        if fixed_supported {
            assert!(
                until(|| d
                    .media_view
                    .borrow()
                    .listed
                    .iter()
                    .filter(|r| r.source == app_id)
                    .count()
                    == 1),
                "real list independently qualified but adapter must expose row"
            );
            let view = d.media_view.borrow().clone();
            let row = view.listed.iter().find(|r| r.source == app_id).unwrap();
            println!(
                "ISLAND_MEDIA_SINGLE_IDENTITY=canonical_current_row_match_{}",
                row.current
            );
            let cookie = d.media_client.borrow().as_ref().unwrap().cookie;
            assert!(d.media_select(
                cookie,
                Select {
                    generation: view.generation,
                    choice: Choice::Session(row.id)
                }
            ));
            assert!(until(|| {
                let v = d.media_view.borrow();
                v.mode == Mode::Fixed
                    && v.title == "NEXORA synthetic cue (silent)"
                    && v.source == app_id
                    && v.actions == Action::Pause.bit()
                    && v.listed.iter().any(|r| r.selected && r.id == row.id)
            }));
            assert!(
                !d.media_client.borrow().as_ref().unwrap().select(Select {
                    generation: view.generation,
                    choice: Choice::FollowWindows
                }),
                "stale picker revision refused"
            );
            assert!(
                rx.try_recv().is_err(),
                "selection itself sends no playback request"
            );
        } else {
            println!(
                "ISLAND_MEDIA_SELECTION_SINGLE_NOT_RUN=fixture_absent_from_independently_qualified_bounded_list"
            );
        }
        let generation = island.data.media_view.borrow().generation;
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
        let press = |action: Action, button: Button| {
            let mut shown = 0;
            assert!(
                until(|| {
                    unsafe { UpdateWindow(w) };
                    let v = d.media_view.borrow();
                    let req = Request {
                        generation: d.media_presented.get(),
                        action,
                    };
                    let client = d.media_client.borrow();
                    let c = client.as_ref().unwrap();
                    let mailbox = c.mailbox.lock().unwrap_or_else(|e| e.into_inner());
                    let input_ready = !mailbox.busy
                        && !c.signal.dirty.load(Ordering::Acquire)
                        && mailbox.snapshot.generation == d.media_presented.get()
                        && d.drawn
                            .get()
                            .is_some_and(|(p, _, _)| p == crate::tray::island::Page::Music);
                    if input_ready
                        && v.source == app_id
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
                    d.test_point(crate::tray::island::Target::Transport(action)),
                );
            }

            println!(
                "ISLAND_MEDIA_INPUT=action_{action:?};ack_{};mode_{:?};generation_{}",
                d.media_view.borrow().result,
                d.media_view.borrow().mode,
                shown
            );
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
        press(Action::Pause, Button::Pause);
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
        press(Action::Play, Button::Play);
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
        press(Action::Previous, Button::Previous);
        press(Action::Next, Button::Next);
        // A real owner-created timeline; no audio and no OS-wide input. A provider which
        // does not advertise seek may still report duration; do not call transport in that case.
        {
            use windows::Foundation::TimeSpan;
            use windows::Media::{
                PlaybackPositionChangeRequestedEventArgs,
                SystemMediaTransportControlsTimelineProperties,
            };
            let span = |seconds: i64| TimeSpan {
                Duration: seconds * 10_000_000,
            };
            let timeline =
                SystemMediaTransportControlsTimelineProperties::new().expect("synthetic timeline");
            timeline.SetStartTime(span(0)).unwrap();
            timeline.SetEndTime(span(90)).unwrap();
            timeline.SetMinSeekTime(span(0)).unwrap();
            timeline.SetMaxSeekTime(span(90)).unwrap();
            timeline.SetPosition(span(21)).unwrap();
            let (send, events) = mpsc::sync_channel(2);
            let token = fixture
                .0
                .PlaybackPositionChangeRequested(&TypedEventHandler::<
                    Smtc,
                    PlaybackPositionChangeRequestedEventArgs,
                >::new(move |_, args| {
                    if let Some(ticks) = args
                        .as_ref()
                        .and_then(|a| a.RequestedPlaybackPosition().ok())
                    {
                        let _ = send.try_send(ticks.Duration);
                    }
                    Ok(())
                }))
                .expect("owned seek callback");
            fixture.0.UpdateTimelineProperties(&timeline).unwrap();
            // Explicit refresh also supports sources which omit timeline events.
            d.media_client.borrow().as_ref().unwrap().refresh();
            assert!(
                until(|| {
                    let v = d.media_view.borrow();
                    v.source == app_id
                        && v.album == "NEXORA silent album"
                        && v.timeline.is_some_and(|t| {
                            t.duration_ms() == 90_000 && (21_000..25_000).contains(&t.elapsed_ms())
                        })
                }),
                "verified synthetic timeline after update"
            );
            let view = d.media_view.borrow().clone();
            let req = Seek {
                generation: view.generation,
                elapsed_ms: 42_000,
            };
            assert!(!d.media_client.borrow().as_ref().unwrap().seek(Seek {
                generation: 0,
                ..req
            }));
            assert!(!d.media_client.borrow().as_ref().unwrap().seek(Seek {
                elapsed_ms: 90_001,
                ..req
            }));
            assert!(events.try_recv().is_err());
            if view.accepts_seek(req) {
                assert!(
                    until(|| {
                        unsafe { UpdateWindow(w) };
                        d.seek_painted.get().is_some()
                    }),
                    "exact seek control painted"
                );
                use crate::tray::island::{Target, scene};
                // Stale client cookie must not send a request, even on an otherwise valid frame.
                let (cookie, generation, old_t) = d.seek_painted.get().unwrap();
                d.seek_painted
                    .set(Some((cookie.wrapping_add(1), generation, old_t)));
                let point = d.test_point(Target::MediaSeek);
                unsafe {
                    SendMessageW(w, 0x202, 0, point);
                }
                assert!(events.try_recv().is_err(), "stale cookie sent nothing");
                assert!(until(|| {
                    unsafe { UpdateWindow(w) };
                    d.seek_painted.get().is_some()
                }));
                let t = d.seek_painted.get().unwrap().2;
                let seek = scene::media_seek(d.logical(d.size.get().0), d.media_layout.get());
                let target_x = d.dip((seek.l + seek.r) / 2);
                let left = d.dip(seek.l);
                let right = d.dip(seek.r);
                let expected = t
                    .seek_ticks(t.duration_ms() * (target_x - left) as i64 / (right - left) as i64)
                    .unwrap();
                let point = d.test_point(Target::MediaSeek);
                unsafe {
                    SendMessageW(w, 0x202, 0, point);
                }
                assert!(
                    until(|| events.try_recv() == Ok(expected)),
                    "actual owned seek callback with precise clicked fraction"
                );
                assert!(until(|| d.media_view.borrow().generation != generation));
                println!(
                    "ISLAND_SEEK_PASS=owned_rendered_click_callback;stale_cookie_and_old_generation_and_outside_refused"
                );
            } else {
                println!("ISLAND_SEEK_NOT_RUN=synthetic_provider_did_not_expose_seek_capability");
            }
            fixture
                .0
                .RemovePlaybackPositionChangeRequested(token)
                .unwrap();
            println!("ISLAND_TIMELINE_PASS=synthetic_album_duration_90s_elapsed_21s");
        }
        {
            use crate::tray::island::Target;
            use std::io::Write;
            let path = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
                .join(format!("nexora-island-lyrics-{}.lrc", std::process::id()));
            struct Cleanup(std::path::PathBuf);
            impl Drop for Cleanup {
                fn drop(&mut self) {
                    let _ = std::fs::remove_file(&self.0);
                }
            }
            let mut f = std::fs::OpenOptions::new()
                .write(true)
                .create_new(true)
                .open(&path)
                .unwrap();
            let _clean = Cleanup(path.clone());
            f.write_all(b"[00:01]Local file test first line\n[00:20]Second QA marker\n[00:44]Third QA marker").unwrap();
            drop(f);
            let cancelled = std::sync::atomic::AtomicBool::new(true);
            assert!(nexora_cleanup::read_selected_local_lyrics(&path, &cancelled).is_err());
            let no_cancel = std::sync::atomic::AtomicBool::new(false);
            assert!(
                nexora_cleanup::read_selected_local_lyrics(&path.with_extension("bin"), &no_cancel)
                    .is_err()
            );
            assert!(
                nexora_cleanup::read_selected_local_lyrics(
                    std::path::Path::new(r"\\server\share\a.lrc"),
                    &no_cancel
                )
                .is_err()
            );
            // The owned publisher now acknowledges its new sampled position. No app-side
            // invented clock: the actual Windows timeline must become 21 seconds again.
            use windows::Foundation::TimeSpan;
            use windows::Media::SystemMediaTransportControlsTimelineProperties;
            let span = |sec: i64| TimeSpan {
                Duration: sec * 10_000_000,
            };
            let published = SystemMediaTransportControlsTimelineProperties::new().unwrap();
            published.SetStartTime(span(0)).unwrap();
            published.SetEndTime(span(90)).unwrap();
            published.SetMinSeekTime(span(0)).unwrap();
            published.SetMaxSeekTime(span(90)).unwrap();
            published.SetPosition(span(21)).unwrap();
            fixture.0.SetPlaybackStatus(LocalStatus::Paused).unwrap();
            fixture.0.UpdateTimelineProperties(&published).unwrap();
            d.media_client.borrow().as_ref().unwrap().refresh();
            assert!(until(|| d
                .media_view
                .borrow()
                .timeline
                .is_some_and(|t| (21_000..=21_500).contains(&t.elapsed_ms()))));
            let key = d.track_key().expect("owned track after seek");
            d.lyric_pending.replace(Some(
                crate::tray::island::lyrics_pick::own_fixture(key, &path)
                    .expect("bounded own path load"),
            ));
            d.poll_lyrics();
            let mut local = d.local_lyrics.borrow_mut();
            assert_eq!(local.reconcile(Some(key)).unwrap().lines.len(), 3);
            drop(local);
            d.media_layout
                .set(crate::island_media_center::MediaLayout::LyricsOnly);
            d.redraw();
            unsafe { UpdateWindow(w) };
            assert!(d.local_lyrics.borrow_mut().reconcile(Some(key)).is_some());
            unsafe { SendMessageW(w, 0x202, 0, d.test_point(Target::LyricOffset(250))) };
            assert_eq!(d.lyric_offset.get(), 250);
            let elapsed = d.media_view.borrow().timeline.unwrap().elapsed_ms();
            assert_eq!(
                d.local_lyrics
                    .borrow_mut()
                    .reconcile(Some(key))
                    .unwrap()
                    .active_line(elapsed, 250),
                Some(1)
            );

            let out = std::path::PathBuf::from(std::env::var_os("RUNNER_TEMP").unwrap())
                .join("media-lyrics-loaded-bmp");
            std::fs::create_dir(&out).unwrap();
            // Only own synthetic SMTC + own synthetic file. No system media.
            let capture_lyrics = |filename: &str| {
                if std::env::var("NEXORA_ISLAND_ART_QA").as_deref() == Ok("1") {
                    assert!(matches!(
                        std::env::var("GITHUB_REF").as_deref(),
                        Ok("refs/heads/design/island-31-media-art"
                            | "refs/heads/design/island-3-1-liquid-motion"
                            | "refs/heads/design/island-3-1-1-physical-polish"
                            | "refs/heads/design/island-3-1-2-living-glass"
                            | "refs/heads/design/island-3-1-3-art-qa"
                            | "refs/heads/design/island-3-1-4-premium-motion-living-glass"
                            | "refs/heads/design/island-3-1-5-motion-composition-final-art"
                            | "refs/heads/design/island-3-1-6-final-readiness"
                            | "refs/heads/design/island-3-1-7-visual-perfection"
                            | "refs/heads/design/island-3-1-8-visual-performance")
                    ));
                    // The V3.1 window uses per-pixel layered presentation rather than an HWND region.
                    // Require the owned SMTC identity again and capture the real successful layered frame.
                    assert_eq!(d.media_view.borrow().source, app_id);
                    assert!(
                        d.media_view
                            .borrow()
                            .title
                            .starts_with("NEXORA synthetic cue")
                    );
                    assert_eq!(d.page.get(), crate::tray::island::scene::Page::Music);
                    let old = d
                        .reference_clock
                        .replace(Some([2026, 12, 0, 30, 22, 48, 0, 0]));
                    crate::tray::island::liquid_qa::capture_art(
                        d,
                        &out,
                        filename.strip_suffix(".bmp").unwrap(),
                    );
                    d.reference_clock.set(old);
                } else {
                    crate::tray::island::reference_qa::capture(&island, &out, filename);
                }
            };
            unsafe { UpdateWindow(w) };
            capture_lyrics("lyrics-loaded.bmp");
            // A provider whose timeline becomes unavailable retains its local lyric text
            // without a fake active line. Publish a real zero-length timeline.
            let unavailable = SystemMediaTransportControlsTimelineProperties::new().unwrap();
            fixture.0.UpdateTimelineProperties(&unavailable).unwrap();
            d.media_client.borrow().as_ref().unwrap().refresh();
            assert!(until(|| d.media_view.borrow().timeline.is_none()));
            assert!(d.local_lyrics.borrow_mut().reconcile(Some(key)).is_some());
            unsafe { UpdateWindow(w) };
            capture_lyrics("lyrics-no-position.bmp");
            println!(
                "ISLAND_LYRICS_ACTIVE_PASS=actual_windows_sample_21s;second_row_active;missing_position_no_highlight"
            );

            d.media_layout
                .set(crate::island_media_center::MediaLayout::Split);
            d.revoke_lyrics();
            assert!(d.local_lyrics.borrow_mut().reconcile(Some(key)).is_none());
            println!(
                "ISLAND_LYRICS_PASS=actual_owned_ntfs_loader;local_parser_and_attachment;offset_click;revocation;dialog_manual_NOT_RUN"
            );
        }
        if fixed_supported {
            island.hide_for_game(true);
            assert!(
                until(|| !ACTIVE.load(Ordering::Acquire)),
                "hidden fixed media unsubscribes"
            );
            island.hide_for_game(false);
            assert!(until(|| {
                let v = d.media_view.borrow();
                v.mode == Mode::ChooseAgain && v.generation != 0 && v.list_known
            }));
            assert_eq!(
                d.media_view.borrow().actions,
                0,
                "lost fixed identity must not follow Windows implicitly after restart"
            );
            assert!(rx.try_recv().is_err());
            let generation = d.media_view.borrow().generation;
            let cookie = d.media_client.borrow().as_ref().unwrap().cookie;
            assert!(d.media_select(
                cookie,
                Select {
                    generation,
                    choice: Choice::FollowWindows
                }
            ));
            assert!(until(|| {
                let v = d.media_view.borrow();
                v.mode == Mode::FollowWindows
                    && v.source == app_id
                    && v.title == "NEXORA synthetic cue 2"
            }));
            println!(
                "ISLAND_MEDIA_SELECTION_SINGLE_PASS=actual_fixed_commands_stale_generation_pause_reopen_requires_choice_explicit_follow"
            );
        }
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
    // Same-process two owned HWNDs. Some Windows versions coalesce SMTC per app;
    // if two genuinely separate current/listed objects cannot be qualified, report
    // NOT_RUN rather than using a real player, additional process, or fake provider.
    struct FixtureWindow(Raw);
    impl FixtureWindow {
        fn open() -> Option<Self> {
            use crate::tray::{CreateWindowExW, GetModuleHandleW, wide};
            let w = unsafe {
                CreateWindowExW(
                    0x0800_0080,
                    wide("STATIC").as_ptr(),
                    wide("NEXORA SMTC QA").as_ptr(),
                    0x9000_0000,
                    0,
                    0,
                    1,
                    1,
                    std::ptr::null_mut(),
                    std::ptr::null_mut(),
                    GetModuleHandleW(std::ptr::null()),
                    std::ptr::null_mut(),
                )
            };
            (!w.is_null()).then_some(Self(w))
        }
    }
    impl Drop for FixtureWindow {
        fn drop(&mut self) {
            unsafe { crate::tray::DestroyWindow(self.0) };
        }
    }
    fn synthetic(window: Raw, title: &str) -> windows::core::Result<(Fixture, Receiver<Button>)> {
        let api = factory::<Smtc, ISystemMediaTransportControlsInterop>()?;
        let mut f = Fixture(unsafe { api.GetForWindow::<Smtc>(HWND(window)) }?, None);
        f.0.SetIsPlayEnabled(true)?;
        f.0.SetIsPauseEnabled(true)?;
        f.0.SetIsPreviousEnabled(false)?;
        f.0.SetIsNextEnabled(false)?;
        f.0.SetPlaybackStatus(LocalStatus::Playing)?;
        let updater = f.0.DisplayUpdater()?;
        updater.SetType(MediaPlaybackType::Music)?;
        let p = updater.MusicProperties()?;
        p.SetTitle(&HSTRING::from(title))?;
        p.SetArtist(&HSTRING::from("Synthetic QA"))?;
        updater.Update()?;
        let (tx, rx) = mpsc::sync_channel(4);
        f.1 = Some(f.0.ButtonPressed(&TypedEventHandler::<
            Smtc,
            SystemMediaTransportControlsButtonPressedEventArgs,
        >::new(move |_, args| {
            if let Some(b) = args.as_ref().and_then(|a| a.Button().ok()) {
                let _ = tx.try_send(b);
            }
            Ok(())
        }))?);
        f.0.SetIsEnabled(true)?;
        Ok((f, rx))
    }
    #[test]
    #[ignore = "same-process two synthetic owned SMTC windows on explicitly hosted Windows only"]
    fn native_media_selection_two_owned_sessions() {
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
        let app_id = format!("Nexora.QA.SMTC.Multi.{}", std::process::id());
        assert!(
            unsafe { SetCurrentProcessExplicitAppUserModelID(crate::tray::wide(&app_id).as_ptr()) }
                >= 0
        );
        let (wake, _) = mpsc::sync_channel(1);
        let signal = Signal {
            stop: AtomicBool::new(false),
            dirty: AtomicBool::new(false),
            timeline_dirty: AtomicBool::new(false),
            topology: AtomicU64::new(1),
            track_revision: AtomicU64::new(1),
            art_window: Default::default(),
            wake,
        };
        let Some(manager) = Manager::RequestAsync()
            .ok()
            .and_then(|op| bounded(op, &signal))
        else {
            println!("ISLAND_MEDIA_MULTI_NOT_RUN=manager_unavailable");
            return;
        };
        // Never start test interaction if a non-fixture session is already present.
        if !sessions(&manager)
            .ok()
            .is_some_and(|l| l.sessions.is_empty() && !l.truncated)
        {
            println!("ISLAND_MEDIA_MULTI_NOT_RUN=nonempty_or_unavailable_preflight");
            return;
        }
        let Some(wa) = FixtureWindow::open() else {
            println!("ISLAND_MEDIA_MULTI_NOT_RUN=helper_a_unavailable");
            return;
        };
        let Some(wb) = FixtureWindow::open() else {
            println!("ISLAND_MEDIA_MULTI_NOT_RUN=helper_b_unavailable");
            return;
        };
        let a_title = "NEXORA multi synthetic A";
        let b_title = "NEXORA multi synthetic B";
        let (a, ra) = match synthetic(wa.0, a_title) {
            Ok(f) => f,
            Err(e) => {
                println!(
                    "ISLAND_MEDIA_MULTI_NOT_RUN=fixture_a_hresult_{:08x}",
                    e.code().0
                );
                return;
            }
        };
        let (b, rb) = match synthetic(wb.0, b_title) {
            Ok(f) => f,
            Err(e) => {
                println!(
                    "ISLAND_MEDIA_MULTI_NOT_RUN=fixture_b_hresult_{:08x}",
                    e.code().0
                );
                return;
            }
        };
        let owns = |session: &Session| {
            session
                .SourceAppUserModelId()
                .ok()
                .is_some_and(|v| v.to_string_lossy() == app_id)
        };
        if !until(|| {
            sessions(&manager).ok().is_some_and(|l| {
                l.sessions.len() == 2 && !l.truncated && l.sessions.iter().all(owns)
            })
        }) {
            println!("ISLAND_MEDIA_MULTI_NOT_RUN=two_distinct_same_process_smtc_not_exposed");
            return;
        }
        let list = sessions(&manager).expect("qualified pair");
        let canonical_current_overlap = current(&manager)
            .ok()
            .flatten()
            .is_some_and(|cur| list.sessions.contains(&cur));
        let canonical_fresh_overlap = sessions(&manager).ok().map_or(0, |fresh| {
            fresh
                .sessions
                .iter()
                .filter(|s| list.sessions.contains(s))
                .count()
        });
        println!(
            "ISLAND_MEDIA_MULTI_IDENTITY=canonical_current_in_list_{}_fresh_list_overlap_{}_of_2",
            canonical_current_overlap, canonical_fresh_overlap
        );

        // Metadata queried only for the two exact test app sessions, never external.
        if !list.sessions.iter().all(owns) {
            println!("ISLAND_MEDIA_MULTI_NOT_RUN=fixture_identity_changed");
            return;
        }
        let get_title = |s: &Session| {
            if !owns(s) {
                return None;
            }
            bounded(s.TryGetMediaPropertiesAsync().ok()?, &signal)?
                .Title()
                .ok()
                .map(|t| t.to_string_lossy())
        };
        let mut titles: Vec<_> = list.sessions.iter().filter_map(get_title).collect();
        titles.sort();
        if titles != [a_title, b_title] {
            println!("ISLAND_MEDIA_MULTI_NOT_RUN=fixture_titles_not_distinct");
            return;
        }
        let Some(initial_title) = current(&manager)
            .ok()
            .flatten()
            .as_ref()
            .and_then(get_title)
        else {
            println!("ISLAND_MEDIA_MULTI_NOT_RUN=fixture_current_not_qualified");
            return;
        };
        if initial_title != a_title && initial_title != b_title {
            println!("ISLAND_MEDIA_MULTI_NOT_RUN=fixture_current_not_qualified");
            return;
        }
        let expected = if initial_title == a_title {
            b_title
        } else {
            a_title
        };
        let island = Island::open(false).expect("test owned Island");
        island.reduced();
        island.toggle_pin();
        island.toggle_media();
        let d = &island.data;
        let w = d.window.get();
        assert!(
            until(|| {
                let v = d.media_view.borrow();
                v.mode == Mode::FollowWindows
                    && v.source == app_id
                    && v.title == initial_title
                    && v.list_known
                    && v.listed.len() == 2
                    && v.listed.iter().all(|r| r.source == app_id)
            }),
            "adapter must expose both independently qualified sessions; current-row marker only if canonical identity matches"
        );
        let cookie = d.media_client.borrow().as_ref().unwrap().cookie;
        let first_view = d.media_view.borrow().clone();
        let choose = |id: u8| {
            let generation = d.media_view.borrow().generation;
            assert!(d.media_select(
                cookie,
                Select {
                    generation,
                    choice: Choice::Session(id)
                }
            ));
            assert!(
                until(|| {
                    let v = d.media_view.borrow();
                    v.mode == Mode::Fixed
                        && v.source == app_id
                        && (v.title == a_title || v.title == b_title)
                        && v.actions == Action::Pause.bit()
                        && v.listed.iter().any(|r| r.selected && r.id == id)
                }),
                "exact displayed row selected"
            );
            assert!(
                !d.media_client.borrow().as_ref().unwrap().select(Select {
                    generation,
                    choice: Choice::Session(id)
                }),
                "old list generation rejected"
            );
            assert!(
                ra.try_recv().is_err() && rb.try_recv().is_err(),
                "selection never sends playback"
            );
        };
        // If current cannot be exactly correlated with a list wrapper, the user may select
        // a row and inspect its title without any playback. Both own fixture IDs qualify.
        let first = first_view.listed.iter().find(|r| !r.current).unwrap().id;
        choose(first);
        if d.media_view.borrow().title == initial_title {
            let other_id = d
                .media_view
                .borrow()
                .listed
                .iter()
                .find(|r| r.id != first)
                .unwrap()
                .id;
            choose(other_id);
        }
        assert!(
            d.media_view.borrow().title == expected && d.media_view.borrow().source == app_id,
            "noncurrent selected fixture title"
        );
        assert!(
            ra.try_recv().is_err() && rb.try_recv().is_err(),
            "selection did not invoke controls"
        );
        assert_eq!(
            current(&manager)
                .ok()
                .flatten()
                .as_ref()
                .and_then(get_title)
                .as_deref(),
            Some(initial_title.as_str()),
            "OS current remains original fixture before fixed control"
        );
        let prior_generation = d.media_view.borrow().generation;
        unsafe { UpdateWindow(w) };
        assert_eq!(d.media_presented.get(), prior_generation);
        assert!(
            d.media_view.borrow().title == expected && d.media_view.borrow().source == app_id,
            "qualified fixture before local command"
        );
        // Synchronous dispatch to only our window keeps the displayed identity fixed.
        // Worker still revalidates exact COM membership before dispatching own Pause.
        unsafe {
            SendMessageW(
                w,
                0x202,
                0,
                d.test_point(crate::tray::island::Target::Transport(Action::Pause)),
            );
        }
        let (victim, window, victim_rx, other, other_window, other_rx) = if expected == a_title {
            (a, wa, ra, b, wb, rb)
        } else {
            (b, wb, rb, a, wa, ra)
        };
        let mut button = None;
        assert!(
            until(|| match victim_rx.try_recv() {
                Ok(e) => {
                    button = Some(e);
                    true
                }
                Err(_) => false,
            }),
            "fixed non-current fixture action"
        );
        assert_eq!(button, Some(Button::Pause));
        assert!(
            other_rx.try_recv().is_err(),
            "current/other fixture never receives fixed command"
        );
        assert!(until(
            || d.media_view.borrow().generation != prior_generation
        ));
        // Remove exact chosen fixture; surviving same-app session must not be substituted.
        println!("ISLAND_MEDIA_MULTI_FIXED_PASS=actual_two_sessions_noncurrent_exact_control");
        drop(victim);
        drop(window);
        if !until(|| {
            sessions(&manager)
                .ok()
                .is_some_and(|l| l.sessions.len() == 1 && l.sessions.iter().all(owns))
        }) {
            println!("ISLAND_MEDIA_MULTI_NOT_RUN=fixture_removal_not_observable");
            return;
        }
        assert!(
            until(|| {
                let v = d.media_view.borrow();
                v.mode == Mode::ChooseAgain && v.actions == 0 && v.listed.len() == 1
            }),
            "removed chosen session never rebounds to other same-app object"
        );
        assert!(other_rx.try_recv().is_err());
        let view = d.media_view.borrow().clone();
        assert!(d.media_select(
            cookie,
            Select {
                generation: view.generation,
                choice: Choice::FollowWindows
            }
        ));
        assert!(
            until(|| {
                let v = d.media_view.borrow();
                v.mode == Mode::FollowWindows && v.title == initial_title && v.source == app_id
            }),
            "explicit follow restores remaining fixture only"
        );
        assert!(other_rx.try_recv().is_err());
        d.toggle_media();
        assert!(until(|| !ACTIVE.load(Ordering::Acquire)));
        drop(other);
        drop(other_window);
        drop(island);
        println!(
            "ISLAND_MEDIA_MULTI_PASS=two_real_same_app_sessions_noncurrent_fixed_control_removal_fence_explicit_follow"
        );
    }
}
