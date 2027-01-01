//! Default-off UI/broker seam. UI only queues metadata or explicit actions;
//! all launch, read, process exit verification, pruning and filtering run on
//! private broker. No product renderer, hotkey or setup command invokes this yet.
#![allow(dead_code)]
use super::{
    clipboard_worker::{self, Cancel, Worker, WorkerCopy, WorkerResult},
    package::StudioPackage,
};
use crate::island_model::clipboard::{
    Capture, History, Kind, Toast, ToastKind, ToastStamp, toast_text,
};
use crate::island_model::clipboard_worker_wire::CopyStatus;
use std::ffi::c_void;
use std::marker::PhantomData;
use std::rc::Rc;
use std::sync::atomic::{AtomicBool, AtomicU8, AtomicU64, Ordering};
use std::sync::{
    Arc, Mutex, TryLockError,
    mpsc::{self, Receiver, RecvTimeoutError, SyncSender},
};
use std::thread;
use std::time::{Duration, Instant};
type Raw = *mut c_void;
const MAX_ROWS: usize = 20;
const MAX_PREVIEW_CHARS: usize = 120;
static NEXT_SESSION: AtomicU64 = AtomicU64::new(1);
pub(crate) const WM_CLIPBOARDUPDATE: u32 = 0x031D;
#[link(name = "user32")]
unsafe extern "system" {
    fn AddClipboardFormatListener(w: Raw) -> i32;
    fn RemoveClipboardFormatListener(w: Raw) -> i32;
    fn GetClipboardSequenceNumber() -> u32;
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Token {
    pub(crate) session: u64,
    pub(crate) epoch: u64,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum State {
    Starting,
    Ready,
    Revoked,
    Unavailable,
    RetirementUnproven,
    Stopped,
}
const STARTING: u8 = 0;
const READY: u8 = 1;
const REVOKED: u8 = 2;
const UNAVAILABLE: u8 = 3;
const UNPROVEN: u8 = 4;
const STOPPED: u8 = 5;
fn state(v: u8) -> State {
    match v {
        STARTING => State::Starting,
        READY => State::Ready,
        REVOKED => State::Revoked,
        UNAVAILABLE => State::Unavailable,
        UNPROVEN => State::RetirementUnproven,
        _ => State::Stopped,
    }
}
/// Payload-bearing row has no Debug or serialization. Revealed previews are
/// explicitly requested and bounded. UI must drop them immediately on revoke.
pub(crate) struct Row {
    pub(crate) id: u64,
    pub(crate) kind: Kind,
    pub(crate) pinned: bool,
    pub(crate) preview: Option<String>,
    pub(crate) expires_at: Instant,
}
pub(crate) enum Event {
    Changed {
        token: Token,
        count: usize,
        toast: Option<Toast>,
    },
    Snapshot {
        token: Token,
        request: u64,
        rows: Vec<Row>,
        total: usize,
    },
    FullText {
        token: Token,
        request: u64,
        id: u64,
        text: Option<String>,
        expires_at: Option<Instant>,
    },
}
impl Event {
    pub(crate) fn token(&self) -> Token {
        match self {
            Self::Changed { token, .. }
            | Self::Snapshot { token, .. }
            | Self::FullText { token, .. } => *token,
        }
    }
}
/// Outcome is metadata only and remains observable after a transport failure.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum CopyOutcome {
    Copied,
    NotCopied,
    Cleared,
    Unconfirmed,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct CopyNotice {
    pub(crate) token: Token,
    pub(crate) request: u64,
    pub(crate) outcome: CopyOutcome,
}
#[derive(Default)]
struct CopySlot {
    result: Mutex<Option<CopyNotice>>,
    ui_revoked: AtomicBool,
}
impl CopySlot {
    fn publish(&self, notice: CopyNotice) {
        if let Ok(mut slot) = self.result.lock()
            && !self.ui_revoked.load(Ordering::Acquire)
        {
            *slot = Some(notice);
        }
    }
    fn take(&self) -> Option<CopyNotice> {
        if self.ui_revoked.load(Ordering::Acquire) {
            return None;
        }
        let notice = self.result.try_lock().ok()?.take()?;
        (!self.ui_revoked.load(Ordering::Acquire)).then_some(notice)
    }
    fn clear_ui(&self) {
        self.ui_revoked.store(true, Ordering::Release);
        if let Ok(mut slot) = self.result.try_lock() {
            *slot = None;
        }
    }
}
enum Command {
    Sequence {
        token: Token,
        sequence: u32,
    },
    Snapshot {
        token: Token,
        request: u64,
        query: String,
        kind: Option<Kind>,
        reveal: bool,
    },
    FullText {
        token: Token,
        request: u64,
        id: u64,
    },
    Pin {
        token: Token,
        id: u64,
        on: bool,
    },
    Delete {
        token: Token,
        id: u64,
    },
    Copy {
        token: Token,
        request: u64,
        id: u64,
    },
}
impl Command {
    fn token(&self) -> Token {
        match self {
            Self::Sequence { token, .. }
            | Self::Snapshot { token, .. }
            | Self::FullText { token, .. }
            | Self::Pin { token, .. }
            | Self::Delete { token, .. }
            | Self::Copy { token, .. } => *token,
        }
    }
}
// Independent bounded slots: one explicit data response and one newest accepted
// toast (+latest row count). Renderer UI only try-locks; broker never waits on UI
// rendering (takes the slot briefly). No toast queue, disk or logging.
#[derive(Default)]
struct EventSlot {
    payload: Mutex<Option<Event>>,
    changed: Mutex<Option<(usize, Option<Toast>)>>,
}
impl EventSlot {
    fn publish(&self, cancel: &Cancel, event: Event) {
        if cancel.revoked() {
            return;
        }
        if let Event::Changed { count, toast, .. } = event {
            if let Ok(mut slot) = self.changed.lock() {
                if cancel.revoked() {
                    slot.take();
                    return;
                }
                let previous = slot.take().and_then(|(_, toast)| toast);
                *slot = Some((count, toast.or(previous)));
                if cancel.revoked() {
                    slot.take();
                }
            }
            return;
        }
        if let Ok(mut slot) = self.payload.try_lock()
            && !cancel.revoked()
            && slot.is_none()
        {
            *slot = Some(event)
        }
    }
    fn take(&self, token: Token) -> Option<Event> {
        if let Ok(mut slot) = self.payload.try_lock()
            && slot.is_some()
        {
            return slot.take();
        }
        let (count, toast) = self.changed.try_lock().ok()?.take()?;
        Some(Event::Changed {
            token,
            count,
            toast,
        })
    }
    fn clear_ui(&self) {
        if let Ok(mut slot) = self.changed.try_lock() {
            slot.take();
        }
        match self.payload.try_lock() {
            Ok(mut slot) => {
                drop(slot.take());
            }
            Err(TryLockError::Poisoned(e)) => {
                drop(e.into_inner().take());
            }
            Err(TryLockError::WouldBlock) => {}
        }
    }
    fn clear_broker(&self) {
        drop(
            self.changed
                .lock()
                .unwrap_or_else(|e| e.into_inner())
                .take(),
        );
        drop(
            self.payload
                .lock()
                .unwrap_or_else(|e| e.into_inner())
                .take(),
        );
    }
}
struct Outputs {
    events: Arc<EventSlot>,
    copies: Arc<CopySlot>,
}
pub(crate) struct Broker {
    token: Token,
    send: Option<SyncSender<Command>>,
    events: Arc<EventSlot>,
    copies: Arc<CopySlot>,
    cancel: Cancel,
    status: Arc<AtomicU8>,
    thread: Option<thread::JoinHandle<()>>,
}
impl Broker {
    /// Receives an already independently verified package clone at a safe
    /// setup boundary and the exclusively owned active History. Never opens
    /// clipboard directly, launches process or waits before returning.
    pub(super) fn start(package: StudioPackage, history: History) -> std::io::Result<Self> {
        Self::start_shared(Arc::new(package), history)
    }
    pub(super) fn start_shared(
        package: Arc<StudioPackage>,
        history: History,
    ) -> std::io::Result<Self> {
        if history.launch_permit().is_none() {
            return Err(std::io::ErrorKind::PermissionDenied.into());
        }
        let session = NEXT_SESSION
            .try_update(Ordering::AcqRel, Ordering::Acquire, |x| x.checked_add(1))
            .map_err(|_| std::io::ErrorKind::InvalidData)?;
        let token = Token {
            session,
            epoch: history.epoch(),
        };
        let cancel = Cancel::new();
        let status = Arc::new(AtomicU8::new(STARTING));
        let (send, queue) = mpsc::sync_channel(1);
        let events = Arc::new(EventSlot::default());
        let copies = Arc::new(CopySlot::default());
        let c = cancel.clone();
        let s = status.clone();
        let out = events.clone();
        let copy_out = copies.clone();
        let thread = thread::Builder::new()
            .name("clipboard-private-broker".into())
            .spawn(move || {
                run(
                    package,
                    history,
                    token,
                    c,
                    s,
                    queue,
                    Outputs {
                        events: out,
                        copies: copy_out,
                    },
                )
            })?;
        Ok(Self {
            token,
            send: Some(send),
            events,
            copies,
            cancel,
            status,
            thread: Some(thread),
        })
    }
    pub(crate) fn token(&self) -> Token {
        self.token
    }
    pub(crate) fn state(&self) -> State {
        state(self.status.load(Ordering::Acquire))
    }
    pub(crate) fn active(&self) -> bool {
        !self.cancel.revoked() && self.state() == State::Ready
    }
    fn put(&self, c: Command) -> bool {
        self.active()
            && c.token() == self.token
            && self.send.as_ref().is_some_and(|s| s.try_send(c).is_ok())
    }
    pub(crate) fn enqueue_sequence(&self, sequence: u32) -> bool {
        sequence != 0
            && self.put(Command::Sequence {
                token: self.token,
                sequence,
            })
    }
    pub(crate) fn snapshot(
        &self,
        request: u64,
        query: &str,
        kind: Option<Kind>,
        reveal: bool,
    ) -> bool {
        request != 0
            && query.len() <= 256
            && self.put(Command::Snapshot {
                token: self.token,
                request,
                query: query.into(),
                kind,
                reveal,
            })
    }
    pub(crate) fn full_text_explicit(&self, request: u64, id: u64) -> bool {
        request != 0
            && id != 0
            && self.put(Command::FullText {
                token: self.token,
                request,
                id,
            })
    }
    pub(crate) fn pin(&self, id: u64, on: bool) -> bool {
        id != 0
            && self.put(Command::Pin {
                token: self.token,
                id,
                on,
            })
    }
    pub(crate) fn delete(&self, id: u64) -> bool {
        id != 0
            && self.put(Command::Delete {
                token: self.token,
                id,
            })
    }
    /// Explicit scoped recopy only; never from a capture notification.
    pub(crate) fn copy_explicit(&self, request: u64, id: u64) -> bool {
        request != 0
            && id != 0
            && self.put(Command::Copy {
                token: self.token,
                request,
                id,
            })
    }
    pub(crate) fn copy_notice(&self) -> Option<CopyNotice> {
        let notice = self.copies.take()?;
        (notice.token == self.token).then_some(notice)
    }
    pub(crate) fn try_event(&self) -> Option<Event> {
        if !self.active() {
            return None;
        }
        let mut event = self.events.take(self.token)?;
        let now = Instant::now();
        match &mut event {
            Event::Changed { toast, .. } if toast.as_ref().is_some_and(|t| t.expires(now)) => {
                *toast = None
            }
            Event::Snapshot { rows, .. } => rows.retain(|r| now < r.expires_at),
            Event::FullText {
                text, expires_at, ..
            } if expires_at.is_none_or(|at| now >= at) => *text = None,
            _ => {}
        }
        (self.active() && event.token() == self.token).then_some(event)
    }
    /// UI must drop rendered contents and its SeqListener immediately, then
    /// call revoke. Clearing or reconfiguration requires a fresh explicit
    /// broker session/listener baseline; never auto-restart after a failure.
    pub(crate) fn revoke(&mut self) {
        self.cancel.revoke();
        let _ = self
            .status
            .compare_exchange(READY, REVOKED, Ordering::AcqRel, Ordering::Acquire);
        let _ =
            self.status
                .compare_exchange(STARTING, REVOKED, Ordering::AcqRel, Ordering::Acquire);
        self.events.clear_ui();
        self.copies.clear_ui();
        drop(self.send.take());
    }
    /// Nonblocking terminal observation. Do not join a running broker.
    pub(crate) fn stopped(&self) -> bool {
        self.thread.as_ref().is_none_or(|t| t.is_finished())
    }
}
impl Drop for Broker {
    fn drop(&mut self) {
        self.revoke();
    }
}
fn send_event(cancel: &Cancel, tx: &EventSlot, event: Event) {
    tx.publish(cancel, event);
}
fn changed(h: &mut History, token: Token, c: &Cancel, tx: &EventSlot, toast: Option<Toast>) {
    let count = h.find("", None, Instant::now()).len();
    send_event(
        c,
        tx,
        Event::Changed {
            token,
            count,
            toast,
        },
    );
}
fn run(
    package: Arc<StudioPackage>,
    mut history: History,
    token: Token,
    cancel: Cancel,
    status: Arc<AtomicU8>,
    queue: Receiver<Command>,
    outputs: Outputs,
) {
    let Outputs { events, copies } = outputs;
    let Some(permit) = history.launch_permit() else {
        status.store(UNAVAILABLE, Ordering::Release);
        return;
    };
    let mut worker = match Worker::start_cancellable(&package, &permit, cancel.clone()) {
        Ok(w) => w,
        Err(e) => {
            history.disable();
            // Any launch failure remains off; startup errors explicitly carrying
            // unproven retirement remain distinguishable.
            let terminal = if clipboard_worker::retirement_unproven(&e) {
                UNPROVEN
            } else if status.load(Ordering::Acquire) == REVOKED {
                STOPPED
            } else {
                UNAVAILABLE
            };
            status.store(terminal, Ordering::Release);
            return;
        }
    };
    if cancel.revoked() {
        history.disable();
        status.store(
            if worker.retire() { STOPPED } else { UNPROVEN },
            Ordering::Release,
        );
        return;
    }
    if status
        .compare_exchange(STARTING, READY, Ordering::AcqRel, Ordering::Acquire)
        .is_err()
    {
        history.disable();
        status.store(
            if worker.retire() { STOPPED } else { UNPROVEN },
            Ordering::Release,
        );
        return;
    }
    let mut unavailable = false;
    while !cancel.revoked() {
        let next = if let Some(deadline) = history.next_expiry(Instant::now()) {
            let wait = deadline.saturating_duration_since(Instant::now());
            match queue.recv_timeout(wait) {
                Ok(c) => Some(c),
                Err(RecvTimeoutError::Timeout) => {
                    changed(&mut history, token, &cancel, &events, None);
                    None
                }
                Err(RecvTimeoutError::Disconnected) => break,
            }
        } else {
            match queue.recv() {
                Ok(c) => Some(c),
                Err(_) => break,
            }
        };
        let Some(next) = next else { continue };
        if cancel.revoked() || next.token() != token {
            break;
        }
        match next {
            Command::Sequence { sequence, .. } => {
                let now = Instant::now();
                let until = now + Duration::from_secs(4);
                match worker.read(&mut history, sequence) {
                    WorkerResult::Captured(Capture::Added(id) | Capture::Duplicate(id)) => {
                        if !cancel.revoked() {
                            let detailed = history.toast_mode().text();
                            let toast = history
                                .find("", None, Instant::now())
                                .into_iter()
                                .find(|row| row.id() == id)
                                .map(|r| Toast {
                                    stamp: ToastStamp {
                                        sequence,
                                        kind: r.kind().into(),
                                    },
                                    until,
                                    text: if detailed { toast_text(r.text()) } else { None },
                                    thumbnail: None,
                                    detailed,
                                });
                            if toast.is_some() {
                                changed(&mut history, token, &cancel, &events, toast);
                            }
                        }
                    }
                    WorkerResult::Image => {
                        let thumbnail = worker.take_thumbnail();
                        if !cancel.revoked() && history.toast_mode().images() {
                            changed(
                                &mut history,
                                token,
                                &cancel,
                                &events,
                                Some(Toast {
                                    stamp: ToastStamp {
                                        sequence,
                                        kind: ToastKind::Image,
                                    },
                                    until,
                                    text: None,
                                    thumbnail,
                                    detailed: true,
                                }),
                            );
                        }
                    }
                    WorkerResult::Captured(Capture::Rejected(_)) => {}
                    WorkerResult::Rejected(_) => {}
                    WorkerResult::Unavailable | WorkerResult::RetirementUnproven => {
                        unavailable = true;
                        break;
                    }
                }
            }
            Command::Snapshot {
                request,
                query,
                kind,
                reveal,
                ..
            } => {
                let ttl = history.launch_permit().unwrap().ttl();
                let matches = history.find(&query, kind, Instant::now());
                let total = matches.len();
                let rows = matches
                    .into_iter()
                    .take(MAX_ROWS)
                    .filter_map(|r| {
                        Some(Row {
                            id: r.id(),
                            kind: r.kind(),
                            pinned: r.pinned(),
                            preview: reveal
                                .then(|| r.text().chars().take(MAX_PREVIEW_CHARS).collect()),
                            expires_at: r.copied_at().checked_add(ttl)?,
                        })
                    })
                    .collect();
                send_event(
                    &cancel,
                    &events,
                    Event::Snapshot {
                        token,
                        request,
                        rows,
                        total,
                    },
                );
            }
            Command::FullText { request, id, .. } => {
                let ttl = history.launch_permit().unwrap().ttl();
                let row = history
                    .find("", None, Instant::now())
                    .into_iter()
                    .find(|r| r.id() == id);
                let expires_at = row.and_then(|r| r.copied_at().checked_add(ttl));
                let text = row.map(|r| r.text().to_owned());
                send_event(
                    &cancel,
                    &events,
                    Event::FullText {
                        token,
                        request,
                        id,
                        text,
                        expires_at,
                    },
                );
            }
            Command::Pin { id, on, .. } => {
                history.pin(id, on, Instant::now());
                changed(&mut history, token, &cancel, &events, None);
            }
            Command::Delete { id, .. } => {
                history.delete(id, Instant::now());
                changed(&mut history, token, &cancel, &events, None);
            }
            Command::Copy { request, id, .. } => {
                let (outcome, stop) = match worker.copy(&mut history, id) {
                    WorkerCopy::Known(CopyStatus::Copied) => (CopyOutcome::Copied, false),
                    WorkerCopy::Known(CopyStatus::Unavailable) => (CopyOutcome::NotCopied, false),
                    WorkerCopy::Known(CopyStatus::ClearedAfterFailure) => {
                        (CopyOutcome::Cleared, false)
                    }
                    WorkerCopy::NotStarted { .. } => (CopyOutcome::NotCopied, true),
                    WorkerCopy::Unconfirmed { .. } => (CopyOutcome::Unconfirmed, true),
                };
                copies.publish(CopyNotice {
                    token,
                    request,
                    outcome,
                });
                if stop {
                    unavailable = true;
                    break;
                }
            }
        }
    }
    history.disable();
    events.clear_broker();
    let proved = worker.retire();
    status.store(
        if !proved {
            UNPROVEN
        } else if unavailable {
            UNAVAILABLE
        } else {
            STOPPED
        },
        Ordering::Release,
    );
}
/// HWND listener-only UI seam. No OpenClipboard or payload retrieval in WndProc.
/// Drop before HWND destruction; no initial sequence or delayed events replay.
pub(crate) struct SequenceListener {
    window: Raw,
    sequence: u32,
    token: Token,
    _thread: PhantomData<Rc<()>>,
}
impl SequenceListener {
    /// Caller owns live HWND on its thread and a Ready explicit broker.
    pub(crate) unsafe fn start(window: Raw, broker: &Broker) -> Option<Self> {
        if window.is_null()
            || !broker.active()
            || unsafe { AddClipboardFormatListener(window) } == 0
        {
            return None;
        }
        let sequence = unsafe { GetClipboardSequenceNumber() };
        let v = Self {
            window,
            sequence,
            token: broker.token(),
            _thread: PhantomData,
        };
        (sequence != 0).then_some(v)
    }
    pub(crate) fn current(&self, sequence: u32) -> bool {
        sequence != 0
            && sequence == self.sequence
            && unsafe { GetClipboardSequenceNumber() } == sequence
    }
    pub(crate) fn on_update(&mut self, broker: &Broker) -> bool {
        if !broker.active() || broker.token() != self.token {
            return false;
        }
        let sequence = unsafe { GetClipboardSequenceNumber() };
        if sequence == 0 || sequence == self.sequence {
            return false;
        }
        self.sequence = sequence;
        broker.enqueue_sequence(sequence) // a busy slot is deliberately dropped
    }
}
impl Drop for SequenceListener {
    fn drop(&mut self) {
        unsafe {
            RemoveClipboardFormatListener(self.window);
        }
    }
}

#[cfg(test)]
mod event_slot_tests {
    use super::*;
    #[test]
    fn latest_generic_count_does_not_displace_bounded_response() {
        let slot = EventSlot::default();
        let cancel = Cancel::new();
        let token = Token {
            session: 1,
            epoch: 2,
        };
        slot.publish(
            &cancel,
            Event::Changed {
                token,
                count: 1,
                toast: Some(Toast {
                    stamp: ToastStamp {
                        sequence: 7,
                        kind: ToastKind::Text,
                    },
                    until: Instant::now() + Duration::from_secs(4),
                    text: None,
                    thumbnail: None,
                    detailed: false,
                }),
            },
        );
        slot.publish(
            &cancel,
            Event::Snapshot {
                token,
                request: 7,
                rows: Vec::new(),
                total: 1,
            },
        );
        slot.publish(
            &cancel,
            Event::Changed {
                token,
                count: 3,
                toast: None,
            },
        );
        assert!(matches!(
            slot.take(token),
            Some(Event::Snapshot { request: 7, .. })
        ));
        assert!(matches!(
            slot.take(token),
            Some(Event::Changed {
                count: 3,
                toast: Some(Toast {
                    stamp: ToastStamp {
                        kind: ToastKind::Text,
                        ..
                    },
                    ..
                }),
                ..
            })
        ));
        cancel.revoke();
        slot.clear_ui();
        slot.publish(
            &cancel,
            Event::Changed {
                token,
                count: 99,
                toast: None,
            },
        );
        assert!(slot.take(token).is_none());
    }
    #[test]
    fn terminal_copy_metadata_is_one_shot_and_ui_revocation_discards_it() {
        let slot = CopySlot::default();
        let token = Token {
            session: 9,
            epoch: 3,
        };
        let n = CopyNotice {
            token,
            request: 4,
            outcome: CopyOutcome::Unconfirmed,
        };
        slot.publish(n);
        assert_eq!(slot.take(), Some(n));
        assert_eq!(slot.take(), None);
        slot.publish(n);
        slot.clear_ui();
        slot.publish(n);
        assert_eq!(slot.take(), None);
    }
}
