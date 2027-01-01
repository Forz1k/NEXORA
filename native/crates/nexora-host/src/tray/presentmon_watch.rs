//! Package-anchored 30s manual / maximum 600s profile guards. The trial role remains diagnostic-only. This watchdog never opens a game or starts a provider.
//! The sole logger name it can control is generated here and was verified absent before acknowledgement.
use super::{
    Raw, clipboard_worker,
    package::{self, StudioPackage},
};
use std::io::{self, Read, Write};
use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use std::ptr::null_mut;
use std::time::{Duration, Instant};
const ABSENT: u32 = 4201;
fn bad() -> io::Error {
    io::ErrorKind::InvalidData.into()
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn OpenProcess(access: u32, inherit: i32, pid: u32) -> Raw;
    fn GetCurrentProcess() -> Raw;
    fn WaitForSingleObject(h: Raw, ms: u32) -> u32;
    fn GetStdHandle(which: u32) -> Raw;
    fn PeekNamedPipe(
        h: Raw,
        buf: Raw,
        size: u32,
        read: *mut u32,
        available: *mut u32,
        left: *mut u32,
    ) -> i32;
}
#[link(name = "advapi32")]
unsafe extern "system" {
    fn ControlTraceW(handle: u64, name: *const u16, props: *mut u8, op: u32) -> u32;
}
#[link(name = "bcrypt")]
unsafe extern "system" {
    fn BCryptGenRandom(alg: Raw, out: *mut u8, size: u32, flags: u32) -> i32;
}
fn inspect(name: &[u16], op: u32) -> (u32, [u8; 16]) {
    let mut props = [0u64; 512]; // 4 KiB aligned, x64 EVENT_TRACE_PROPERTIES
    let bytes = unsafe { std::slice::from_raw_parts_mut(props.as_mut_ptr().cast::<u8>(), 4096) };
    bytes[..4].copy_from_slice(&4096u32.to_le_bytes());
    bytes[116..120].copy_from_slice(&120u32.to_le_bytes());
    let rc = unsafe { ControlTraceW(0, name.as_ptr(), bytes.as_mut_ptr(), op) };
    (rc, bytes[24..40].try_into().unwrap())
}
fn wait_input(parent: Raw, n: u32, limit: Duration) -> io::Result<()> {
    let start = Instant::now();
    loop {
        let mut available = 0;
        let stdin = unsafe { GetStdHandle((-10i32) as u32) };
        if unsafe { PeekNamedPipe(stdin, null_mut(), 0, null_mut(), &mut available, null_mut()) }
            == 0
            || unsafe { WaitForSingleObject(parent, 0) } != 258
            || start.elapsed() >= limit
        {
            return Err(bad());
        }
        if available >= n {
            return Ok(());
        }
        std::thread::sleep(Duration::from_millis(40));
    }
}
pub(super) fn run_profile(owner: u32, identity: &str) -> u8 {
    inner(owner, identity, 3, 615).map_or(2, |_| 0)
}
pub(super) fn run_short(owner: u32, identity: &str) -> u8 {
    inner(owner, identity, 2, 45).map_or(2, |_| 0)
}
#[cfg(nexora_pm_watch_qa)]
pub(super) fn run_qa(owner: u32, identity: &str) -> u8 {
    inner(owner, identity, 1, 615).map_or(2, |_| 0)
}
fn inner(owner: u32, identity: &str, role: u8, limit: u64) -> io::Result<()> {
    if usize::BITS != 64
        || owner == 0
        || owner != package::parent_pid()?
        || !clipboard_worker::pipe_origin(owner)
    {
        return Err(bad());
    }
    let raw = unsafe { OpenProcess(0x0010_1000, 0, owner) };
    if raw.is_null() || raw.addr() == usize::MAX {
        return Err(bad());
    }
    let parent = unsafe { OwnedHandle::from_raw_handle(raw) };
    let ph = parent.as_raw_handle();
    let pg = clipboard_worker::generation(ph)?;
    let cg = clipboard_worker::generation(unsafe { GetCurrentProcess() })?;
    let _hold = StudioPackage::from_island_parent(owner, identity)?;
    wait_input(ph, 48, Duration::from_secs(8))?;
    let mut hello = [0u8; 48];
    io::stdin().read_exact(&mut hello)?;
    if hello[..5] != *b"NXWG\x01"
        || hello[5] != role
        || hello[6..8] != [0; 2]
        || hello[8..12] != owner.to_le_bytes()
        || hello[12..16] != [0; 4]
        || hello[16..24] != pg.to_le_bytes()
        || hello[24..32] != cg.to_le_bytes()
        || hello[32..] == [0; 16]
        || !clipboard_worker::pipe_origin(owner)
    {
        return Err(bad());
    }
    let mut token = [0; 16];
    if unsafe { BCryptGenRandom(null_mut(), token.as_mut_ptr(), 16, 2) } < 0 || token == [0; 16] {
        return Err(bad());
    }
    let label = format!(
        "NEXORA-LIVE-{}",
        token.iter().map(|b| format!("{b:02x}")).collect::<String>()
    );
    let name = super::wide(&label);
    if inspect(&name, 0).0 != ABSENT {
        return Err(bad());
    }
    hello[5] = 0x80 | role;
    let mut output = io::stdout().lock();
    output.write_all(&hello)?;
    output.write_all(&token)?;
    output.flush()?;
    let start = Instant::now();
    let mut instance = None;
    let mut acquired = false;
    // A hard-killed parent cannot extend this scope. No CLI-supplied logger name, PID or command.
    while start.elapsed() < Duration::from_secs(limit) {
        let (rc, guid) = inspect(&name, 0);
        if rc == 0 {
            if guid == [0; 16] || instance.is_some_and(|x| x != guid) {
                return Err(bad());
            }
            if !acquired {
                instance = Some(guid);
                acquired = true; /* do not exit without cleanup on pipe loss */
            }
        } else if rc == ABSENT && acquired && role == 1 {
            break;
        } else if rc != ABSENT {
            return Err(bad());
        }
        // Ordinary short capture: remain the package-attested guard even after ETW naturally ends,
        // until its owner finishes draining CLI output and closes the sole input writer.
        if !acquired && start.elapsed() >= Duration::from_secs(10) {
            break;
        }
        if wait_input(
            ph,
            1,
            Duration::from_millis(if acquired { 700 } else { 120 }),
        )
        .is_ok()
        {
            break;
        }
        let mut available = 0;
        if unsafe { WaitForSingleObject(ph, 0) } != 258
            || unsafe {
                PeekNamedPipe(
                    GetStdHandle((-10i32) as u32),
                    null_mut(),
                    0,
                    null_mut(),
                    &mut available,
                    null_mut(),
                )
            } == 0
        {
            break;
        }
    }
    // Own the name issuance. If the parent disappeared between start and first query, briefly drain
    // startup, allowing its creation-time job to terminate the already-associated process.
    for attempt in 0..14 {
        let (rc, guid) = inspect(&name, 0);
        if rc == ABSENT && (acquired || attempt >= 10) {
            return Ok(());
        }
        if rc == 0 {
            if guid == [0; 16] || instance.is_some_and(|x| x != guid) {
                return Err(bad());
            }
            instance = Some(guid);
            acquired = true;
            if !matches!(inspect(&name, 1).0, 0 | ABSENT) {
                return Err(bad());
            }
        } else if rc != ABSENT {
            return Err(bad());
        }
        std::thread::sleep(Duration::from_millis(100));
    }
    Err(bad())
}
