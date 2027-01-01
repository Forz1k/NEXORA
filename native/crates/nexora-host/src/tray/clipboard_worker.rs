//! Native owned Clipboard worker: default-off, no public named Runtime route.
//! Only trusted UI may supply a live immutable permit to the broker launcher.
//! All potentially blocking methods run on a dedicated broker, never WndProc.
#![allow(dead_code)]
use super::package::{self, StudioPackage};
use crate::island_model::{
    clipboard::{Capture, Formats, History, LaunchPermit, Reject, Source, Thumbnail, ToastMode},
    clipboard_worker_wire as wire,
};
#[path = "island/clipboard.rs"]
mod capture;
use std::ffi::c_void;
use std::io::{self, Read, Write};
use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use std::process::Child;
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc::{self, Receiver, SyncSender};
use std::sync::{Arc, Mutex, TryLockError};
use std::thread;
use std::time::{Duration, Instant};
type Raw = *mut c_void;
const START: usize = 120;
const MAX_SCOPE: usize = 8192;
const START_TIMEOUT: Duration = Duration::from_secs(4);
const READ_TIMEOUT: Duration = Duration::from_millis(500);
#[repr(C)]
#[derive(Default)]
struct Basic {
    process_time: i64,
    job_time: i64,
    flags: u32,
    min_ws: usize,
    max_ws: usize,
    active: u32,
    affinity: usize,
    priority: u32,
    schedule: u32,
}
#[repr(C)]
#[derive(Default)]
struct Extended {
    basic: Basic,
    io: [u64; 6],
    process_limit: usize,
    job_limit: usize,
    peak_process: usize,
    peak_job: usize,
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn CreateJobObjectW(attributes: Raw, name: *const u16) -> Raw;
    fn SetInformationJobObject(job: Raw, class: i32, info: *const Extended, size: u32) -> i32;
    fn AssignProcessToJobObject(job: Raw, process: Raw) -> i32;
    fn IsProcessInJob(process: Raw, job: Raw, result: *mut i32) -> i32;
    fn WaitForSingleObject(h: Raw, ms: u32) -> u32;
    fn GetProcessTimes(
        h: Raw,
        c: *mut [u32; 2],
        e: *mut [u32; 2],
        k: *mut [u32; 2],
        u: *mut [u32; 2],
    ) -> i32;
    fn GetCurrentProcess() -> Raw;
    fn GetStdHandle(which: u32) -> Raw;
    fn GetFileType(h: Raw) -> u32;
    fn GetNamedPipeServerProcessId(h: Raw, pid: *mut u32) -> i32;
    fn GetNamedPipeClientProcessId(h: Raw, pid: *mut u32) -> i32;
    fn OpenProcess(access: u32, inherit: i32, pid: u32) -> Raw;
}
#[link(name = "bcrypt")]
unsafe extern "system" {
    fn BCryptGenRandom(algorithm: Raw, buffer: *mut u8, length: u32, flags: u32) -> i32;
}
fn invalid() -> io::Error {
    io::ErrorKind::InvalidData.into()
}
fn unavailable() -> io::Error {
    io::ErrorKind::NotConnected.into()
}
fn owned(h: Raw) -> io::Result<OwnedHandle> {
    if h.is_null() || h.addr() == usize::MAX {
        Err(unavailable())
    } else {
        Ok(unsafe { OwnedHandle::from_raw_handle(h) })
    }
}
pub(super) fn generation(h: Raw) -> io::Result<u64> {
    let (mut c, mut e, mut k, mut u) = ([0; 2], [0; 2], [0; 2], [0; 2]);
    if unsafe { GetProcessTimes(h, &mut c, &mut e, &mut k, &mut u) } == 0 {
        return Err(unavailable());
    }
    let g = (u64::from(c[1]) << 32) | u64::from(c[0]);
    if g == 0 { Err(invalid()) } else { Ok(g) }
}
/// Identical owned-job containment rule used by Desktop; exactly one worker.
struct Job(OwnedHandle);
impl Job {
    fn assigned(child: &Child) -> io::Result<Self> {
        if size_of::<Extended>() != 144 || std::mem::offset_of!(Basic, flags) != 16 {
            return Err(invalid());
        }
        let handle = owned(unsafe { CreateJobObjectW(null_mut(), null()) })?;
        let mut limits = Extended::default();
        limits.basic.flags = 0x2008;
        limits.basic.active = 1;
        if unsafe {
            SetInformationJobObject(
                handle.as_raw_handle(),
                9,
                &limits,
                size_of::<Extended>() as u32,
            )
        } == 0
        {
            return Err(unavailable());
        }
        if unsafe { AssignProcessToJobObject(handle.as_raw_handle(), child.as_raw_handle()) } == 0 {
            return Err(unavailable());
        }
        let mut attached = 0;
        if unsafe { IsProcessInJob(child.as_raw_handle(), handle.as_raw_handle(), &mut attached) }
            == 0
            || attached == 0
        {
            return Err(unavailable());
        }
        Ok(Self(handle))
    }
}
/// Cross-thread revocation capability. UI never waits on process/pipe or on
/// a mutex; job slot is held only for short install/take. Broker observes the
/// revocation flag before START/request and after reply. Closing job does not
/// wait for exit; bounded verification happens off UI.
#[derive(Clone)]
pub(super) struct Cancel(Arc<CancelState>);
struct CancelState {
    revoked: AtomicBool,
    job: Mutex<Option<Job>>,
}
impl Cancel {
    pub(super) fn new() -> Self {
        Self(Arc::new(CancelState {
            revoked: AtomicBool::new(false),
            job: Mutex::new(None),
        }))
    }
    pub(super) fn revoked(&self) -> bool {
        self.0.revoked.load(Ordering::Acquire)
    }
    fn install(&self, job: Job) -> io::Result<()> {
        let mut slot = self.0.job.lock().map_err(|_| unavailable())?;
        if self.revoked() || slot.is_some() {
            return Err(unavailable());
        }
        *slot = Some(job);
        Ok(())
    }
    pub(super) fn revoke(&self) {
        self.0.revoked.store(true, Ordering::Release);
        match self.0.job.try_lock() {
            Ok(mut j) => {
                drop(j.take());
            }
            Err(TryLockError::Poisoned(e)) => {
                drop(e.into_inner().take());
            }
            Err(TryLockError::WouldBlock) => {} // broker closes on its next bounded boundary
        }
    }
    fn close_on_broker(&self) {
        self.revoke();
        drop(self.0.job.lock().unwrap_or_else(|e| e.into_inner()).take())
    }
}
fn scope_bytes(permit: &LaunchPermit<'_>) -> io::Result<Vec<u8>> {
    let a = permit.allow();
    let x = permit.exclude();
    if a.is_empty() || a.len() > 32 || x.len() > 32 {
        return Err(invalid());
    }
    let mut v = vec![
        a.len() as u8,
        x.len() as u8,
        permit.limit() as u8,
        permit.toast_mode() as u8,
    ];
    v.extend((permit.ttl().as_secs() as u32).to_le_bytes());
    for p in a.iter().chain(x) {
        if p.is_empty() || p.len() > 1024 || v.len() + 2 + p.len() > MAX_SCOPE {
            return Err(invalid());
        }
        v.extend((p.len() as u16).to_le_bytes());
        v.extend(p.as_bytes());
    }
    Ok(v)
}
fn scope_read(buf: &[u8]) -> io::Result<History> {
    if !(8..=MAX_SCOPE).contains(&buf.len())
        || ToastMode::from_wire(buf[3]).is_none()
        || buf[0] == 0
        || buf[0] > 32
        || buf[1] > 32
    {
        return Err(invalid());
    }
    let mut a = Vec::new();
    let mut x = Vec::new();
    let mut pos = 8;
    for i in 0..usize::from(buf[0]) + usize::from(buf[1]) {
        let len = usize::from(u16::from_le_bytes(
            buf.get(pos..pos + 2)
                .ok_or_else(invalid)?
                .try_into()
                .unwrap(),
        ));
        pos += 2;
        if len == 0 || len > 1024 {
            return Err(invalid());
        }
        let p = std::str::from_utf8(buf.get(pos..pos + len).ok_or_else(invalid)?)
            .map_err(|_| invalid())?
            .to_owned();
        pos += len;
        if i < usize::from(buf[0]) {
            a.push(p)
        } else {
            x.push(p)
        }
    }
    if pos != buf.len() {
        return Err(invalid());
    }
    let ttl = Duration::from_secs(u32::from_le_bytes(buf[4..8].try_into().unwrap()) as u64);
    let mut h = History::default();
    if !h.opt_in_with_toast(
        a,
        x,
        usize::from(buf[2]),
        ttl,
        ToastMode::from_wire(buf[3]).ok_or_else(invalid)?,
    ) {
        return Err(invalid());
    }
    Ok(h)
}
#[derive(Clone, Copy)]
struct Hello {
    parent: u32,
    pg: u64,
    cg: u64,
    epoch: u64,
    nonce: [u8; 16],
    identity: [u8; 64],
    scope: u32,
}
impl Hello {
    fn encode(self, op: u8) -> [u8; START] {
        let mut b = [0; START];
        b[..4].copy_from_slice(b"NXCS");
        b[4] = 1;
        b[5] = op;
        b[8..12].copy_from_slice(&self.parent.to_le_bytes());
        b[12..16].copy_from_slice(&self.scope.to_le_bytes());
        b[16..24].copy_from_slice(&self.pg.to_le_bytes());
        b[24..32].copy_from_slice(&self.cg.to_le_bytes());
        b[32..40].copy_from_slice(&self.epoch.to_le_bytes());
        b[40..56].copy_from_slice(&self.nonce);
        b[56..].copy_from_slice(&self.identity);
        b
    }
    fn read(b: [u8; START]) -> io::Result<Self> {
        let r = Self {
            parent: u32::from_le_bytes(b[8..12].try_into().unwrap()),
            scope: u32::from_le_bytes(b[12..16].try_into().unwrap()),
            pg: u64::from_le_bytes(b[16..24].try_into().unwrap()),
            cg: u64::from_le_bytes(b[24..32].try_into().unwrap()),
            epoch: u64::from_le_bytes(b[32..40].try_into().unwrap()),
            nonce: b[40..56].try_into().unwrap(),
            identity: b[56..].try_into().unwrap(),
        };
        if b != r.encode(1)
            || r.parent == 0
            || r.pg == 0
            || r.cg == 0
            || r.epoch == 0
            || r.nonce == [0; 16]
            || !(8..=MAX_SCOPE as u32).contains(&r.scope)
        {
            return Err(invalid());
        }
        Ok(r)
    }
}
pub(super) fn pipe_origin(parent: u32) -> bool {
    for which in [-10i32, -11i32] {
        let pipe = unsafe { GetStdHandle(which as u32) };
        let mut server = 0;
        let mut client = 0;
        if unsafe { GetFileType(pipe) } != 3
            || unsafe { GetNamedPipeServerProcessId(pipe, &mut server) } == 0
            || unsafe { GetNamedPipeClientProcessId(pipe, &mut client) } == 0
            || server != parent
            || client != parent
        {
            return false;
        }
    }
    true
}
/// Fixed executable mode. The flag never grants consent. Actual pipe creator
/// identity, exact live OS parent process generation, own generation, job
/// membership and independently pinned verified app-local manifest are required
/// before any source payload acquisition.
pub(crate) fn child_main() -> u8 {
    run_child().map_or(2, |_| 0)
}
fn run_child() -> io::Result<()> {
    let me = unsafe { GetCurrentProcess() };
    let mut attached = 0;
    if unsafe { IsProcessInJob(me, null_mut(), &mut attached) } == 0 || attached == 0 {
        return Err(invalid());
    }
    let parent = package::parent_pid()?;
    if !pipe_origin(parent) {
        return Err(invalid());
    }
    let parent_handle = owned(unsafe { OpenProcess(0x0010_1000, 0, parent) })?;
    if unsafe { WaitForSingleObject(parent_handle.as_raw_handle(), 0) } != 258 {
        return Err(invalid());
    }
    let mut input = io::stdin().lock();
    let mut output = io::stdout().lock();
    let mut h = [0; START];
    input.read_exact(&mut h)?;
    let hello = Hello::read(h)?;
    if hello.parent != parent
        || hello.pg != generation(parent_handle.as_raw_handle())?
        || hello.cg != generation(me)?
    {
        return Err(invalid());
    }
    let identity = std::str::from_utf8(&hello.identity).map_err(|_| invalid())?;
    // Holds exact native package and ancestors pinned throughout child life.
    let _package = StudioPackage::from_native_parent(parent, identity)?;
    let mut scope = vec![0; hello.scope as usize];
    input.read_exact(&mut scope)?;
    let history = scope_read(&scope)?;
    output.write_all(&hello.encode(0x81))?;
    output.flush()?;
    let mut next = 1u64;
    let mut sequence = 0;
    loop {
        let mut read = [0; wire::HEADER];
        match input.read(&mut read[..1])? {
            0 => return Ok(()),
            _ => input.read_exact(&mut read[1..])?,
        }
        if let Some((req, len)) = wire::parse_copy_header(&read, hello.cg, hello.epoch, next) {
            if !history.active()
                || unsafe { WaitForSingleObject(parent_handle.as_raw_handle(), 0) } != 258
                || !pipe_origin(parent)
            {
                return Err(invalid());
            }
            let mut body = vec![0; len];
            input.read_exact(&mut body)?;
            let (_entry, text) = wire::copy_payload(&body).ok_or_else(invalid)?;
            if unsafe { WaitForSingleObject(parent_handle.as_raw_handle(), 0) } != 258
                || !pipe_origin(parent)
            {
                return Err(invalid());
            }
            next = next.checked_add(1).ok_or_else(invalid)?;
            let result = match capture::copy_owned_worker(text)? {
                capture::CopyResult::Copied => wire::CopyStatus::Copied,
                capture::CopyResult::Unavailable => wire::CopyStatus::Unavailable,
                capture::CopyResult::ClipboardClearedAfterFailure => {
                    wire::CopyStatus::ClearedAfterFailure
                }
                capture::CopyResult::UnconfirmedAfterFailure => return Err(invalid()), // no successful ACK; retire exact child
            };
            output.write_all(&wire::copy_response(req, result))?;
            output.flush()?;
            continue;
        }
        let req = wire::parse_read(&read, hello.cg, hello.epoch, next).ok_or_else(invalid)?;
        if req.sequence == sequence
            || unsafe { WaitForSingleObject(parent_handle.as_raw_handle(), 0) } != 258
            || !pipe_origin(parent)
        {
            return Err(invalid());
        }
        sequence = req.sequence;
        next = next.checked_add(1).ok_or_else(invalid)?;
        let bytes = match capture::capture_sequence(&history, sequence) {
            Ok(capture::Candidate::Text { path, text }) => {
                wire::accepted_frame(req, &path, &text).ok_or_else(invalid)?
            }
            Ok(capture::Candidate::Image { path, thumbnail }) => {
                wire::image_frame(req, &path, thumbnail.as_ref()).ok_or_else(invalid)?
            }
            Err(e) => wire::rejection_frame(
                req,
                match e {
                    Reject::Source | Reject::Disabled => wire::RejectCode::Source,
                    Reject::Private => wire::RejectCode::Private,
                    Reject::Size => wire::RejectCode::Size,
                    Reject::Sensitive => wire::RejectCode::Sensitive,
                    _ => wire::RejectCode::Unsupported,
                },
            ),
        };
        output.write_all(&bytes)?;
        output.flush()?;
    }
}
/// One-in-flight broker. This is NOT an UI-thread API. Caller retains verified
/// StudioPackage through its lifetime, immediately rejects all old epochs and
/// drops/retire this owned worker on revoke, lock, suppression or close.
type PipeSetup = (
    SyncSender<Vec<u8>>,
    Receiver<io::Result<Vec<u8>>>,
    wire::Fence,
);
pub(crate) struct Worker<'a> {
    _package: &'a StudioPackage,
    child: Child,
    cancel: Cancel,
    send: Option<SyncSender<Vec<u8>>>,
    writer: Option<thread::JoinHandle<()>>,
    reader: Option<thread::JoinHandle<()>>,
    receive: Receiver<io::Result<Vec<u8>>>,
    fence: wire::Fence,
    scope: Vec<u8>,
    epoch: u64,
    thumbnail: Option<Thumbnail>,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum WorkerResult {
    Captured(Capture),
    Image,
    Rejected(wire::RejectCode),
    Unavailable,
    RetirementUnproven,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum WorkerCopy {
    Known(wire::CopyStatus),
    NotStarted { retired: bool },
    Unconfirmed { retired: bool },
}
impl<'a> Worker<'a> {
    pub(super) fn start(package: &'a StudioPackage, permit: &LaunchPermit<'_>) -> io::Result<Self> {
        Self::start_cancellable(package, permit, Cancel::new())
    }
    pub(super) fn start_cancellable(
        package: &'a StudioPackage,
        permit: &LaunchPermit<'_>,
        cancel: Cancel,
    ) -> io::Result<Self> {
        if cancel.revoked() {
            return Err(unavailable());
        }
        let scope = scope_bytes(permit)?;
        let mut child = package.clipboard_worker(permit)?;
        let job = match Job::assigned(&child) {
            Ok(j) => j,
            Err(e) => {
                let _ = child.kill();
                return Err(
                    if (unsafe { WaitForSingleObject(child.as_raw_handle(), 3000) }) == 0 {
                        e
                    } else {
                        unproven()
                    },
                );
            }
        };
        if let Err(e) = cancel.install(job) {
            let _ = child.kill();
            return Err(
                if (unsafe { WaitForSingleObject(child.as_raw_handle(), 3000) }) == 0 {
                    e
                } else {
                    unproven()
                },
            );
        }
        let mut writer = None;
        let mut reader = None;
        let result = (|| -> io::Result<PipeSetup> {
            let cg = generation(child.as_raw_handle())?;
            let pg = generation(unsafe { GetCurrentProcess() })?;
            let mut nonce = [0u8; 16];
            if unsafe { BCryptGenRandom(null_mut(), nonce.as_mut_ptr(), 16, 2) } < 0
                || nonce == [0; 16]
            {
                return Err(invalid());
            }
            let hello = Hello {
                parent: std::process::id(),
                pg,
                cg,
                epoch: permit.epoch(),
                nonce,
                identity: package
                    .identity()
                    .as_bytes()
                    .try_into()
                    .map_err(|_| invalid())?,
                scope: scope.len() as u32,
            };
            let (mut input, mut output) = (
                child.stdout.take().ok_or_else(unavailable)?,
                child.stdin.take().ok_or_else(unavailable)?,
            );
            let (send, queue) = mpsc::sync_channel::<Vec<u8>>(1);
            writer = Some(
                thread::Builder::new()
                    .name("clipboard-private-write".into())
                    .spawn(move || {
                        while let Ok(b) = queue.recv() {
                            if output.write_all(&b).and_then(|_| output.flush()).is_err() {
                                break;
                            }
                        }
                    })?,
            );
            let (reply, receive) = mpsc::sync_channel(1);
            reader = Some(
                thread::Builder::new()
                    .name("clipboard-private-read".into())
                    .spawn(move || {
                        let mut ack = vec![0; START];
                        let first = input.read_exact(&mut ack).map(|_| ack);
                        if first.is_err() {
                            let _ = reply.try_send(first);
                            return;
                        }
                        if reply.try_send(first).is_err() {
                            return;
                        }
                        loop {
                            let mut h = [0; wire::HEADER];
                            if input.read_exact(&mut h).is_err() {
                                return;
                            }
                            let n = u32::from_le_bytes(h[36..40].try_into().unwrap()) as usize;
                            if n > wire::MAX_REPLY - wire::HEADER {
                                let _ = reply.try_send(Err(invalid()));
                                return;
                            }
                            let mut bytes = h.to_vec();
                            bytes.resize(wire::HEADER + n, 0);
                            let item = input.read_exact(&mut bytes[wire::HEADER..]).map(|_| bytes);
                            let failed = item.is_err();
                            if reply.try_send(item).is_err() || failed {
                                return;
                            }
                        }
                    })?,
            );
            let mut start = hello.encode(1).to_vec();
            start.extend(&scope);
            if cancel.revoked() {
                return Err(unavailable());
            }
            send.try_send(start).map_err(|_| unavailable())?;
            let ack = receive
                .recv_timeout(START_TIMEOUT)
                .map_err(|_| unavailable())??;
            if ack != hello.encode(0x81) || cancel.revoked() {
                return Err(invalid());
            }
            Ok((
                send,
                receive,
                wire::Fence::new(cg, permit.epoch()).ok_or_else(invalid)?,
            ))
        })();
        match result {
            Ok((send, receive, fence)) => Ok(Self {
                _package: package,
                child,
                cancel,
                send: Some(send),
                writer,
                reader,
                receive,
                fence,
                scope,
                epoch: permit.epoch(),
                thumbnail: None,
            }),
            Err(e) => {
                cancel.close_on_broker();
                let exited = (unsafe { WaitForSingleObject(child.as_raw_handle(), 3000) }) == 0;
                let pipes = finish_threads(&mut writer, &mut reader);
                Err(if exited && pipes { e } else { unproven() })
            }
        }
    }
    /// Broker only. Revokes job on timeout/protocol error. Parent re-checks
    /// privacy and source policy before retention even with an authentic reply.
    pub(crate) fn take_thumbnail(&mut self) -> Option<Thumbnail> {
        self.thumbnail.take()
    }
    pub(crate) fn read(&mut self, history: &mut History, sequence: u32) -> WorkerResult {
        self.thumbnail.take();
        let valid = history.launch_permit().is_some_and(|p| {
            p.epoch() == self.epoch && scope_bytes(&p).ok().as_ref() == Some(&self.scope)
        });
        if !valid || self.cancel.revoked() {
            return self.fail();
        }
        let now = Instant::now();
        let Some(req) = self.fence.issue(history.epoch(), sequence, now) else {
            return self.fail();
        };
        if self.cancel.revoked()
            || !self
                .send
                .as_ref()
                .is_some_and(|s| s.try_send(req.to_vec()).is_ok())
        {
            return self.fail();
        }
        let Ok(Ok(bytes)) = self.receive.recv_timeout(READ_TIMEOUT) else {
            return self.fail();
        };
        if self.cancel.revoked() {
            return self.fail();
        }
        match self.fence.accept(history.epoch(), Instant::now(), &bytes) {
            wire::Reply::Accepted { path, text } => WorkerResult::Captured(history.capture(
                Source {
                    executable: path,
                    owner_foreground_match: true,
                },
                Formats::Plain,
                text.into(),
                now,
            )),
            wire::Reply::Image { path, thumbnail } => {
                if !history.toast_mode().images()
                    || !history.accepts_source(&Source {
                        executable: path,
                        owner_foreground_match: true,
                    })
                {
                    return self.fail();
                }
                if !thumbnail.is_empty() {
                    let Some(t) = Thumbnail::from_wire(thumbnail) else {
                        return self.fail();
                    };
                    self.thumbnail = Some(t);
                }
                WorkerResult::Image
            }
            wire::Reply::Rejected(e) => WorkerResult::Rejected(e),
            wire::Reply::Retire => self.fail(),
        }
    }
    /// Exactly one entry, explicit user action. A copy request is never
    /// generated by a clipboard update, reveal, search or pin.
    pub(crate) fn copy(&mut self, history: &mut History, entry: u64) -> WorkerCopy {
        let valid = history.launch_permit().is_some_and(|p| {
            p.epoch() == self.epoch && scope_bytes(&p).ok().as_ref() == Some(&self.scope)
        });
        if !valid || self.cancel.revoked() {
            return WorkerCopy::NotStarted {
                retired: self.retire(),
            };
        }
        let now = Instant::now();
        let epoch = history.epoch();
        let Some(text) = history.text_for_explicit_copy(entry, now) else {
            return WorkerCopy::Known(wire::CopyStatus::Unavailable);
        };
        let Some(frame) = self.fence.issue_copy(epoch, entry, text, now) else {
            return WorkerCopy::NotStarted {
                retired: self.retire(),
            };
        };
        if self.cancel.revoked()
            || !self
                .send
                .as_ref()
                .is_some_and(|s| s.try_send(frame).is_ok())
        {
            return WorkerCopy::NotStarted {
                retired: self.retire(),
            };
        }
        // EmptyClipboard may synchronously enter a foreign owner callback.
        // Never wait on UI; after deadline close only this private child job.
        let Ok(Ok(bytes)) = self.receive.recv_timeout(READ_TIMEOUT) else {
            return WorkerCopy::Unconfirmed {
                retired: self.retire(),
            };
        };
        if self.cancel.revoked() {
            return WorkerCopy::Unconfirmed {
                retired: self.retire(),
            };
        }
        match self.fence.accept_copy(epoch, Instant::now(), &bytes) {
            Some(status) => WorkerCopy::Known(status),
            None => WorkerCopy::Unconfirmed {
                retired: self.retire(),
            },
        }
    }
    fn fail(&mut self) -> WorkerResult {
        if self.retire() {
            WorkerResult::Unavailable
        } else {
            WorkerResult::RetirementUnproven
        }
    }
    pub(crate) fn retire(&mut self) -> bool {
        self.thumbnail.take();
        self.fence.retire();
        drop(self.send.take());
        self.receive = mpsc::sync_channel(0).1;
        self.scope.clear();
        self.cancel.close_on_broker();
        // Only on broker. Bounded exact owned-child exit verification. Cannot
        // reopen or accept replies after this. No unrelated process operations.
        let exited = (unsafe { WaitForSingleObject(self.child.as_raw_handle(), 3000) }) == 0;
        let pipes = finish_threads(&mut self.writer, &mut self.reader);
        exited && pipes
    }
    #[cfg(nexora_clipboard_hosted_qa)]
    pub(crate) fn exited(&mut self) -> bool {
        self.child.try_wait().ok().flatten().is_some()
    }
}
#[derive(Debug)]
struct RetirementUnproven;
impl std::fmt::Display for RetirementUnproven {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str("clipboard worker retirement unproven; keep disabled")
    }
}
impl std::error::Error for RetirementUnproven {}
fn unproven() -> io::Error {
    io::Error::other(RetirementUnproven)
}
pub(super) fn retirement_unproven(e: &io::Error) -> bool {
    e.get_ref().is_some_and(|e| e.is::<RetirementUnproven>())
}
fn finish_threads(
    a: &mut Option<thread::JoinHandle<()>>,
    b: &mut Option<thread::JoinHandle<()>>,
) -> bool {
    let deadline = Instant::now() + Duration::from_secs(1);
    while !a.as_ref().is_none_or(|t| t.is_finished()) || !b.as_ref().is_none_or(|t| t.is_finished())
    {
        if Instant::now() >= deadline {
            return false;
        }
        thread::sleep(Duration::from_millis(5));
    }
    let a_ok = a.take().is_none_or(|t| t.join().is_ok());
    let b_ok = b.take().is_none_or(|t| t.join().is_ok());
    a_ok && b_ok
}
impl Drop for Worker<'_> {
    fn drop(&mut self) {
        self.fence.retire();
        drop(self.send.take());
        self.cancel.revoke();
    }
}

#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn hosted_qa(owner: u32, identity: &str) -> u8 {
    if !capture::qualified_hosted_fixture() {
        return 2;
    }
    let mut gate = [0u8; 8];
    if io::stdin().read_exact(&mut gate).is_err() || gate != *b"NXPKGQA1" {
        return 2;
    }
    let Ok(package) = StudioPackage::from_parent(owner, identity) else {
        return 2;
    };
    #[link(name = "user32")]
    unsafe extern "system" {
        fn CreateWindowExW(
            ex: u32,
            class: *const u16,
            title: *const u16,
            style: u32,
            x: i32,
            y: i32,
            w: i32,
            h: i32,
            parent: Raw,
            menu: Raw,
            instance: Raw,
            param: Raw,
        ) -> Raw;
        fn DestroyWindow(w: Raw) -> i32;
        fn ShowWindow(w: Raw, cmd: i32) -> i32;
        fn SetForegroundWindow(w: Raw) -> i32;
        fn GetForegroundWindow() -> Raw;
        fn GetWindowThreadProcessId(w: Raw, pid: *mut u32) -> u32;
    }
    fn utf(s: &str) -> Vec<u16> {
        s.encode_utf16().chain([0]).collect()
    }
    let w = unsafe {
        CreateWindowExW(
            0,
            utf("STATIC").as_ptr(),
            utf("NEXORA hosted synthetic packaged clipboard").as_ptr(),
            0x00cf0000,
            70,
            70,
            300,
            130,
            null_mut(),
            null_mut(),
            null_mut(),
            null_mut(),
        )
    };
    if w.is_null() {
        println!("CLIPBOARD_ENDPOINT_NOT_RUN own window unavailable");
        return 2;
    }
    struct Window(Raw);
    impl Drop for Window {
        fn drop(&mut self) {
            capture::qa_clear(self.0);
            unsafe {
                DestroyWindow(self.0);
            }
        }
    }
    let _window = Window(w);
    unsafe {
        ShowWindow(w, 5);
        SetForegroundWindow(w);
    }
    let mut foreground = 0;
    unsafe {
        GetWindowThreadProcessId(GetForegroundWindow(), &mut foreground);
    }
    if foreground != std::process::id() {
        println!("CLIPBOARD_ENDPOINT_NOT_RUN foreground attribution unavailable");
        return 2;
    }
    #[repr(C)]
    struct Pt {
        x: i32,
        y: i32,
    }
    #[repr(C)]
    struct Msg {
        w: Raw,
        msg: u32,
        a: usize,
        b: isize,
        time: u32,
        p: Pt,
        private: u32,
    }
    #[link(name = "user32")]
    unsafe extern "system" {
        fn PeekMessageW(msg: *mut Msg, w: Raw, min: u32, max: u32, remove: u32) -> i32;
        fn TranslateMessage(msg: *const Msg) -> i32;
        fn DispatchMessageW(msg: *const Msg) -> isize;
    }
    let pump_source = || {
        let mut msg: Msg = unsafe { std::mem::zeroed() };
        while unsafe { PeekMessageW(&mut msg, w, 0, 0, 1) } != 0 {
            unsafe {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }
    };
    let path = std::env::current_exe()
        .unwrap()
        .to_string_lossy()
        .to_string();
    let mut h = History::default();
    assert!(h.launch_permit().is_none());
    println!("CLIPBOARD_ENDPOINT_PASS default_off");
    assert!(h.opt_in(vec![path.clone()], vec![], 4, Duration::from_secs(30)));
    let mut worker = Worker::start(&package, &h.launch_permit().unwrap())
        .expect("actual packaged owned worker handshake");
    println!("CLIPBOARD_ENDPOINT_PASS package_pipe_origin_scope_handshake");
    let seq = capture::qa_publish(w, false).expect("owned synthetic data only");
    let got = worker.read(&mut h, seq);
    assert!(
        matches!(got, WorkerResult::Captured(Capture::Added(_))),
        "{got:?}"
    );
    assert_eq!(h.find("synthetic", None, Instant::now()).len(), 1);
    println!("CLIPBOARD_ENDPOINT_PASS actual_worker_capture_into_history");
    let id = h.find("synthetic", None, Instant::now())[0].id();
    let failed = capture::qa_hold_clipboard(w, || worker.copy(&mut h, id))
        .expect("owned synthetic clipboard held");
    assert_eq!(failed, WorkerCopy::Known(wire::CopyStatus::Unavailable));
    println!("CLIPBOARD_COPY_PASS actual_worker_contention_not_copied");
    // The main thread owns the synthetic source HWND. A real clipboard
    // replacement sends WM_DESTROYCLIPBOARD here; pump it while the actual
    // Worker runs off-thread, just as the product broker runs off UI.
    let copied = std::thread::scope(|scope| {
        let copy = scope.spawn(|| worker.copy(&mut h, id));
        let end = Instant::now() + Duration::from_secs(7);
        while !copy.is_finished() {
            assert!(Instant::now() < end);
            pump_source();
            thread::sleep(Duration::from_millis(5));
        }
        copy.join().unwrap()
    });
    assert_eq!(copied, WorkerCopy::Known(wire::CopyStatus::Copied));
    let copied_seq=capture::qa_verify_worker_copy("NEXORA synthetic clipboard fixture words").expect("exact synthetic copied text and marker values persisted after owned copy HWND teardown");
    assert_eq!(h.find("", None, Instant::now()).len(), 1);
    assert!(matches!(
        worker.read(&mut h, copied_seq),
        WorkerResult::Rejected(wire::RejectCode::Private | wire::RejectCode::Source)
    ));
    assert_eq!(h.find("", None, Instant::now()).len(), 1);
    assert_eq!(
        worker.copy(&mut h, u64::MAX),
        WorkerCopy::Known(wire::CopyStatus::Unavailable)
    );
    println!(
        "CLIPBOARD_COPY_PASS actual_owned_worker_recopy_private_markers_no_retention_or_unknown_entry"
    );

    let seq = capture::qa_publish(w, true).expect("owned synthetic marker");
    assert_eq!(
        worker.read(&mut h, seq),
        WorkerResult::Rejected(wire::RejectCode::Private)
    );
    assert_eq!(h.find("", None, Instant::now()).len(), 1);
    println!("CLIPBOARD_ENDPOINT_PASS actual_worker_private_marker_rejected");
    h.pause(true);
    let seq = capture::qa_publish(w, false).expect("owned synthetic event after pause");
    assert_eq!(worker.read(&mut h, seq), WorkerResult::Unavailable);
    assert!(worker.exited());
    assert!(h.find("", None, Instant::now()).is_empty());
    println!("CLIPBOARD_ENDPOINT_PASS revocation_exact_exit_no_retained_payload");
    assert!(h.opt_in(vec![path.clone()], vec![path], 4, Duration::from_secs(30)));
    let mut worker =
        Worker::start(&package, &h.launch_permit().unwrap()).expect("new explicit scope");
    let seq = capture::qa_publish(w, false).expect("owned synthetic event");
    assert_eq!(
        worker.read(&mut h, seq),
        WorkerResult::Rejected(wire::RejectCode::Source)
    );
    assert!(h.find("", None, Instant::now()).is_empty());
    assert!(worker.retire());
    println!("CLIPBOARD_ENDPOINT_PASS actual_worker_excluded_scope_and_exit");
    drop(worker);
    use super::clipboard_broker::{Broker, Event, SequenceListener, State, WM_CLIPBOARDUPDATE};
    fn wait_event(b: &Broker) -> Event {
        let end = Instant::now() + Duration::from_secs(3);
        loop {
            if let Some(e) = b.try_event() {
                return e;
            }
            assert!(Instant::now() < end, "broker event deadline");
            thread::sleep(Duration::from_millis(5));
        }
    }
    let path = std::env::current_exe()
        .unwrap()
        .to_string_lossy()
        .to_string();
    let mut h = History::default();
    assert!(h.opt_in(vec![path], vec![], 5, Duration::from_secs(30)));
    let mut broker = Broker::start(package.clipboard_broker_package().unwrap(), h).unwrap();
    let end = Instant::now() + Duration::from_secs(6);
    while broker.state() == State::Starting {
        assert!(Instant::now() < end);
        thread::sleep(Duration::from_millis(5));
    }
    assert_eq!(broker.state(), State::Ready);
    let mut listener = unsafe { SequenceListener::start(w, &broker) }.unwrap();
    assert!(broker.try_event().is_none());
    println!("CLIPBOARD_BROKER_PASS ready_listener_baseline_no_capture");
    assert!(capture::qa_publish(w, false).is_some());
    let end = Instant::now() + Duration::from_secs(2);
    loop {
        let mut msg = std::mem::MaybeUninit::<Msg>::zeroed();
        if unsafe {
            PeekMessageW(
                msg.as_mut_ptr(),
                w,
                WM_CLIPBOARDUPDATE,
                WM_CLIPBOARDUPDATE,
                1,
            )
        } != 0
            && listener.on_update(&broker)
        {
            break;
        }
        assert!(Instant::now() < end);
        thread::sleep(Duration::from_millis(5));
    }
    assert!(matches!(
        wait_event(&broker),
        Event::Changed { count: 1, .. }
    ));
    println!("CLIPBOARD_BROKER_PASS real_event_to_owned_worker");
    assert!(broker.snapshot(1, "", None, false));
    let Event::Snapshot {
        token,
        request,
        rows,
        total,
    } = wait_event(&broker)
    else {
        panic!()
    };
    assert_eq!(token, broker.token());
    assert_eq!(request, 1);
    assert_eq!(total, 1);
    assert!(rows[0].preview.is_none());
    let id = rows[0].id;
    assert!(rows[0].expires_at > Instant::now());
    drop(rows);
    println!("CLIPBOARD_BROKER_PASS bounded_epoch_generic_snapshot");
    assert!(broker.snapshot(2, "synthetic", None, true));
    let Event::Snapshot {
        request,
        rows,
        total,
        ..
    } = wait_event(&broker)
    else {
        panic!()
    };
    assert_eq!(request, 2);
    assert_eq!(total, 1);
    assert_eq!(
        rows[0].preview.as_deref(),
        Some("NEXORA synthetic clipboard fixture words")
    );
    drop(rows);
    assert!(broker.full_text_explicit(3, id));
    let Event::FullText {
        request,
        text,
        expires_at,
        ..
    } = wait_event(&broker)
    else {
        panic!()
    };
    assert_eq!(request, 3);
    assert_eq!(
        text.as_deref(),
        Some("NEXORA synthetic clipboard fixture words")
    );
    assert!(expires_at.unwrap() > Instant::now());
    drop(text);
    println!("CLIPBOARD_BROKER_PASS explicit_reveal_and_full_text");
    assert!(broker.pin(id, true));
    assert!(matches!(
        wait_event(&broker),
        Event::Changed { count: 1, .. }
    ));
    assert!(broker.snapshot(4, "", None, false));
    let Event::Snapshot { rows, .. } = wait_event(&broker) else {
        panic!()
    };
    assert!(rows[0].pinned);
    drop(rows);
    use super::clipboard_broker::CopyOutcome;
    assert!(broker.copy_explicit(5, id));
    let end = Instant::now() + Duration::from_secs(3);
    loop {
        if let Some(notice) = broker.copy_notice() {
            assert_eq!(notice.request, 5);
            assert_eq!(notice.outcome, CopyOutcome::Copied);
            break;
        }
        assert!(Instant::now() < end);
        pump_source();
        thread::sleep(Duration::from_millis(5));
    }
    assert!(capture::qa_verify_worker_copy("NEXORA synthetic clipboard fixture words").is_some());
    println!("CLIPBOARD_BROKER_PASS pin_and_actual_explicit_copy_result");
    assert!(broker.snapshot(6, "", None, true)); // leave queued sensitive snapshot unread
    thread::sleep(Duration::from_millis(20));
    drop(listener);
    broker.revoke();
    assert!(broker.try_event().is_none());
    assert!(!broker.active());
    assert!(!broker.snapshot(7, "", None, true));
    let end = Instant::now() + Duration::from_secs(7);
    while !broker.stopped() {
        assert!(Instant::now() < end);
        thread::sleep(Duration::from_millis(5))
    }
    assert_eq!(broker.state(), State::Stopped);
    println!("CLIPBOARD_BROKER_PASS immediate_epoch_invalidation_and_exact_stop");
    use super::clipboard_session::{AppCandidate, ClipboardFactory, Session, SessionState};
    let selected = AppCandidate::observe(w).expect("explicit owned fixture window metadata");
    let mut solo = Session::new(ClipboardFactory::standalone());
    assert_eq!(solo.state(), SessionState::Unavailable);
    assert!(!solo.opt_in(
        true,
        std::slice::from_ref(&selected),
        &[],
        4,
        Duration::from_secs(30)
    ));
    println!("CLIPBOARD_SESSION_PASS standalone_without_verified_package_denied");
    let mut session = Session::new(ClipboardFactory::authenticated(&package).unwrap());
    assert!(!session.opt_in(
        false,
        std::slice::from_ref(&selected),
        &[],
        4,
        Duration::from_secs(30)
    ));
    assert_eq!(session.state(), SessionState::Off);
    assert!(session.opt_in(
        true,
        std::slice::from_ref(&selected),
        &[],
        4,
        Duration::from_secs(30)
    ));
    let end = Instant::now() + Duration::from_secs(6);
    while !session.attach_ready(w) {
        assert!(Instant::now() < end);
        thread::sleep(Duration::from_millis(5))
    }
    assert_eq!(session.state(), SessionState::Active);
    assert!(session.event().is_none());
    println!("CLIPBOARD_SESSION_PASS explicit_verified_app_opt_in_only");
    assert!(capture::qa_publish(w, false).is_some());
    let end = Instant::now() + Duration::from_secs(2);
    loop {
        let mut msg = std::mem::MaybeUninit::<Msg>::zeroed();
        if unsafe {
            PeekMessageW(
                msg.as_mut_ptr(),
                w,
                WM_CLIPBOARDUPDATE,
                WM_CLIPBOARDUPDATE,
                1,
            )
        } != 0
            && session.on_message(WM_CLIPBOARDUPDATE)
        {
            break;
        }
        assert!(Instant::now() < end);
        thread::sleep(Duration::from_millis(5));
    }
    let end = Instant::now() + Duration::from_secs(3);
    loop {
        if let Some(event) = session.event() {
            assert!(matches!(event, Event::Changed { count: 1, .. }));
            break;
        }
        assert!(Instant::now() < end);
        thread::sleep(Duration::from_millis(5));
    }
    println!("CLIPBOARD_SESSION_PASS selected_scope_actual_event");
    session.revoke();
    assert!(session.event().is_none());
    assert!(!session.query(88, "", None, true));
    let end = Instant::now() + Duration::from_secs(7);
    while session.state() != SessionState::Off {
        session.reap();
        assert!(Instant::now() < end);
        thread::sleep(Duration::from_millis(5));
    }
    println!("CLIPBOARD_SESSION_PASS revoke_session_no_stale_ui_content");
    // Actual rendering and WM_LBUTTONUP paths, not a fake broker. The source
    // remains the owned and foreground synthetic HWND above.
    let factory = ClipboardFactory::authenticated(&package).unwrap();
    super::clipboard_session::with_authenticated_island(factory, || {
        super::island::clipboard_ui_hosted_qa(
            w,
            |second| capture::qa_publish_variant(w, false, second).is_some(),
            |variant| capture::qa_publish_toast(w, variant),
        )
    })
}
