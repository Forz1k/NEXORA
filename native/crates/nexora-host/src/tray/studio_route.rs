//! Fixed UI navigation on the existing verified Studio child relationship.
//! No caller-supplied path, arguments, process discovery, or public IPC endpoint.
use super::package::StudioPackage;
use super::wide;
use std::cell::{Cell, RefCell};
use std::ffi::c_void;
use std::io::{self, Write};
use std::process::Child;
use std::rc::Rc;
use std::sync::Arc;
use std::sync::atomic::{AtomicU8, Ordering};
use std::sync::mpsc::{self, TrySendError};
use std::time::{Duration, Instant};

const AURORA: u8 = 0x41;
const CLOSE: u8 = 0x53; // existing explicit close byte, never EOF
const OPEN_PENDING: u8 = 1;
const CLOSE_PENDING: u8 = 2;
const OPEN_INTERVAL: Duration = Duration::from_secs(2);

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub(super) enum RouteResult {
    Ready,
    Queued,
    StudioExists,
    Unavailable,
    Wait,
}
impl RouteResult {
    pub(super) fn label(self) -> &'static str {
        match self {
            Self::Ready => "Аврора · открыть в Studio",
            Self::Queued => "Аврора · запрос открытия передан",
            Self::StudioExists => "Аврора · Studio открыта; Настройки",
            Self::Unavailable => "Аврора · недоступно",
            Self::Wait => "Аврора · подожди",
        }
    }
}

pub(super) trait AuroraRoute {
    fn request_aurora(&self) -> RouteResult;
}

// Same private inherited pipe, held only by its original child generation.
// One coalescing wake slot. Never block the Island/tray STA on a child write.
// Explicit Host exit gets a small bounded opportunity to deliver the old close
// byte; if the pipe is unhealthy, do not force-close another process.
pub(super) struct StudioPipe {
    pending: Arc<AtomicU8>,
    wake: mpsc::SyncSender<()>,
    done: mpsc::Receiver<()>,
}
impl StudioPipe {
    pub(super) fn new(mut output: impl Write + Send + 'static) -> io::Result<Self> {
        let pending = Arc::new(AtomicU8::new(0));
        let state = Arc::clone(&pending);
        let (wake, ready) = mpsc::sync_channel(1);
        let (finish, done) = mpsc::sync_channel(1);
        std::thread::Builder::new()
            .name("studio-control".into())
            .spawn(move || {
                while ready.recv().is_ok() {
                    let action = state.swap(0, Ordering::AcqRel);
                    if action & CLOSE_PENDING != 0 {
                        let _ = output.write_all(&[CLOSE]);
                        break;
                    }
                    if action & OPEN_PENDING != 0 && output.write_all(&[AURORA]).is_err() {
                        break;
                    }
                }
                drop(output); // plain EOF is not a close instruction
                let _ = finish.try_send(());
            })?;
        Ok(Self {
            pending,
            wake,
            done,
        })
    }
    pub(super) fn aurora(&self) -> bool {
        self.pending.fetch_or(OPEN_PENDING, Ordering::AcqRel);
        !matches!(self.wake.try_send(()), Err(TrySendError::Disconnected(_)))
    }
    pub(super) fn close(self) {
        self.pending.fetch_or(CLOSE_PENDING, Ordering::AcqRel);
        let _ = self.wake.try_send(());
        let _ = self.done.recv_timeout(Duration::from_millis(250));
    }
}

struct StudioChild {
    process: Child,
    pipe: Option<StudioPipe>,
}
impl StudioChild {
    fn new(process: Child) -> Self {
        // Unchanged ordinary tray open/close, with no route worker.
        Self {
            process,
            pipe: None,
        }
    }
    fn queue_aurora(&mut self) -> bool {
        if self.pipe.is_none() {
            self.pipe = self
                .process
                .stdin
                .take()
                .and_then(|input| StudioPipe::new(input).ok());
        }
        self.pipe.as_ref().is_some_and(StudioPipe::aurora)
    }
    fn close(&mut self) {
        if let Some(pipe) = self.pipe.take() {
            pipe.close();
        } else if let Some(mut input) = self.process.stdin.take() {
            // Existing close-only behavior when no Aurora route was opted in.
            let _ = input.write_all(&[CLOSE]);
        }
    }
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn OpenMutexW(access: u32, inherit: i32, name: *const u16) -> *mut c_void;
    fn GetLastError() -> u32;
    fn CloseHandle(handle: *mut c_void) -> i32;
}

// Only the existing single-instance mutex is inspected. An inaccessible or
// ambiguous mutex is treated as occupied; we do not search for other processes.
fn studio_slot_free() -> bool {
    let name = wide("Local\\NEXORA.Foundation.v1");
    // SAFETY: ask Windows for this exact same-session mutex, no mutation or wait.
    let mutex = unsafe { OpenMutexW(0x0010_0000, 0, name.as_ptr()) };
    if mutex.is_null() {
        unsafe { GetLastError() == 2 } // ERROR_FILE_NOT_FOUND only
    } else {
        unsafe { CloseHandle(mutex) };
        false
    }
}

pub(super) struct StudioLauncher {
    package: Rc<StudioPackage>,
    child: RefCell<Option<StudioChild>>,
    last_open: Cell<Option<Instant>>,
    last_route: Cell<Option<Instant>>,
    persistent: bool,
    isolated: bool,
}
impl StudioLauncher {
    pub(super) fn new(package: Rc<StudioPackage>, persistent: bool, isolated: bool) -> Self {
        Self {
            package,
            child: RefCell::new(None),
            last_open: Cell::new(None),
            last_route: Cell::new(None),
            persistent,
            isolated,
        }
    }
    pub(super) fn route_available(&self) -> bool {
        self.persistent && !self.isolated && self.package.desktop_available()
    }
    fn reap(slot: &mut Option<StudioChild>) {
        if slot
            .as_mut()
            .is_some_and(|c| matches!(c.process.try_wait(), Ok(Some(_))))
        {
            slot.take();
        }
    }
    pub(super) fn open(&self) {
        if self
            .last_open
            .get()
            .is_some_and(|last| last.elapsed() < OPEN_INTERVAL)
        {
            return;
        }
        let mut slot = self.child.borrow_mut();
        Self::reap(&mut slot);
        if slot.is_some() {
            return; // exact process still live or status unavailable
        }
        self.last_open.set(Some(Instant::now()));
        if let Ok(child) = self.package.open_studio(self.persistent, self.isolated) {
            *slot = Some(StudioChild::new(child));
        }
    }
    pub(super) fn close_owned(&self) {
        if self.route_available()
            && let Some(child) = self.child.borrow_mut().as_mut()
        {
            child.close();
        }
    }
}
impl AuroraRoute for StudioLauncher {
    fn request_aurora(&self) -> RouteResult {
        if !self.route_available() {
            return RouteResult::Unavailable;
        }
        if self
            .last_route
            .get()
            .is_some_and(|last| last.elapsed() < OPEN_INTERVAL)
        {
            return RouteResult::Wait;
        }
        self.last_route.set(Some(Instant::now()));
        let mut slot = self.child.borrow_mut();
        Self::reap(&mut slot);
        if let Some(child) = slot.as_mut() {
            return if matches!(child.process.try_wait(), Ok(None)) && child.queue_aurora() {
                RouteResult::Queued
            } else {
                RouteResult::Unavailable
            };
        }
        // The initial Studio may have launched this persistent Host but it
        // does not possess this child's inherited pipe. Never spawn over it.
        if !studio_slot_free() {
            return RouteResult::StudioExists;
        }
        if self
            .last_open
            .get()
            .is_some_and(|last| last.elapsed() < OPEN_INTERVAL)
        {
            return RouteResult::Wait;
        }
        self.last_open.set(Some(Instant::now()));
        let Ok(child) = self.package.open_studio(true, false) else {
            return RouteResult::Unavailable;
        };
        let mut owned = StudioChild::new(child);
        let queued = owned.queue_aurora();
        *slot = Some(owned);
        if queued {
            RouteResult::Queued
        } else {
            RouteResult::Unavailable
        }
    }
}

#[cfg(test)]
pub(super) mod tests {
    use super::*;
    use std::io::Read;
    use std::os::windows::io::{FromRawHandle, OwnedHandle};
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn CreatePipe(
            read: *mut *mut c_void,
            write: *mut *mut c_void,
            attrs: *mut c_void,
            size: u32,
        ) -> i32;
    }
    pub(in crate::tray) fn private_pipe() -> (std::fs::File, std::fs::File) {
        let (mut read, mut write) = (std::ptr::null_mut(), std::ptr::null_mut());
        // SAFETY: two owned local non-inheritable handles; no existing pipe or path is used.
        assert_ne!(
            unsafe { CreatePipe(&mut read, &mut write, std::ptr::null_mut(), 0) },
            0
        );
        // SAFETY: CreatePipe initialized distinct handles that are transferred to owned Files exactly once.
        unsafe {
            (
                std::fs::File::from(OwnedHandle::from_raw_handle(read)),
                std::fs::File::from(OwnedHandle::from_raw_handle(write)),
            )
        }
    }
    // Called only by the explicit hosted owned-HWND fixture. Refuse an
    // existing application mutex; create/close only our fresh synthetic one.
    pub(in crate::tray) fn verify_empty_and_occupied_slot() {
        #[link(name = "kernel32")]
        unsafe extern "system" {
            fn CreateMutexW(attributes: *mut c_void, initial: i32, name: *const u16)
            -> *mut c_void;
        }
        assert!(
            studio_slot_free(),
            "runner already has a Studio mutex; refuse"
        );
        let name = wide("Local\\NEXORA.Foundation.v1");
        // SAFETY: fresh hosted fixture mutex, no owner acquisition.
        let handle = unsafe { CreateMutexW(std::ptr::null_mut(), 0, name.as_ptr()) };
        assert!(!handle.is_null());
        let occupied = !studio_slot_free();
        unsafe { CloseHandle(handle) };
        assert!(occupied && studio_slot_free());
    }

    #[test]
    fn exact_private_route_and_old_close_bytes() {
        let (mut read, write) = private_pipe();
        let writer = StudioPipe::new(write).unwrap();
        assert!(writer.aurora());
        let mut byte = [0];
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [AURORA]);
        writer.close();
        read.read_exact(&mut byte).unwrap();
        assert_eq!(byte, [CLOSE]);
        assert_eq!(read.read(&mut byte).unwrap(), 0);
        let (mut read, write) = private_pipe();
        drop(StudioPipe::new(write).unwrap());
        assert_eq!(
            read.read(&mut byte).unwrap(),
            0,
            "EOF never writes the close byte"
        );
    }

    #[test]
    #[ignore = "only spawned as this exact owned test binary by the Studio pipe fixture"]
    fn owned_studio_pipe_receiver() {
        let mode = std::env::var("NEXORA_STUDIO_PIPE_TEST_CHILD").unwrap();
        let mut input = std::io::stdin().lock();
        let mut byte = [0];
        input.read_exact(&mut byte).unwrap();
        if mode == "route" {
            assert_eq!(byte, [AURORA]);
            println!("NEXORA_OWNED_ROUTE_BYTE_READ");
            std::io::stdout().flush().unwrap();
            input.read_exact(&mut byte).unwrap();
        } else {
            assert_eq!(mode, "direct");
        }
        assert_eq!(byte, [CLOSE]);
        assert_eq!(input.read(&mut byte).unwrap(), 0);
    }

    #[test]
    fn ordinary_child_stays_close_only_and_explicit_route_is_lazy() {
        use std::io::{BufRead, BufReader};
        use std::process::{Command, Stdio};
        for mode in ["direct", "route"] {
            // Fixed invocation of this test's exact own binary; no supplied path,
            // installed Studio, arbitrary process or desktop effects.
            let process = Command::new(std::env::current_exe().unwrap())
                .args([
                    "--exact",
                    "tray::studio_route::tests::owned_studio_pipe_receiver",
                    "--ignored",
                    "--nocapture",
                ])
                .env("NEXORA_STUDIO_PIPE_TEST_CHILD", mode)
                .stdin(Stdio::piped())
                .stdout(Stdio::piped())
                .stderr(Stdio::null())
                .spawn()
                .unwrap();
            let mut child = StudioChild::new(process);
            assert!(
                child.pipe.is_none() && child.process.stdin.is_some(),
                "ordinary reopen is lazy"
            );
            let stdout = child.process.stdout.take().unwrap();
            let (sent, got) = mpsc::sync_channel(1);
            let reader = std::thread::spawn(move || {
                for line in BufReader::new(stdout).lines().map_while(Result::ok) {
                    if line.contains("NEXORA_OWNED_ROUTE_BYTE_READ") {
                        let _ = sent.try_send(());
                    }
                }
            });
            let receipt = if mode == "route" {
                child.queue_aurora()
                    && child.pipe.is_some()
                    && child.process.stdin.is_none()
                    && got.recv_timeout(Duration::from_secs(5)).is_ok()
            } else {
                true
            };
            child.close();
            let deadline = Instant::now() + Duration::from_secs(5);
            let success = loop {
                match child.process.try_wait() {
                    Ok(Some(status)) => break status.success(),
                    Ok(None) if Instant::now() < deadline => {
                        std::thread::sleep(Duration::from_millis(15))
                    }
                    _ => {
                        let _ = child.process.kill(); // exact test-owned proc only
                        let _ = child.process.wait();
                        break false;
                    }
                }
            };
            reader.join().unwrap();
            assert!(receipt && success, "actual owned child byte path: {mode}");
        }
    }
}
