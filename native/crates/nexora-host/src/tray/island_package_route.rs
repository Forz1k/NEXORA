//! Optional authenticated WPF launch of the actual manifest-pinned *Island*
//! host. Old --island-session is unchanged and never installs a clipboard
//! factory. This handshake authenticates package availability, not opt-in.
use super::{
    DispatchMessageW, GetMessageW, Msg, Raw, TranslateMessage,
    clipboard_session::{self, ClipboardFactory},
    clipboard_worker,
    island::Island,
    package::{self, StudioPackage},
};
use std::io::{self, Read, Write};
use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use std::ptr::null_mut;
#[path = "gaming_link.rs"]
mod gaming_link;
const FRAME: usize = 48;
#[link(name = "kernel32")]
unsafe extern "system" {
    fn OpenProcess(access: u32, inherit: i32, pid: u32) -> Raw;
    fn GetCurrentProcess() -> Raw;
    fn WaitForSingleObject(h: Raw, ms: u32) -> u32;
}
fn invalid() -> io::Error {
    io::ErrorKind::InvalidData.into()
}
fn hello(op: u8, owner: u32, parent: u64, child: u64, nonce: [u8; 16]) -> [u8; FRAME] {
    let mut b = [0; FRAME];
    b[..4].copy_from_slice(b"NXIS");
    b[4] = 1;
    b[5] = op;
    b[8..12].copy_from_slice(&owner.to_le_bytes());
    b[16..24].copy_from_slice(&parent.to_le_bytes());
    b[24..32].copy_from_slice(&child.to_le_bytes());
    b[32..].copy_from_slice(&nonce);
    b
}
pub(super) fn run(owner: u32, identity: &str) -> u8 {
    run_mode(owner, identity, false)
}
pub(super) fn run_gaming(owner: u32, identity: &str) -> u8 {
    run_mode(owner, identity, true)
}
fn run_mode(owner: u32, identity: &str, gaming: bool) -> u8 {
    prepare(owner, identity, gaming).map_or(2, |(factory, ack)| {
        clipboard_session::with_authenticated_island(factory, || {
            let Some(island) = Island::open(true) else {
                return 2;
            };
            // One owned Island (existing mutex). Acknowledge only after its
            // real window is created and the verified factory is installed.
            if io::stdout()
                .write_all(&ack)
                .and_then(|_| io::stdout().flush())
                .is_err()
            {
                return 2;
            }
            if gaming {
                return gaming_link::run(&island);
            }
            let mut msg: Msg = unsafe { std::mem::zeroed() };
            loop {
                let result = unsafe { GetMessageW(&mut msg, null_mut(), 0, 0) };
                if result <= 0 {
                    return if result == 0 { 0 } else { 2 };
                }
                unsafe {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
            }
        })
    })
}
fn prepare(
    owner: u32,
    identity: &str,
    gaming: bool,
) -> io::Result<(ClipboardFactory, [u8; FRAME])> {
    if owner == 0 || owner != package::parent_pid()? || !clipboard_worker::pipe_origin(owner) {
        return Err(invalid());
    }
    let raw = unsafe { OpenProcess(0x0010_1000, 0, owner) };
    if raw.is_null() || raw.addr() == usize::MAX {
        return Err(invalid());
    }
    let parent = unsafe { OwnedHandle::from_raw_handle(raw) };
    let ph = parent.as_raw_handle();
    if unsafe { WaitForSingleObject(ph, 0) } != 258 {
        return Err(invalid());
    }
    let generation = clipboard_worker::generation(ph)?;
    let current = clipboard_worker::generation(unsafe { GetCurrentProcess() })?;
    let package = StudioPackage::from_island_parent(owner, identity)?;
    let mut b = [0; FRAME];
    io::stdin().read_exact(&mut b)?;
    let nonce: [u8; 16] = b[32..].try_into().unwrap();
    if nonce == [0; 16]
        || b != hello(
            if gaming { 2 } else { 1 },
            owner,
            generation,
            current,
            nonce,
        )
    {
        return Err(invalid());
    }
    // Original WPF identity and exact Island leaf validated, manifest/file pins
    // retained by cloned factory for the native Island's entire lifetime.
    if unsafe { WaitForSingleObject(ph, 0) } != 258 || !clipboard_worker::pipe_origin(owner) {
        return Err(invalid());
    }
    let factory = ClipboardFactory::authenticated(&package)?;
    Ok((
        factory,
        hello(
            if gaming { 0x82 } else { 0x81 },
            owner,
            generation,
            current,
            nonce,
        ),
    ))
}
