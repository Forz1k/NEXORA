use crate::{INVALID, OK, UNAVAILABLE, UNSUPPORTED, boundary, disjoint, region};
use nexora_cleanup::{ScanCursor, ScanCursorOptions, ScanError, ScanState};
use std::collections::BTreeMap;
use std::path::Path;
use std::slice;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, LazyLock, Mutex};
use std::time::{Duration, Instant};

const BUSY: i32 = 5;
const MAX_OPEN: usize = 8;
const LIFETIME: Duration = Duration::from_secs(120);

struct Session {
    scanner: Mutex<Option<ScanCursor>>,
    cancel: AtomicBool,
    opened: Instant,
}

#[derive(Default)]
struct Registry {
    last_id: u64,
    opening: usize,
    sessions: BTreeMap<u64, Arc<Session>>,
}

static SESSIONS: LazyLock<Mutex<Registry>> = LazyLock::new(|| Mutex::new(Registry::default()));

struct OpeningSlot;

impl OpeningSlot {
    fn reserve() -> Result<Self, i32> {
        let mut registry = SESSIONS.lock().map_err(|_| UNAVAILABLE)?;
        registry.sessions.retain(|_, session| {
            let alive = session.opened.elapsed() < LIFETIME;
            if !alive {
                session.cancel.store(true, Ordering::Relaxed);
            }
            alive
        });
        if registry.sessions.len() + registry.opening >= MAX_OPEN {
            return Err(BUSY);
        }
        registry.opening += 1;
        Ok(Self)
    }
}

impl Drop for OpeningSlot {
    fn drop(&mut self) {
        if let Ok(mut registry) = SESSIONS.lock() {
            registry.opening -= 1;
        }
    }
}

#[repr(C)]
pub struct ScanProgressV2 {
    pub size: u32,
    pub state: u32,
    pub visited: u64,
    pub eligible_files: u64,
    pub logical_bytes: u64,
    pub skipped_by_policy: u64,
    pub inaccessible: u64,
    pub directories_visited: u64,
    pub enumeration_errors: u64,
}

fn error(e: ScanError) -> i32 {
    match e {
        ScanError::Unsupported => UNSUPPORTED,
        ScanError::InvalidOptions | ScanError::InvalidPath => INVALID,
        ScanError::Inaccessible => UNAVAILABLE,
    }
}

fn lookup(id: u64) -> Result<Arc<Session>, i32> {
    let registry = SESSIONS.lock().map_err(|_| UNAVAILABLE)?;
    registry.sessions.get(&id).cloned().ok_or(INVALID)
}

/// Opens an opaque recursive read-only scanner. No object names are exported.
///
/// # Safety
/// Caller provides immutable, live UTF-16 storage and a disjoint, writable u64.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nexora_scan_open_v2(
    path: *const u16,
    path_units: u32,
    max_total_entries: u64,
    depth: u32,
    id_out: *mut u64,
) -> i32 {
    boundary(|| {
        let n = path_units as usize;
        if n > 32_767 || !(1..=1_000_000).contains(&max_total_entries) || depth > 32 {
            return INVALID;
        }
        let (Some(a), Some(b)) = (region(path, n), region(id_out, 1)) else {
            return INVALID;
        };
        if !disjoint(a, b) {
            return INVALID;
        }
        // SAFETY: lifetime, initialization and allocation bounds are caller obligations.
        let units = unsafe { slice::from_raw_parts(path, n) };
        if units.contains(&0) {
            return INVALID;
        }
        let Ok(text) = String::from_utf16(units) else {
            return INVALID;
        };
        let _slot = match OpeningSlot::reserve() {
            Ok(slot) => slot,
            Err(status) => return status,
        };
        // Do not block cancellation on an unrelated directory open.
        let scanner = match ScanCursor::open(
            Path::new(&text),
            ScanCursorOptions {
                max_entries: max_total_entries,
                max_depth: depth,
            },
        ) {
            Ok(scanner) => scanner,
            Err(e) => return error(e),
        };
        let Ok(mut registry) = SESSIONS.lock() else {
            return UNAVAILABLE;
        };
        let Some(id) = registry.last_id.checked_add(1) else {
            return UNAVAILABLE;
        };
        registry.last_id = id;
        registry.sessions.insert(
            id,
            Arc::new(Session {
                scanner: Mutex::new(Some(scanner)),
                cancel: AtomicBool::new(false),
                opened: Instant::now(),
            }),
        );
        // SAFETY: exclusive live output is caller-owned and disjoint from the path.
        unsafe { id_out.write(id) };
        OK
    })
}

/// Reads one bounded batch and returns cumulative counters. Never returns capabilities
/// for later filesystem mutation.
///
/// # Safety
/// Caller provides live, exclusive, writable storage for ScanProgressV2.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nexora_scan_next_v2(
    id: u64,
    max_entries: u32,
    output: *mut ScanProgressV2,
    output_size: u32,
) -> i32 {
    boundary(|| {
        if !(1..=4096).contains(&max_entries)
            || output_size as usize != size_of::<ScanProgressV2>()
            || region(output, 1).is_none()
        {
            return INVALID;
        }
        let session = match lookup(id) {
            Ok(session) => session,
            Err(status) => return status,
        };
        let Ok(mut scanner) = session.scanner.try_lock() else {
            return BUSY;
        };
        let Some(open) = scanner.as_mut() else {
            return INVALID;
        };
        if session.opened.elapsed() >= LIFETIME {
            session.cancel.store(true, Ordering::Relaxed);
        }
        let batch = match open.next_batch(max_entries, &session.cancel) {
            Ok(batch) => batch,
            Err(e) => {
                *scanner = None;
                return error(e);
            }
        };
        let state = match batch.state {
            ScanState::More => 0,
            ScanState::Complete => 1,
            ScanState::LimitReached => 2,
            ScanState::Cancelled => 3,
        };
        if state != 0 {
            *scanner = None;
        }
        let stats = batch.stats;
        // SAFETY: exclusive live output storage is provided by contract.
        unsafe {
            output.write(ScanProgressV2 {
                size: size_of::<ScanProgressV2>() as u32,
                state,
                visited: stats.visited,
                eligible_files: stats.eligible_files,
                logical_bytes: stats.logical_bytes,
                skipped_by_policy: stats.skipped_by_policy,
                inaccessible: stats.inaccessible,
                directories_visited: stats.directories_visited,
                enumeration_errors: stats.enumeration_errors,
            })
        };
        OK
    })
}

#[unsafe(no_mangle)]
pub extern "C" fn nexora_scan_cancel_v2(id: u64) -> i32 {
    boundary(|| match lookup(id) {
        Ok(session) => {
            session.cancel.store(true, Ordering::Relaxed);
            OK
        }
        Err(status) => status,
    })
}

#[unsafe(no_mangle)]
pub extern "C" fn nexora_scan_close_v2(id: u64) -> i32 {
    boundary(|| {
        let Ok(mut registry) = SESSIONS.lock() else {
            return UNAVAILABLE;
        };
        // Idempotent for a previously closed id; never dereference a caller-provided value.
        if let Some(session) = registry.sessions.remove(&id) {
            session.cancel.store(true, Ordering::Relaxed);
        }
        OK
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::mem::offset_of;

    #[test]
    fn cursor_summary_layout_matches_managed_and_header() {
        assert_eq!(size_of::<ScanProgressV2>(), 64);
        assert_eq!(offset_of!(ScanProgressV2, visited), 8);
        assert_eq!(offset_of!(ScanProgressV2, directories_visited), 48);
    }

    #[test]
    fn unknown_and_closed_ids_are_not_dereferenced() {
        assert_eq!(nexora_scan_cancel_v2(u64::MAX), INVALID);
        assert_eq!(nexora_scan_close_v2(u64::MAX), OK);
        let mut output = std::mem::MaybeUninit::uninit();
        // SAFETY: output identifies live exclusive storage of the declared size.
        assert_eq!(
            unsafe { nexora_scan_next_v2(u64::MAX, 1, output.as_mut_ptr(), 64) },
            INVALID
        );
    }
}
