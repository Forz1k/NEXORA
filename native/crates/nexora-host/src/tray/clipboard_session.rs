//! UI integration coordinator, default-off. Authenticated tray startup may
//! provide a verified package factory before WndProc; standalone always none.
//! No actual renderer route invokes this module yet.
#![allow(dead_code)]
use super::{
    clipboard_broker::{Broker, CopyNotice, Event, SequenceListener, State, WM_CLIPBOARDUPDATE},
    package::StudioPackage,
};
use crate::island_model::clipboard::{History, Kind, ToastMode};
use std::ffi::c_void;
use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use std::sync::Arc;
use std::time::Duration;
type Raw = *mut c_void;
#[link(name = "user32")]
unsafe extern "system" {
    fn GetWindowThreadProcessId(window: Raw, pid: *mut u32) -> u32;
    fn IsWindowVisible(window: Raw) -> i32;
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetCurrentThreadId() -> u32;
    fn OpenProcess(access: u32, inherit: i32, pid: u32) -> Raw;
    fn QueryFullProcessImageNameW(h: Raw, flags: u32, path: *mut u16, n: *mut u32) -> i32;
    fn GetProcessTimes(
        h: Raw,
        c: *mut [u32; 2],
        e: *mut [u32; 2],
        k: *mut [u32; 2],
        u: *mut [u32; 2],
    ) -> i32;
    fn WaitForSingleObject(h: Raw, ms: u32) -> u32;
}
/// An exact observed process/window selected by the user. This is no proof of
/// unchanged binary after consent; the history policy matches the shown exact
/// executable pathname and live matching owner+foreground at capture time.
/// No arbitrary path/user command can construct it.
pub(crate) struct AppCandidate {
    window: Raw,
    pid: u32,
    generation: u64,
    path: String,
}
impl AppCandidate {
    /// Call on an explicit app-selection action only, using HWND obtained by
    /// the UI from its visible app picker. Window/process metadata, no clipboard.
    pub(crate) fn observe(window: Raw) -> Option<Self> {
        if window.is_null() || unsafe { IsWindowVisible(window) } == 0 {
            return None;
        }
        let mut pid = 0;
        let tid = unsafe { GetWindowThreadProcessId(window, &mut pid) };
        if tid == 0 || pid == 0 {
            return None;
        }
        let raw = unsafe { OpenProcess(0x0010_1000, 0, pid) };
        if raw.is_null() || raw.addr() == usize::MAX {
            return None;
        }
        let process = unsafe { OwnedHandle::from_raw_handle(raw) };
        let q = process.as_raw_handle();
        if unsafe { WaitForSingleObject(q, 0) } != 258 {
            return None;
        }
        let mut buf = [0u16; 1024];
        let mut n = buf.len() as u32;
        if unsafe { QueryFullProcessImageNameW(q, 0, buf.as_mut_ptr(), &mut n) } == 0
            || n == 0
            || n as usize >= buf.len()
        {
            return None;
        }
        let path = String::from_utf16(&buf[..n as usize]).ok()?;
        let (mut c, mut e, mut k, mut u) = ([0; 2], [0; 2], [0; 2], [0; 2]);
        if unsafe { GetProcessTimes(q, &mut c, &mut e, &mut k, &mut u) } == 0 {
            return None;
        }
        let generation = (u64::from(c[1]) << 32) | u64::from(c[0]);
        let mut observed = 0;
        if generation == 0
            || unsafe { GetWindowThreadProcessId(window, &mut observed) } != tid
            || observed != pid
        {
            return None;
        }
        Some(Self {
            window,
            pid,
            generation,
            path,
        })
    }
    /// Display exact path and privacy warning before confirmation; never log.
    pub(crate) fn path(&self) -> &str {
        &self.path
    }
    fn still_selected(&self) -> bool {
        Self::observe(self.window).is_some_and(|v| {
            v.pid == self.pid
                && v.generation == self.generation
                && v.path.eq_ignore_ascii_case(&self.path)
        })
    }
}
#[derive(Clone)]
pub(crate) struct ClipboardFactory(Option<Arc<StudioPackage>>);
impl ClipboardFactory {
    pub(crate) fn standalone() -> Self {
        Self(None)
    }
    /// Only authenticated tray startup receives a real StudioPackage from
    /// existing exact WPF owner/identity verification; not from standalone args.
    /// Clone retained pins at setup before opening the UI.
    pub(super) fn authenticated(package: &StudioPackage) -> std::io::Result<Self> {
        Ok(Self(Some(Arc::new(package.clipboard_broker_package()?))))
    }
    pub(crate) fn available(&self) -> bool {
        self.0.is_some()
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum SessionState {
    Unavailable,
    Off,
    Starting,
    Active,
    Retiring,
    Blocked,
}
pub(crate) struct Session {
    factory: ClipboardFactory,
    broker: Option<Broker>,
    listener: Option<SequenceListener>,
    blocked: bool,
    failed: bool,
}
impl Session {
    pub(crate) fn new(factory: ClipboardFactory) -> Self {
        Self {
            factory,
            broker: None,
            listener: None,
            blocked: false,
            failed: false,
        }
    }
    pub(crate) fn state(&self) -> SessionState {
        if self.blocked {
            return SessionState::Blocked;
        }
        if !self.factory.available() {
            return SessionState::Unavailable;
        }
        match self.broker.as_ref().map(Broker::state) {
            None => {
                if self.failed {
                    SessionState::Unavailable
                } else {
                    SessionState::Off
                }
            }
            Some(State::Starting) => SessionState::Starting,
            Some(State::Ready) if self.listener.is_some() => SessionState::Active,
            Some(State::Ready) => SessionState::Starting,
            Some(State::RetirementUnproven) => SessionState::Blocked,
            Some(State::Unavailable) => SessionState::Unavailable,
            _ => SessionState::Retiring,
        }
    }
    /// Explicit per-session UI confirmation after displaying selected paths.
    /// No blanket allowlist; the supplied app candidates are revalidated.
    pub(crate) fn opt_in(
        &mut self,
        confirmed: bool,
        allow: &[AppCandidate],
        exclude: &[AppCandidate],
        limit: usize,
        ttl: Duration,
    ) -> bool {
        self.opt_in_with_toast(confirmed, allow, exclude, limit, ttl, ToastMode::Generic)
    }
    pub(crate) fn opt_in_with_toast(
        &mut self,
        confirmed: bool,
        allow: &[AppCandidate],
        exclude: &[AppCandidate],
        limit: usize,
        ttl: Duration,
        mode: ToastMode,
    ) -> bool {
        self.reap();
        let Some(package) = self.factory.0.as_ref() else {
            return false;
        };
        if self.blocked
            || self.broker.is_some()
            || !confirmed
            || allow.is_empty()
            || allow.len() > 32
            || exclude.len() > 32
            || !allow
                .iter()
                .chain(exclude)
                .all(AppCandidate::still_selected)
        {
            return false;
        }
        let mut h = History::default();
        if !h.opt_in_with_toast(
            allow.iter().map(|x| x.path.clone()).collect(),
            exclude.iter().map(|x| x.path.clone()).collect(),
            limit,
            ttl,
            mode,
        ) {
            return false;
        }
        let Ok(broker) = Broker::start_shared(package.clone(), h) else {
            return false;
        };
        self.failed = false;
        self.broker = Some(broker);
        true
    }
    /// After async Ready, on UI thread attach only metadata listener to exact
    /// own HWND. Do not attach a listener to an external app HWND.
    pub(crate) fn attach_ready(&mut self, window: Raw) -> bool {
        self.reap();
        let Some(broker) = self.broker.as_ref() else {
            return false;
        };
        if self.listener.is_some() {
            return broker.active();
        }
        if !broker.active() {
            return false;
        }
        let mut pid = 0;
        if unsafe { GetWindowThreadProcessId(window, &mut pid) } != unsafe { GetCurrentThreadId() }
            || pid != std::process::id()
        {
            self.revoke();
            return false;
        }
        self.listener = unsafe { SequenceListener::start(window, broker) };
        if self.listener.is_none() {
            self.revoke();
            return false;
        }
        true
    }
    pub(crate) fn on_message(&mut self, msg: u32) -> bool {
        if msg != WM_CLIPBOARDUPDATE {
            return false;
        }
        let (Some(listener), Some(broker)) = (self.listener.as_mut(), self.broker.as_ref()) else {
            return false;
        };
        listener.on_update(broker)
    }
    pub(crate) fn feedback_current(&self, sequence: u32) -> bool {
        self.state() == SessionState::Active
            && self.listener.as_ref().is_some_and(|v| v.current(sequence))
    }
    pub(crate) fn query(
        &self,
        request: u64,
        query: &str,
        kind: Option<Kind>,
        reveal: bool,
    ) -> bool {
        self.state() == SessionState::Active
            && self
                .broker
                .as_ref()
                .is_some_and(|b| b.snapshot(request, query, kind, reveal))
    }
    pub(crate) fn full_text(&self, request: u64, id: u64) -> bool {
        self.state() == SessionState::Active
            && self
                .broker
                .as_ref()
                .is_some_and(|b| b.full_text_explicit(request, id))
    }
    pub(crate) fn pin(&self, id: u64, on: bool) -> bool {
        self.state() == SessionState::Active && self.broker.as_ref().is_some_and(|b| b.pin(id, on))
    }
    pub(crate) fn delete(&self, id: u64) -> bool {
        self.state() == SessionState::Active && self.broker.as_ref().is_some_and(|b| b.delete(id))
    }
    pub(crate) fn copy(&self, request: u64, id: u64) -> bool {
        self.state() == SessionState::Active
            && self
                .broker
                .as_ref()
                .is_some_and(|b| b.copy_explicit(request, id))
    }
    /// Metadata only, including a failed transport outcome, never old text.
    pub(crate) fn copy_notice(&self) -> Option<CopyNotice> {
        self.broker.as_ref()?.copy_notice()
    }
    pub(crate) fn event(&self) -> Option<Event> {
        if self.state() != SessionState::Active {
            None
        } else {
            self.broker.as_ref()?.try_event()
        }
    }
    /// Caller must clear all cached rendered content synchronously on any
    /// revoke (pause, clear, lock, game suppression, suspend, close).
    pub(crate) fn revoke(&mut self) {
        drop(self.listener.take());
        if let Some(b) = self.broker.as_mut() {
            b.revoke();
        }
    }
    pub(crate) fn reap(&mut self) {
        if let Some(b) = self.broker.as_ref() {
            if !b.active() {
                drop(self.listener.take());
            }
            if b.stopped() {
                self.failed |= b.state() == State::Unavailable;
                self.blocked |= b.state() == State::RetirementUnproven;
                drop(self.listener.take());
                self.broker.take();
            }
        }
    }
}
impl Drop for Session {
    fn drop(&mut self) {
        self.revoke();
    }
}

thread_local! {
    static AUTHENTICATED_ISLAND:std::cell::RefCell<Option<ClipboardFactory>>=const{std::cell::RefCell::new(None)};
}
/// Only verified WPF Island launch route can install this factory. Old
/// standalone route has no entry, even if running from a package directory.
pub(super) fn with_authenticated_island(factory: ClipboardFactory, run: impl FnOnce() -> u8) -> u8 {
    struct Reset;
    impl Drop for Reset {
        fn drop(&mut self) {
            AUTHENTICATED_ISLAND.with(|s| {
                s.borrow_mut().take();
            });
        }
    }
    if !factory.available() {
        return 2;
    }
    if AUTHENTICATED_ISLAND.with(|s| s.borrow().is_some()) {
        return 2;
    }
    AUTHENTICATED_ISLAND.with(|s| *s.borrow_mut() = Some(factory));
    let _guard = Reset;
    run()
}
pub(crate) fn current_factory() -> ClipboardFactory {
    AUTHENTICATED_ISLAND.with(|s| {
        s.borrow()
            .clone()
            .unwrap_or_else(ClipboardFactory::standalone)
    })
}
