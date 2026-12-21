//! Experimental Windows-only local transport. First instance, logon ACL and
//! peer-token check. No command execution, persistent configuration or service.
use crate::{lease::Lease, runtime};
use std::ffi::c_void;
use std::io::{self, Read, Write};
use std::ptr::{null, null_mut};
use std::time::{Duration, Instant};

type Raw = *mut c_void;
const INVALID: Raw = usize::MAX as Raw;
const ERROR_PIPE_CONNECTED: i32 = 535;
const ERROR_IO_PENDING: i32 = 997;

#[repr(C)]
struct Security {
    length: u32,
    descriptor: Raw,
    inherit: i32,
}
#[repr(C)]
struct Overlapped {
    internal: usize,
    internal_high: usize,
    offsets: [u32; 2],
    event: Raw,
}

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetCurrentProcess() -> Raw;
    fn GetCurrentProcessId() -> u32;
    fn OpenProcess(access: u32, inherit: i32, pid: u32) -> Raw;
    fn CloseHandle(handle: Raw) -> i32;
    fn LocalFree(handle: Raw) -> Raw;
    fn ProcessIdToSessionId(pid: u32, session: *mut u32) -> i32;
    fn GetNamedPipeClientProcessId(pipe: Raw, pid: *mut u32) -> i32;
    fn CreateNamedPipeW(
        name: *const u16,
        open_mode: u32,
        pipe_mode: u32,
        max: u32,
        out_size: u32,
        in_size: u32,
        timeout: u32,
        security: *mut Security,
    ) -> Raw;
    fn SetLastError(code: u32);
    fn CreateMutexExW(security: *mut Security, name: *const u16, flags: u32, access: u32) -> Raw;
    fn CreateEventW(security: Raw, manual: i32, initial: i32, name: *const u16) -> Raw;
    fn ConnectNamedPipe(pipe: Raw, overlapped: *mut Overlapped) -> i32;
    fn DisconnectNamedPipe(pipe: Raw) -> i32;
    fn ReadFile(handle: Raw, buffer: Raw, count: u32, read: *mut u32, io: *mut Overlapped) -> i32;
    fn WriteFile(
        handle: Raw,
        buffer: *const c_void,
        count: u32,
        write: *mut u32,
        io: *mut Overlapped,
    ) -> i32;
    fn CancelIoEx(handle: Raw, io: *mut Overlapped) -> i32;
    fn GetOverlappedResult(
        handle: Raw,
        io: *mut Overlapped,
        transferred: *mut u32,
        wait: i32,
    ) -> i32;
    fn WaitForSingleObject(handle: Raw, millis: u32) -> u32;
    fn WaitForMultipleObjects(count: u32, handles: *const Raw, all: i32, millis: u32) -> u32;
}
#[link(name = "advapi32")]
unsafe extern "system" {
    fn OpenProcessToken(process: Raw, access: u32, token: *mut Raw) -> i32;
    fn GetTokenInformation(token: Raw, class: u32, output: Raw, size: u32, used: *mut u32) -> i32;
    fn ConvertSidToStringSidW(sid: Raw, text: *mut *mut u16) -> i32;
    fn ConvertStringSecurityDescriptorToSecurityDescriptorW(
        text: *const u16,
        revision: u32,
        descriptor: *mut Raw,
        size: *mut u32,
    ) -> i32;
}

struct Handle(Raw);
impl Handle {
    fn checked(raw: Raw) -> io::Result<Self> {
        if raw == INVALID || raw.is_null() {
            Err(io::Error::last_os_error())
        } else {
            Ok(Self(raw))
        }
    }
}
impl Drop for Handle {
    fn drop(&mut self) {
        // SAFETY: this type wraps an owned CloseHandle-compatible handle, never a pseudo handle.
        unsafe { CloseHandle(self.0) };
    }
}
struct LocalMemory(Raw);
impl Drop for LocalMemory {
    fn drop(&mut self) {
        // SAFETY: only Win32 descriptor/string results allocated for LocalFree enter this wrapper.
        unsafe { LocalFree(self.0) };
    }
}
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}
fn failed() -> io::Error {
    io::Error::from(io::ErrorKind::PermissionDenied)
}
fn pid_session(pid: u32) -> io::Result<u32> {
    let mut result = 0;
    // SAFETY: result is a writable u32 and the API accepts a numeric PID.
    if unsafe { ProcessIdToSessionId(pid, &mut result) } == 0 {
        return Err(io::Error::last_os_error());
    }
    Ok(result)
}
fn security_token(process: Raw) -> io::Result<Handle> {
    let mut token = null_mut();
    // SAFETY: process is a live PROCESS_QUERY_LIMITED_INFORMATION handle or GetCurrentProcess pseudo handle.
    if unsafe { OpenProcessToken(process, 0x0008, &mut token) } == 0 {
        return Err(io::Error::last_os_error());
    }
    Handle::checked(token)
}
fn sid(token: &Handle, logon: bool) -> io::Result<String> {
    let mut info = [0usize; 128];
    let mut returned = 0;
    // SAFETY: info is aligned storage for a TokenUser or TokenLogonSid result.
    let ok = unsafe {
        GetTokenInformation(
            token.0,
            if logon { 28 } else { 1 },
            info.as_mut_ptr().cast(),
            size_of_val(&info) as u32,
            &mut returned,
        )
    };
    if ok == 0 {
        return Err(io::Error::last_os_error());
    }
    if returned as usize > size_of_val(&info) || (returned as usize) < size_of::<usize>() * 2 {
        return Err(failed());
    }
    // x64 TOKEN_GROUPS starts with u32 GroupCount+alignment and one SID_AND_ATTRIBUTES.
    if logon && (info[0] as u32 != 1 || (returned as usize) < size_of::<usize>() * 3) {
        return Err(failed());
    }
    let raw = info[usize::from(logon)];
    if raw < info.as_ptr().addr() || raw >= info.as_ptr().addr() + returned as usize {
        return Err(failed());
    }
    let mut string = null_mut();
    // SAFETY: GetTokenInformation returned a validated SID whose storage remains live above.
    if unsafe { ConvertSidToStringSidW(raw as Raw, &mut string) } == 0 {
        return Err(io::Error::last_os_error());
    }
    let _string = LocalMemory(string.cast());
    let mut out = String::new();
    for i in 0..184 {
        // SAFETY: ConvertSidToStringSidW returns a null-terminated Win32 allocated wide string;
        // the loop stops at the terminator and rejects an unexpectedly oversized SID.
        let x = unsafe { string.add(i).read() };
        if x == 0 {
            return if out.starts_with("S-") {
                Ok(out)
            } else {
                Err(failed())
            };
        }
        if x != 83 && x != 45 && !(48..=57).contains(&x) {
            return Err(failed());
        }
        out.push(char::from(x as u8));
    }
    Err(failed())
}

struct Pipe {
    handle: Handle,
    deadline: Option<Instant>,
    tray_events: Option<(usize, usize)>,
}
impl Pipe {
    fn invoke(
        &self,
        connect: bool,
        action: impl FnOnce(*mut Overlapped) -> i32,
    ) -> io::Result<u32> {
        if let Some((stop, refresh)) = self.tray_events {
            // SAFETY: tray Control owns both kernel events until active I/O has drained.
            if unsafe { WaitForSingleObject(stop as Raw, 0) } == 0 {
                return Err(io::ErrorKind::ConnectionAborted.into());
            }
            // SAFETY: this auto-reset signal only retires the current Host pipe link.
            if unsafe { WaitForSingleObject(refresh as Raw, 0) } == 0 {
                return Err(io::ErrorKind::ConnectionReset.into());
            }
        }
        if self.deadline.is_some_and(|end| Instant::now() >= end) {
            return Err(io::ErrorKind::TimedOut.into());
        }
        // SAFETY: CreateEventW with null arguments creates a private unnamed non-inherited event.
        let event = Handle::checked(unsafe { CreateEventW(null_mut(), 1, 0, null()) })?;
        let mut operation = Overlapped {
            internal: 0,
            internal_high: 0,
            offsets: [0; 2],
            event: event.0,
        };
        let immediate = action(&mut operation);
        if immediate == 0 {
            let last = io::Error::last_os_error();
            match last.raw_os_error() {
                Some(ERROR_PIPE_CONNECTED) if connect => return Ok(0),
                Some(ERROR_IO_PENDING) => {}
                _ => return Err(last),
            }
        }
        let mut processed = 0;
        if immediate == 0 {
            let millis = self.deadline.map_or(u32::MAX, |end| {
                end.saturating_duration_since(Instant::now())
                    .as_millis()
                    .clamp(1, u128::from(u32::MAX - 1)) as u32
            });
            // SAFETY: OVERLAPPED and optional stop/refresh handles are all retained until completion.
            // Stop and refresh are ordered first, so a queued power transition outranks a stale frame.
            let (wait, target) = unsafe {
                if let Some((stop, refresh)) = self.tray_events {
                    (
                        WaitForMultipleObjects(
                            3,
                            [stop as Raw, refresh as Raw, event.0].as_ptr(),
                            0,
                            millis,
                        ),
                        2,
                    )
                } else {
                    (WaitForSingleObject(event.0, millis), 0)
                }
            };
            if wait != target {
                // SAFETY: OVERLAPPED storage and caller buffer are kept pinned until the
                // kernel signals its event, including while cancellation is pending.
                unsafe {
                    CancelIoEx(self.handle.0, &mut operation);
                }
                // CancelIoEx is asynchronous. Do not wait indefinitely or return while a
                // kernel write to our frame storage could still be outstanding. This path
                // runs only in the dedicated, read-only Host, which owns no user data.
                // SAFETY: event remains live; a signalled private event means completion.
                if unsafe { WaitForSingleObject(event.0, 750) } != 0 {
                    std::process::exit(74); // no Rust stack unwinding; Windows owns pending I/O teardown
                }
                let outcome = match (self.tray_events.is_some(), wait) {
                    (true, 0) => io::ErrorKind::ConnectionAborted,
                    (true, 1) => io::ErrorKind::ConnectionReset,
                    (_, 258) => io::ErrorKind::TimedOut,
                    _ => io::ErrorKind::Other,
                };
                return Err(outcome.into());
            }
        }
        // SAFETY: OVERLAPPED storage remains valid and completion was synchronous or event-signaled.
        if unsafe { GetOverlappedResult(self.handle.0, &mut operation, &mut processed, 0) } == 0 {
            return Err(io::Error::last_os_error());
        }
        Ok(processed)
    }

    fn authenticate_client(&self, identity: &str, session: u32) -> io::Result<()> {
        let mut pid = 0;
        // SAFETY: completed server connection and valid writable PID storage.
        if unsafe { GetNamedPipeClientProcessId(self.handle.0, &mut pid) } == 0 || pid == 0 {
            return Err(failed());
        }
        // SAFETY: OpenProcess is restricted to query access and is not inherited.
        let peer = Handle::checked(unsafe { OpenProcess(0x1000, 0, pid) })?;
        if pid_session(pid)? != session || sid(&security_token(peer.0)?, false)? != identity {
            return Err(failed());
        }
        // SAFETY: same pipe, bounded lifetime; verify again with the peer process handle held.
        let mut actual = 0;
        if unsafe { GetNamedPipeClientProcessId(self.handle.0, &mut actual) } == 0 || actual != pid
        {
            return Err(failed());
        }
        Ok(())
    }
}
impl Read for Pipe {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        let count =
            u32::try_from(buf.len()).map_err(|_| io::Error::from(io::ErrorKind::InvalidInput))?;
        match self.invoke(false, |io| {
            // SAFETY: mutable buffer remains borrowed until invoke has completed or cancelled and drained.
            unsafe {
                ReadFile(
                    self.handle.0,
                    buf.as_mut_ptr().cast(),
                    count,
                    null_mut(),
                    io,
                )
            }
        }) {
            Ok(x) => Ok(x as usize),
            Err(error) if matches!(error.raw_os_error(), Some(109 | 232 | 233)) => Ok(0),
            Err(error) => Err(error),
        }
    }
}
impl Write for Pipe {
    fn write(&mut self, buf: &[u8]) -> io::Result<usize> {
        let count =
            u32::try_from(buf.len()).map_err(|_| io::Error::from(io::ErrorKind::InvalidInput))?;
        self.invoke(false, |io| {
            // SAFETY: buffer remains borrowed until invoke has completed or cancelled and drained.
            unsafe { WriteFile(self.handle.0, buf.as_ptr().cast(), count, null_mut(), io) }
        })
        .map(|bytes| bytes as usize)
    }
    fn flush(&mut self) -> io::Result<()> {
        // Do not call FlushFileBuffers (can block waiting for a peer). Replies are framed.
        Ok(())
    }
}
impl runtime::LocalConnection for Pipe {
    fn deadline(&mut self, end: Instant) {
        self.deadline = Some(end);
    }
}

const LIFETIME: Duration = Duration::from_secs(3600);
const HEADLESS_V14_BUDGET: Duration = Duration::from_secs(4_200);
/// Hold a non-owned mutex object handle for the native tray lifetime. Unlike an
/// endpoint name, this guard is deliberately stable across Studio package hashes.
fn tray_session_guard(identity: &str, logon: &str) -> io::Result<Handle> {
    let name = wide(&format!(r"Local\NEXORA.NativeTray.Session.{identity}"));
    let acl = wide(&format!("O:{identity}D:P(A;;0x00100000;;;{logon})"));
    let mut descriptor = null_mut();
    // SAFETY: SDDL is nul-terminated and the allocated descriptor is RAII-owned.
    if unsafe {
        ConvertStringSecurityDescriptorToSecurityDescriptorW(
            acl.as_ptr(),
            1,
            &mut descriptor,
            null_mut(),
        )
    } == 0
    {
        return Err(io::Error::last_os_error());
    }
    let descriptor = LocalMemory(descriptor);
    let mut security = Security {
        length: size_of::<Security>() as u32,
        descriptor: descriptor.0,
        inherit: 0,
    };
    // SAFETY: local per-session name, noninheritable handle, and we never acquire
    // ownership or modify another mutex. The new handle is the entire guard.
    let (raw, status) = unsafe {
        SetLastError(0);
        let raw = CreateMutexExW(&mut security, name.as_ptr(), 0, 0x0010_0000);
        (raw, io::Error::last_os_error())
    };
    if raw.is_null() || raw == INVALID {
        return Err(status);
    }
    let lock = Handle(raw);
    if status.raw_os_error() == Some(183) {
        return Err(io::ErrorKind::AlreadyExists.into());
    }
    Ok(lock)
}

fn transport(
    ticket: &str,
    timed: Option<(Duration, u32)>,
    tray: Option<(u32, &str, bool)>,
) -> io::Result<u8> {
    if ticket.len() != 32
        || !ticket
            .bytes()
            .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
    {
        return Err(io::ErrorKind::InvalidInput.into());
    }
    // SAFETY: pseudo handle is not owned; no privileges requested except TOKEN_QUERY.
    let owner = security_token(unsafe { GetCurrentProcess() })?;
    let identity = sid(&owner, false)?;
    let logon = sid(&owner, true)?;
    let _tray_session = if tray.is_some() {
        Some(tray_session_guard(&identity, &logon)?)
    } else {
        None
    };
    // SAFETY: GetCurrentProcessId always returns the current process's valid numeric identity.
    let session = pid_session(unsafe { GetCurrentProcessId() })?;
    let name = wide(&format!(
        r"\\.\pipe\NEXORA.V13.{identity}.{session}.{ticket}"
    ));
    // Specific FILE_GENERIC_READ and WRITE bits, minus FILE_APPEND_DATA / CREATE_PIPE_INSTANCE.
    let acl = wide(&format!("O:{identity}D:P(A;;0x0012019B;;;{logon})"));
    let mut descriptor = null_mut();
    // SAFETY: SDDL string is nul-terminated, and Win32 owns descriptor allocation until LocalFree.
    if unsafe {
        ConvertStringSecurityDescriptorToSecurityDescriptorW(
            acl.as_ptr(),
            1,
            &mut descriptor,
            null_mut(),
        )
    } == 0
    {
        return Err(io::Error::last_os_error());
    }
    let descriptor = LocalMemory(descriptor);
    let mut security = Security {
        length: size_of::<Security>() as u32,
        descriptor: descriptor.0,
        inherit: 0,
    };
    // SAFETY: local name and security attributes are live for the call; owner/DACL and local-only mode
    // are explicit, the handle is noninherited and only one first pipe instance may exist.
    let handle = Handle::checked(unsafe {
        CreateNamedPipeW(
            name.as_ptr(),
            3 | 0x4000_0000 | 0x0008_0000,
            8,
            1,
            1024,
            1024,
            1000,
            &mut security,
        )
    })?;
    let control = tray
        .map(|(owner, identity, isolated)| {
            crate::tray::Control::launch(owner, identity, timed.is_none(), isolated)
        })
        .transpose()?;
    let mut lease = Lease::new(Instant::now(), timed);
    let end = lease.deadline();
    // Only the compatibility/QA modes have an absolute process watchdog.
    // In the user's desktop session an idle listener waits on kernel events,
    // with finite limits on each connected client and pending overlapped cancel.
    if let Some((budget, _)) = timed {
        let watchdog = budget
            + if control.is_some() {
                Duration::from_secs(4)
            } else {
                Duration::ZERO
            };
        std::thread::spawn(move || {
            std::thread::sleep(watchdog);
            std::process::exit(3);
        });
    }
    let mut pipe = Pipe {
        handle,
        deadline: end,
        tray_events: control.as_ref().map(crate::tray::Control::events),
    };
    while lease.next(Instant::now()) {
        pipe.deadline = lease.wait_for_client(Instant::now(), control.is_some());
        let connected = pipe.invoke(true, |op| {
            // SAFETY: the owned instance and operation are live until completed or drained.
            unsafe { ConnectNamedPipe(pipe.handle.0, op) }
        });
        if let Err(error) = connected {
            // Client can vanish before ConnectNamedPipe claims it. Drain that one and retry.
            if matches!(error.raw_os_error(), Some(232 | 233))
                || error.kind() == io::ErrorKind::ConnectionReset
            {
                // SAFETY: operation just returned/drained and cannot touch this instance.
                unsafe { DisconnectNamedPipe(pipe.handle.0) };
                continue;
            }
            return if matches!(
                error.kind(),
                io::ErrorKind::TimedOut | io::ErrorKind::ConnectionAborted
            ) {
                Ok(0)
            } else {
                Err(error)
            };
        }
        if pipe.authenticate_client(&identity, session).is_ok()
            && runtime::serve_local(&mut pipe, end, || {
                control.as_ref().map_or(0, |tray| {
                    8 | if timed.is_none() {
                        16 | if tray.icon_ready() { 32 } else { 0 }
                    } else {
                        0
                    }
                })
            })
        {
            return Ok(0);
        }
        // SAFETY: serve_local is synchronous and cancelled/drained all completed reads/writes first.
        unsafe { DisconnectNamedPipe(pipe.handle.0) };
    }
    Ok(0)
}

pub(crate) fn run(ticket: &str) -> u8 {
    if cfg!(target_pointer_width = "64") {
        transport(ticket, Some((LIFETIME, 256)), None).unwrap_or(2)
    } else {
        2
    }
}

/// Explicit headless lifecycle fixture only. No shell, no profile, no default runtime.
pub(crate) fn run_headless_v14(ticket: &str) -> u8 {
    if cfg!(target_pointer_width = "64") {
        transport(ticket, Some((HEADLESS_V14_BUDGET, 4096)), None).unwrap_or(2)
    } else {
        2
    }
}

/// User-selected native tray. A local UI action authorizes only the fixed verified
/// Studio binary; existing IPC commands and access checks stay unchanged.
pub(crate) fn run_tray(
    ticket: &str,
    owner: u32,
    identity: &str,
    persistent: bool,
    isolated: bool,
) -> u8 {
    if cfg!(target_pointer_width = "64") {
        let timed = (!persistent).then_some((Duration::from_secs(8 * 3600), 16_384));
        transport(ticket, timed, Some((owner, identity, isolated))).unwrap_or(2)
    } else {
        2
    }
}
