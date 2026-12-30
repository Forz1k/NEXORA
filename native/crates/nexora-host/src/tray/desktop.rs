//! An explicitly started, verified app-local desktop child. No command strings, paths,
//! restart timer, shell, system service or executable supplied through the named protocol.
use super::package::StudioPackage;
use crate::desktop_control as wire;
use std::ffi::c_void;
use std::io::{self, Read, Write};
use std::os::windows::io::{AsHandle, AsRawHandle, FromRawHandle, OwnedHandle};
use std::process::{Child, ChildStdin};
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicBool, AtomicU8, Ordering};
use std::sync::{Arc, Mutex, mpsc};
use std::time::{Duration, Instant};

type Raw = *mut c_void;
#[repr(C)]
#[derive(Default)]
struct BasicLimits {
    process_time: i64,
    job_time: i64,
    flags: u32,
    min_working_set: usize,
    max_working_set: usize,
    active_processes: u32,
    affinity: usize,
    priority: u32,
    scheduling: u32,
}
#[repr(C)]
#[derive(Default)]
struct ExtendedLimits {
    basic: BasicLimits,
    io_counters: [u64; 6],
    process_memory_limit: usize,
    job_memory_limit: usize,
    peak_process_memory: usize,
    peak_job_memory: usize,
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn CreateJobObjectW(attributes: Raw, name: *const u16) -> Raw;
    fn SetInformationJobObject(job: Raw, class: i32, info: *const ExtendedLimits, size: u32)
    -> i32;
    fn AssignProcessToJobObject(job: Raw, process: Raw) -> i32;
    fn WaitForSingleObject(handle: Raw, timeout: u32) -> u32;
    fn GetExitCodeProcess(handle: Raw, status: *mut u32) -> i32;
    fn GetProcessTimes(
        process: Raw,
        creation: *mut [u32; 2],
        exit: *mut [u32; 2],
        kernel: *mut [u32; 2],
        user: *mut [u32; 2],
    ) -> i32;
}
struct Job(OwnedHandle);
impl Job {
    fn new() -> io::Result<Self> {
        if size_of::<ExtendedLimits>() != 144 || std::mem::offset_of!(BasicLimits, flags) != 16 {
            return Err(io::ErrorKind::Unsupported.into());
        }
        // SAFETY: unnamed, non-inheritable kernel object; private to this owner.
        let raw = unsafe { CreateJobObjectW(null_mut(), null()) };
        if raw.is_null() {
            return Err(io::Error::last_os_error());
        }
        let job = Self(unsafe { OwnedHandle::from_raw_handle(raw) }); // SAFETY: sole owner of the newly created valid HANDLE.
        let mut limits = ExtendedLimits::default();
        limits.basic.flags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        // SAFETY: class 9 expects this initialized x64 JOBOBJECT_EXTENDED_LIMIT_INFORMATION.
        if unsafe { SetInformationJobObject(raw, 9, &limits, size_of::<ExtendedLimits>() as u32) }
            == 0
        {
            return Err(io::Error::last_os_error());
        }
        Ok(job)
    }
}

const ACK_MAX: Duration = Duration::from_secs(8);
const START_MAX: Duration = Duration::from_secs(14);
const STOP_MAX: Duration = Duration::from_millis(1200);
const RATE: Duration = Duration::from_millis(34);

const BROKER_DONE: u8 = 1;
const STOP_ACK: u8 = 2;
const FORCE_REQUEST: u8 = 4;
#[derive(Debug)]
struct PeerEnd {
    code: Option<i32>,
    force_requested: bool,
}
impl PeerEnd {
    fn success(&self) -> bool {
        self.code == Some(0) && !self.force_requested
    }
}
struct Peer {
    child: Child,
    wire: wire::Session<ChildStdin>,
    job: Option<Job>, // Hosted fixture owns it here; interactive owner retains it outside the broker.
}
impl Peer {
    fn new(
        package: &StudioPackage,
        isolated: bool,
        diagnostic: bool,
        on_lost: impl FnOnce() + Send + 'static,
    ) -> io::Result<Self> {
        let job = Job::new()?;
        let mut child = package.desktop(isolated, diagnostic)?;
        // SAFETY: both owned handles are valid. No START until the original child is assigned.
        if unsafe { AssignProcessToJobObject(job.0.as_raw_handle(), child.as_raw_handle()) } == 0 {
            let error = io::Error::last_os_error();
            drop(child.stdin.take()); // never send the startup frame
            let _ = child.kill();
            return Err(error);
        }
        let mut times = [[0u32; 2]; 4];
        let [create, exit, kernel, user] = &mut times;
        // SAFETY: GetProcessTimes receives 4 writable FILETIME buffers (two aligned DWORDs each).
        if unsafe { GetProcessTimes(child.as_raw_handle(), create, exit, kernel, user) } == 0 {
            return Err(io::Error::last_os_error());
        }
        let generation = (u64::from(create[1]) << 32) | u64::from(create[0]);
        if generation == 0 {
            return Err(io::ErrorKind::InvalidData.into());
        }
        let output = child.stdin.take().ok_or(io::ErrorKind::BrokenPipe)?;
        let mut input = child.stdout.take().ok_or(io::ErrorKind::BrokenPipe)?;
        let (sender, reply) = mpsc::sync_channel(1);
        std::thread::Builder::new()
            .name("desktop-ack".into())
            .spawn(move || {
                loop {
                    let mut bytes = [0; wire::FRAME];
                    if input.read_exact(&mut bytes).is_err() || sender.try_send(bytes).is_err() {
                        break;
                    }
                }
                drop(sender);
                on_lost();
            })?;
        Ok(Self {
            child,
            wire: wire::Session {
                output,
                reply,
                generation,
                next: 1,
            },
            job: Some(job),
        })
    }
    fn exchange(&mut self, kind: u8, flags: u16, timeout: Duration) -> io::Result<()> {
        self.wire.exchange(kind, flags, timeout)
    }
    fn complete(self) -> PeerEnd {
        let Self {
            mut child,
            wire,
            job: _job,
        } = self;
        drop(wire);
        // SAFETY: only the original process object. Post-STOP WPF teardown is bounded.
        if unsafe { WaitForSingleObject(child.as_raw_handle(), STOP_MAX.as_millis() as u32) } != 0 {
            let _ = child.kill(); // exact owned process, never an arbitrary PID
            return PeerEnd {
                code: None,
                force_requested: true,
            };
        }
        PeerEnd {
            code: child.try_wait().ok().flatten().and_then(|s| s.code()),
            force_requested: false,
        }
    }
}

pub(super) struct Owned {
    pending: Arc<Mutex<wire::Pending>>,
    wake: mpsc::SyncSender<()>,
    complete: mpsc::Receiver<()>,
    completion: Arc<AtomicU8>,
    // UI owner, not the broker. STOP can revoke the child even if a command
    // currently has a long startup timeout and stdout never answers.
    exact_process: OwnedHandle, // duplicate of the original child, never reopened by PID
    job: Option<Job>,
}
impl Owned {
    pub(super) fn start(
        package: &StudioPackage,
        isolated: bool,
        suspended: bool,
        standby: bool,
    ) -> io::Result<Self> {
        let pending = Arc::new(Mutex::new(wire::Pending::default()));
        let completion = Arc::new(AtomicU8::new(0));
        let broken = Arc::new(AtomicBool::new(false));
        let (wake, ready) = mpsc::sync_channel(1);
        let (signal, complete) = mpsc::sync_channel(1);
        let read_done = broken.clone();
        let wake_on_exit = wake.clone();
        let mut peer = Peer::new(package, isolated, false, move || {
            read_done.store(true, Ordering::Release);
            let _ = wake_on_exit.try_send(());
        })?;
        let exact_process = peer.child.as_handle().try_clone_to_owned()?;
        let job = peer.job.take().ok_or(io::ErrorKind::InvalidData)?;
        let state = pending.clone();
        let completed = completion.clone();
        let finish = move |end: PeerEnd, ack: bool| {
            let flags = BROKER_DONE
                | if ack { STOP_ACK } else { 0 }
                | if end.force_requested {
                    FORCE_REQUEST
                } else {
                    0
                };
            completed.store(flags, Ordering::Release);
            let _ = signal.try_send(());
        };
        std::thread::Builder::new()
            .name("desktop-control".into())
            .spawn(move || {
                let start = wire::POWER
                    | (if suspended { wire::SUSPENDED } else { 0 })
                    | (if standby { wire::STANDBY_ARM } else { 0 });
                if peer.exchange(wire::START, start, START_MAX).is_ok() {
                    let mut last = Instant::now();
                    while ready.recv().is_ok() && !broken.load(Ordering::Acquire) {
                        // Coalesce bursts into one latest value per state domain, plus reload
                        // and topology bits. No sleep/poll when idle; max 30 applied frames/sec.
                        std::thread::sleep(RATE.saturating_sub(last.elapsed()));
                        let next = state.lock().ok().and_then(|mut slot| slot.take());
                        if let Some((kind, flags)) = next {
                            let timeout = if kind == wire::STOP {
                                STOP_MAX
                            } else {
                                ACK_MAX
                            };
                            if peer.exchange(kind, flags, timeout).is_err() {
                                break;
                            }
                            if kind == wire::STOP {
                                finish(peer.complete(), true);
                                return;
                            }
                            last = Instant::now();
                        }
                    }
                }
                // EOF/disconnected/wrong ACK/timeout: never reopen another process or
                // retry an unacknowledged side effect. Release input, then bound old child.
                finish(peer.complete(), false);
            })?;
        Ok(Self {
            pending,
            wake,
            complete,
            completion,
            exact_process,
            job: Some(job),
        })
    }
    pub(super) fn finished(&self) -> bool {
        original_finished(
            &self.exact_process,
            self.completion.load(Ordering::Acquire) & BROKER_DONE != 0,
        )
    }
    pub(super) fn terminal_status(&self) -> Option<String> {
        let flags = self.completion.load(Ordering::Acquire);
        if !original_finished(&self.exact_process, flags & BROKER_DONE != 0) {
            return None;
        }
        let mut code = 0;
        // SAFETY: this exact, retained process was signalled above; code is one writable DWORD.
        let known =
            unsafe { GetExitCodeProcess(self.exact_process.as_raw_handle(), &mut code) } != 0;
        let reason = if self.job.is_none() || flags & FORCE_REQUEST != 0 {
            "запрошена принудительная остановка"
        } else if flags & STOP_ACK == 0 {
            "остановка без подтверждения Worker"
        } else if known && code == 0 {
            "штатная остановка"
        } else {
            "подтверждение получено, завершение с ошибкой или неизвестным кодом"
        };
        let observed = if known {
            code.to_string()
        } else {
            "недоступен".to_owned()
        };
        Some(format!("Рабочий стол: {reason}; код {observed}"))
    }
    pub(super) fn revoke_if_stopping(&mut self) {
        if self.stopping() && !self.finished() {
            // Closing only our own Job requests termination; retain the slot and
            // original process handle even if Windows has not completed that request.
            drop(self.job.take());
        }
    }
    pub(super) fn command(&self, byte: u8) {
        if let Ok(mut next) = self.pending.lock() {
            if next.stop {
                return;
            }
            match byte {
                1 => next.reload = true,
                2 => next.power = Some(true),
                3 => next.power = Some(false),
                4 => next.manual = Some(true),
                5 => next.manual = Some(false),
                6 => next.topology = true,
                8 => next.standby_disarm = true,
                _ => return,
            }
            let _ = self.wake.try_send(());
        }
    }
    pub(super) fn stopping(&self) -> bool {
        self.pending.lock().map_or(true, |s| s.stop)
    }
    pub(super) fn close_input(&self) {
        if let Ok(mut next) = self.pending.lock() {
            next.stop = true;
            let _ = self.wake.try_send(());
        }
    }
}
fn original_finished(process: &OwnedHandle, broker_done: bool) -> bool {
    // SAFETY: this is the original child process handle and a nonblocking wait.
    broker_done && unsafe { WaitForSingleObject(process.as_raw_handle(), 0) == 0 }
}

impl Drop for Owned {
    fn drop(&mut self) {
        self.close_input();
        if !self.finished() {
            // Wind down exact owned rendering and subscriptions before Host ends.
            let _ = self.complete.recv_timeout(Duration::from_millis(1700));
        }
    }
}

// Keep failures private, bounded and attributable in the hosted receipt. No caller
// paths or environment in these status codes; the actual gate remains fail-closed.
fn qa_step<T>(step: u8, value: io::Result<T>) -> Result<T, u8> {
    value.map_err(|error| {
        step + match error.kind() {
            io::ErrorKind::PermissionDenied => 1,
            io::ErrorKind::TimedOut => 2,
            io::ErrorKind::BrokenPipe | io::ErrorKind::UnexpectedEof => 3,
            io::ErrorKind::InvalidData | io::ErrorKind::InvalidInput => 4,
            _ => 5,
        }
    })
}

/// Actual owned app-local child, same frame codec/job/ack paths. It never uses the
/// desktop, owner profile, telemetry, external processes or an open listener.
pub(super) fn qa(package: &StudioPackage) -> Result<(), u8> {
    for (count, tier) in [(64, 10), (128, 40), (1000, 70)] {
        let mut peer = qa_step(tier, Peer::new(package, false, true, || {}))?;
        let delay = Duration::from_secs(2);
        qa_step(tier + 6, peer.exchange(wire::START, 0, START_MAX))?;
        for n in 0..count {
            let flags = if n % 2 == 0 {
                wire::MANUAL_ON
            } else {
                wire::MANUAL_OFF
            };
            qa_step(tier + 12, peer.exchange(wire::APPLY, flags, delay))?;
            if n == 0 {
                // Transport retries the one same completed request once. Child demands
                // strict alternating hold/release, so a second application would fail.
                let id = peer.wire.next - 1;
                qa_step(
                    tier + 18,
                    peer.wire.output.write_all(&wire::frame(
                        wire::APPLY,
                        flags,
                        id,
                        peer.wire.generation,
                    )),
                )?;
                let expected =
                    wire::frame(wire::ACK | wire::APPLY, flags, id, peer.wire.generation);
                if peer.wire.reply.recv_timeout(delay).ok() != Some(expected) {
                    return Err(tier + 24);
                }
            }
        }
        // Separate STOP acknowledgement from the outcome of actual process exit.
        if peer.exchange(wire::STOP, 0, delay).is_err() {
            return Err(tier + 25);
        }
        if !peer.complete().success() {
            return Err(tier + 26);
        }
    }
    let mut eof = qa_step(100, Peer::new(package, false, true, || {}))?;
    qa_step(106, eof.exchange(wire::START, 0, START_MAX))?;
    qa_step(112, eof.exchange(wire::APPLY, wire::MANUAL_ON, ACK_MAX))?;
    if !eof.complete().success() {
        return Err(118);
    }
    let mut malformed = qa_step(120, Peer::new(package, false, true, || {}))?;
    qa_step(126, malformed.exchange(wire::START, 0, START_MAX))?;
    if malformed.exchange(wire::APPLY, 0, ACK_MAX).is_ok() {
        return Err(132);
    }
    if malformed.complete().success() {
        return Err(133);
    }
    let mut dead = qa_step(140, Peer::new(package, false, true, || {}))?;
    qa_step(146, dead.exchange(wire::START, 0, START_MAX))?;
    qa_step(152, dead.child.kill())?;
    if qa_step(158, dead.child.wait())?.success() || dead.exchange(wire::STOP, 0, STOP_MAX).is_ok()
    {
        return Err(164);
    }

    let mut owned = qa_step(170, Peer::new(package, false, true, || {}))?;
    qa_step(176, owned.exchange(wire::START, 0, START_MAX))?;
    qa_step(182, owned.exchange(wire::APPLY, wire::MANUAL_ON, ACK_MAX))?;
    // The parent's kernel lifetime guard is revoked, equivalent to closing the
    // last job reference. No arbitrary process is stopped and no remote teardown.
    let Peer {
        mut child,
        wire: _held,
        job,
    } = owned;
    if qa_step(188, child.try_wait())?.is_some() {
        return Err(194);
    }
    drop(job);
    // SAFETY: wait boundedly on this same owned fixture process that was alive
    // immediately before closing its job. Exit code on last-handle close is not
    // a documented property of the Windows Job Objects contract.
    if unsafe { WaitForSingleObject(child.as_raw_handle(), 3000) } != 0
        || qa_step(195, child.try_wait())?.is_none()
    {
        return Err(201);
    }
    // Same exact app-local child, generation and private pipe; inert fixture
    // tests the new flags without requesting desktop visibility or profile data.
    let mut standby = qa_step(203, Peer::new(package, false, true, || {}))?;
    qa_step(209, standby.exchange(wire::START, wire::POWER | wire::STANDBY_ARM, START_MAX))?;
    qa_step(215, standby.exchange(wire::APPLY, wire::STANDBY_DISARM, ACK_MAX))?;
    qa_step(221, standby.exchange(wire::STOP, 0, STOP_MAX))?;
    if !standby.complete().success() { return Err(227); }
    let mut wrong = qa_step(229, Peer::new(package, false, true, || {}))?;
    qa_step(235, wrong.exchange(wire::START, 0, START_MAX))?;
    if wrong.exchange(wire::APPLY, wire::STANDBY_ARM, ACK_MAX).is_ok() { return Err(241); }
    if wrong.complete().success() { return Err(242); }
    Ok(())
}

/// GitHub-owned disposable parent only. Forward the already acknowledged worker
/// generation to the original QA launcher, then wait for its process-exit probe.
pub(super) fn qa_crash(package: &StudioPackage) -> io::Result<()> {
    let mut peer = Peer::new(package, false, true, || {})?;
    peer.exchange(wire::START, 0, START_MAX)?;
    peer.exchange(wire::APPLY, wire::MANUAL_ON, ACK_MAX)?;
    let mut report = [0u8; 20];
    report[..8].copy_from_slice(b"NXV20CR1");
    report[8..12].copy_from_slice(&peer.child.id().to_le_bytes());
    report[12..20].copy_from_slice(&peer.wire.generation.to_le_bytes());
    let mut stdout = io::stdout().lock();
    stdout.write_all(&report)?;
    stdout.flush()?;
    // Only the original verify-and-launch parent holds stdin, and never sends any
    // instructions. EOF still bounds scope if the tester itself disappears.
    let mut unexpected = [0];
    if io::stdin().read(&mut unexpected)? != 0 {
        return Err(io::ErrorKind::InvalidData.into());
    }
    let _ = peer.complete();
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_process_fence_fixture() {
        if std::env::var_os("NEXORA_TEST_EXIT_FENCE").is_some() {
            // Inert self-test child, no Windows shell, settings or arbitrary target.
            let mut output = std::io::stdout().lock();
            writeln!(output, "NX_FENCE_READY").unwrap();
            output.flush().unwrap();
            let mut input = [0];
            assert_eq!(std::io::stdin().read(&mut input).unwrap(), 0);
        }
    }
    #[test]
    fn fence_requires_broker_done_and_original_windows_exit() {
        use std::io::{BufRead, BufReader};
        use std::process::{Command, Stdio};
        let mut child = Command::new(std::env::current_exe().unwrap())
            .args([
                "--exact",
                "tray::desktop::tests::exact_process_fence_fixture",
                "--nocapture",
            ])
            .env("NEXORA_TEST_EXIT_FENCE", "1")
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .spawn()
            .unwrap();
        let process = child.as_handle().try_clone_to_owned().unwrap();
        let input = child.stdin.take().unwrap();
        let output = child.stdout.take().unwrap();
        let (ready, receipt) = mpsc::sync_channel(1);
        let reader = std::thread::spawn(move || {
            for line in BufReader::new(output).lines().map_while(Result::ok) {
                if line.ends_with("NX_FENCE_READY") {
                    let _ = ready.try_send(());
                }
            }
        });
        receipt
            .recv_timeout(Duration::from_secs(8))
            .expect("fixture did not execute");
        // Wait-free state checks; live-after-broker_done is the V22 regression.
        assert!(!original_finished(&process, true));
        drop(input);
        // SAFETY: retained original handle; a bounded wait even if fixture setup fails.
        assert_eq!(
            unsafe { WaitForSingleObject(process.as_raw_handle(), 8000) },
            0
        );
        assert!(child.wait().unwrap().success());
        reader.join().unwrap();
        assert!(!original_finished(&process, false));
        assert!(original_finished(&process, true));
    }
    #[test]
    fn windows_job_layout_and_ownership() {
        assert_eq!(size_of::<ExtendedLimits>(), 144);
        assert!(Job::new().is_ok());
    }
}
