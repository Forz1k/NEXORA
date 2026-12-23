use crate::{INVALID, OK, UNAVAILABLE, UNSUPPORTED, boundary, disjoint, region};
use nexora_cleanup::{
    PREVIEW_PLAN_BATCH, PlanRule, ScanCursor, ScanCursorOptions, ScanError, ScanState,
};
use std::collections::BTreeMap;
use std::path::Path;
use std::slice;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, LazyLock, Mutex};
use std::time::{Duration, Instant};

const BUSY: i32 = 5;
const MAX_OPEN: usize = 8;
const LIFETIME: Duration = Duration::from_secs(120);

struct Session {
    scanner: Mutex<Option<ScanCursor>>,
    cancel: AtomicBool,
    opened: Instant,
    last_page_ms: AtomicU64,
    preview_cutoff: Option<(u64, PlanRule, bool)>,
}

impl Session {
    fn expired(&self) -> bool {
        let age = self.opened.elapsed();
        if self.preview_cutoff.is_some_and(|(_, _, paged)| paged) {
            age >= Duration::from_secs(15 * 60)
                || (age.as_millis() as u64)
                    .saturating_sub(self.last_page_ms.load(Ordering::Acquire))
                    >= LIFETIME.as_millis() as u64
        } else {
            age >= LIFETIME
        }
    }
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
            let alive = !session.expired();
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
    // SAFETY: this wrapper forwards its existing pointer contract unchanged.
    unsafe { open_session(path, path_units, max_total_entries, depth, id_out, None) }
}

/// Opens an immediate-child read-only cursor limited to the owned preview-cache rule.
///
/// # Safety
/// Caller provides immutable, live UTF-16 storage and a disjoint, writable u64.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nexora_preview_plan_open_v1(
    path: *const u16,
    path_units: u32,
    max_total_entries: u64,
    cutoff: u64,
    id_out: *mut u64,
) -> i32 {
    if max_total_entries > 4096 || cutoff == 0 || cutoff > i64::MAX as u64 {
        return INVALID;
    }
    // SAFETY: this wrapper forwards its existing pointer contract unchanged.
    unsafe {
        open_session(
            path,
            path_units,
            max_total_entries,
            0,
            id_out,
            Some((cutoff, PlanRule::Video, false)),
        )
    }
}

/// Open a V16 bounded, read-only normalized cursor anchored to its category directory.
/// # Safety
/// Caller provides immutable UTF-16 input and a separate writable u64.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nexora_rule_plan_open_v2(
    path: *const u16,
    path_units: u32,
    max_total_entries: u64,
    cutoff: u64,
    kind: u32,
    id_out: *mut u64,
) -> i32 {
    let rule = match kind {
        0 => PlanRule::Video,
        2 => PlanRule::Msi,
        3 => PlanRule::Dump,
        12 => PlanRule::Msbuild,
        13 => PlanRule::Hotspot,
        8 => PlanRule::ChromiumHttp,
        9 => PlanRule::FirefoxHttp,
        15 => PlanRule::FirefoxThumb,
        16 => PlanRule::NexoraLogArchive,
        _ => return INVALID,
    };
    if cutoff == 0 || cutoff > i64::MAX as u64 {
        return INVALID;
    }
    // SAFETY: identical input and disjoint output contract as open_session.
    unsafe {
        open_session(
            path,
            path_units,
            max_total_entries,
            0,
            id_out,
            Some((cutoff, rule, true)),
        )
    }
}

fn firefox_thumbnails_root(root: &Path) -> bool {
    let mut ancestors = root.ancestors().skip(1);
    let Some(profile) = ancestors
        .next()
        .and_then(Path::file_name)
        .and_then(|n| n.to_str())
    else {
        return false;
    };
    let Some((id, suffix)) = profile.split_once('.') else {
        return false;
    };
    id.len() == 8
        && id
            .bytes()
            .all(|b| b.is_ascii_lowercase() || b.is_ascii_digit())
        && (1..=60).contains(&suffix.len())
        && suffix
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'_' | b'-'))
        && ["Profiles", "Firefox", "Mozilla"]
            .into_iter()
            .all(|expected| {
                ancestors
                    .next()
                    .and_then(Path::file_name)
                    .and_then(|n| n.to_str())
                    .is_some_and(|n| n.eq_ignore_ascii_case(expected))
            })
}

fn browser_http_root(root: &Path, rule: PlanRule) -> bool {
    let Some(parent) = root.parent() else {
        return false;
    };
    if rule == PlanRule::FirefoxHttp {
        return parent
            .file_name()
            .and_then(|v| v.to_str())
            .is_some_and(|s| s.eq_ignore_ascii_case("cache2"))
            && firefox_thumbnails_root(parent);
    }
    let mut names = parent.ancestors().filter_map(|p| p.file_name()?.to_str());
    if !names
        .next()
        .is_some_and(|v| v.eq_ignore_ascii_case("Cache"))
    {
        return false;
    }
    let Some(profile) = names.next() else {
        return false;
    };
    let allowed = profile == "Default"
        || profile.strip_prefix("Profile ").is_some_and(|v| {
            (1..=5).contains(&v.len())
                && !v.starts_with('0')
                && v.bytes().all(|b| b.is_ascii_digit())
        });
    if !allowed
        || !names
            .next()
            .is_some_and(|v| v.eq_ignore_ascii_case("User Data"))
    {
        return false;
    }
    matches!(
        (names.next(), names.next()),
        (Some("Chrome"), Some("Google")) | (Some("Edge"), Some("Microsoft"))
    )
}

unsafe fn open_session(
    path: *const u16,
    path_units: u32,
    max_total_entries: u64,
    depth: u32,
    id_out: *mut u64,
    preview_cutoff: Option<(u64, PlanRule, bool)>,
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
        let root = Path::new(&text);
        if let Some((_, rule, _)) = preview_cutoff
            && !root
                .file_name()
                .and_then(|leaf| leaf.to_str())
                .is_some_and(|leaf| leaf.eq_ignore_ascii_case(rule.folder()))
        {
            return INVALID;
        }
        // The MSBuild experiment supports only the canonical Temp/MSBuildTemp suffix.
        if preview_cutoff.is_some_and(|(_, rule, _)| rule == PlanRule::Msbuild)
            && !root
                .parent()
                .and_then(Path::file_name)
                .and_then(|n| n.to_str())
                .is_some_and(|n| n.eq_ignore_ascii_case("Temp"))
        {
            return INVALID;
        }
        if preview_cutoff.is_some_and(|(_, rule, _)| rule == PlanRule::FirefoxThumb)
            && (max_total_entries > 8192 || !firefox_thumbnails_root(root))
        {
            return INVALID;
        }
        if preview_cutoff.is_some_and(|(_, rule, _)| rule == PlanRule::NexoraLogArchive)
            && max_total_entries > 4096
        {
            return INVALID;
        }
        if let Some((_, rule @ (PlanRule::ChromiumHttp | PlanRule::FirefoxHttp), _)) =
            preview_cutoff
            && (max_total_entries > 8192 || !browser_http_root(root, rule))
        {
            return INVALID;
        }
        let _slot = match OpeningSlot::reserve() {
            Ok(slot) => slot,
            Err(status) => return status,
        };
        // Do not block cancellation on an unrelated directory open.
        let scanner = match ScanCursor::open(
            root,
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
                last_page_ms: AtomicU64::new(0),
                preview_cutoff,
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
        if session.preview_cutoff.is_some() {
            return INVALID;
        }
        let Ok(mut scanner) = session.scanner.try_lock() else {
            return BUSY;
        };
        let Some(open) = scanner.as_mut() else {
            return INVALID;
        };
        if session.expired() {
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

#[repr(C)]
pub struct PreviewPlanRowV1 {
    pub file_id: u64,
    pub logical_bytes: u64,
    pub modified_100ns: u64,
    pub volume: u32,
    pub reserved: u32,
    pub name: [u8; 112],
}

#[repr(C)]
pub struct PreviewPlanProgressV1 {
    pub summary: ScanProgressV2,
    pub rows_written: u32,
    pub reserved: u32,
}

/// Read one plan-audit batch; no output data can authorize deletion.
///
/// # Safety
/// Outputs are live, exclusive, writable, and disjoint. The rows region is
/// writable for capacity rows; only rows_written rows are initialized.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nexora_preview_plan_next_v1(
    id: u64,
    max_entries: u32,
    rows: *mut PreviewPlanRowV1,
    capacity: u32,
    output: *mut PreviewPlanProgressV1,
    output_size: u32,
) -> i32 {
    boundary(|| {
        if !(1..=PREVIEW_PLAN_BATCH).contains(&max_entries)
            || capacity < max_entries
            || capacity > PREVIEW_PLAN_BATCH
            || output_size as usize != size_of::<PreviewPlanProgressV1>()
        {
            return INVALID;
        }
        let (Some(a), Some(b)) = (region(rows, capacity as usize), region(output, 1)) else {
            return INVALID;
        };
        if !disjoint(a, b) {
            return INVALID;
        }
        let session = match lookup(id) {
            Ok(session) => session,
            Err(status) => return status,
        };
        let Some((cutoff, rule, _)) = session.preview_cutoff else {
            return INVALID;
        };
        let Ok(mut scanner) = session.scanner.try_lock() else {
            return BUSY;
        };
        let Some(open) = scanner.as_mut() else {
            return INVALID;
        };
        if session.expired() {
            session.cancel.store(true, Ordering::Relaxed);
        }
        let (batch, plan) =
            match open.next_rule_plan_batch(max_entries, cutoff, rule, &session.cancel) {
                Ok(value) => value,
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
        session.last_page_ms.store(
            session.opened.elapsed().as_millis() as u64,
            Ordering::Release,
        );
        if plan.len() > capacity as usize {
            return UNAVAILABLE;
        }
        let count = plan.len() as u32;
        for (i, entry) in plan.into_iter().enumerate() {
            let mut name = [0; 112];
            name[..entry.name.len()].copy_from_slice(&entry.name);
            // SAFETY: i is below the number of writable row slots; row and
            // output regions were checked to be disjoint.
            unsafe {
                rows.add(i).write(PreviewPlanRowV1 {
                    file_id: entry.meta.file_id,
                    logical_bytes: entry.meta.logical_bytes,
                    modified_100ns: entry.meta.modified_100ns,
                    volume: entry.meta.volume,
                    reserved: 0,
                    name,
                })
            };
        }
        let stats = batch.stats;
        // SAFETY: output is the separate caller-owned writable result.
        unsafe {
            output.write(PreviewPlanProgressV1 {
                summary: ScanProgressV2 {
                    size: size_of::<ScanProgressV2>() as u32,
                    state,
                    visited: stats.visited,
                    eligible_files: stats.eligible_files,
                    logical_bytes: stats.logical_bytes,
                    skipped_by_policy: stats.skipped_by_policy,
                    inaccessible: stats.inaccessible,
                    directories_visited: stats.directories_visited,
                    enumeration_errors: stats.enumeration_errors,
                },
                rows_written: count,
                reserved: 0,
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
    fn firefox_scope_requires_canonical_product_and_profile_suffix() {
        for (root, wanted) in [
            (
                "test/Mozilla/Firefox/Profiles/abcd1234.default-release/thumbnails",
                true,
            ),
            (
                "test/Mozilla/Chromium/Profiles/abcd1234.default-release/thumbnails",
                false,
            ),
            ("test/Profiles/abcd1234.default-release/thumbnails", false),
            (
                "test/Mozilla/Firefox/Profiles/ABcd1234.default-release/thumbnails",
                false,
            ),
            (
                "test/Mozilla/Firefox/Profiles/abcd1234.default.release/thumbnails",
                false,
            ),
        ] {
            assert_eq!(firefox_thumbnails_root(Path::new(root)), wanted, "{root}");
        }
        let leaf: Vec<u16> = "test/Mozilla/Firefox/Profiles/abcd1234.default/thumbnails"
            .encode_utf16()
            .collect();
        let mut output = 431u64;
        // SAFETY: both owned buffers are disjoint, initialized and live for the call.
        let result = unsafe {
            nexora_rule_plan_open_v2(leaf.as_ptr(), leaf.len() as u32, 8193, 1, 15, &mut output)
        };
        assert_eq!((result, output), (INVALID, 431));
    }

    #[test]
    fn cursor_summary_layout_matches_managed_and_header() {
        assert_eq!(size_of::<ScanProgressV2>(), 64);
        assert_eq!(offset_of!(ScanProgressV2, visited), 8);
        assert_eq!(offset_of!(ScanProgressV2, directories_visited), 48);
        assert_eq!(size_of::<PreviewPlanRowV1>(), 144);
        assert_eq!(offset_of!(PreviewPlanRowV1, name), 32);
        assert_eq!(size_of::<PreviewPlanProgressV1>(), 72);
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
