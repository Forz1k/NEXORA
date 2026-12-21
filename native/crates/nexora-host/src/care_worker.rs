//! Single-use read-only scanner over inherited stdio. No listener or general path command.
use nexora_cleanup::{PlanRule, PreviewRow, ScanBatch, ScanCursor, ScanCursorOptions, ScanState};
use std::io::{self, Read, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

const LIMIT: u64 = 100_000;
const PAGE: u32 = 64;
const FILETIME_EPOCH: u64 = 116_444_736_000_000_000;
const MAGIC: &[u8; 4] = b"NC20";
static CANCELLED: AtomicBool = AtomicBool::new(false);

// IDs are independent of the FFI ABI and only these fixed leaves can be scanned.
fn location(id: u8, home: &Path) -> Option<(PlanRule, PathBuf, u64)> {
    let (rule, parts, days): (_, &[_], _) = match id {
        1 => (PlanRule::Video, &["NEXORA", "mp4-preview-cache"], 7),
        2 => (PlanRule::Msi, &["Temp"], 30),
        3 => (PlanRule::Dump, &["CrashDumps"], 30),
        4 => (PlanRule::Hotspot, &["Temp"], 30),
        5 => (PlanRule::Msbuild, &["Temp", "MSBuildTemp"], 30),
        6 => (PlanRule::NexoraLogArchive, &["NEXORA"], 30),
        7 => (PlanRule::NexoraImportStaging, &["NEXORA", "wallpapers"], 14),
        _ => return None,
    };
    Some((
        rule,
        parts
            .iter()
            .fold(home.to_owned(), |path, part| path.join(part)),
        days,
    ))
}

#[cfg(windows)]
fn user_local() -> io::Result<PathBuf> {
    use std::ffi::c_void;
    #[repr(C)]
    struct Guid(u32, u16, u16, [u8; 8]);
    const LOCAL_APP_DATA: Guid = Guid(
        0xf1b32785,
        0x6fba,
        0x4fcf,
        [0x9d, 0x55, 0x7b, 0x8e, 0x7f, 0x15, 0x70, 0x91],
    );
    #[link(name = "shell32")]
    unsafe extern "system" {
        fn SHGetKnownFolderPath(
            folder: *const Guid,
            flags: u32,
            token: *mut c_void,
            output: *mut *mut u16,
        ) -> i32;
    }
    #[link(name = "ole32")]
    unsafe extern "system" {
        fn CoInitializeEx(reserved: *mut c_void, mode: u32) -> i32;
        fn CoUninitialize();
        fn CoTaskMemFree(value: *mut c_void);
    }
    struct Apartment;
    impl Drop for Apartment {
        fn drop(&mut self) {
            // SAFETY: this guard exists only after a successful initialization on this thread.
            unsafe { CoUninitialize() };
        }
    }
    // SAFETY: the one-shot scanner owns its main thread; null reserved value and COINIT_APARTMENTTHREADED.
    if unsafe { CoInitializeEx(std::ptr::null_mut(), 2) } < 0 {
        return Err(io::Error::other("known folder COM unavailable"));
    }
    let _apartment = Apartment;
    let mut name = std::ptr::null_mut();
    // SAFETY: valid constant GUID, current user (null token), bounded local output slot.
    let result =
        unsafe { SHGetKnownFolderPath(&LOCAL_APP_DATA, 0, std::ptr::null_mut(), &mut name) };
    if name.is_null() {
        return Err(io::Error::other("known folder unavailable"));
    }
    let path = (|| {
        if result < 0 {
            return Err(io::Error::other("known folder unavailable"));
        }
        for len in 0..32_767 {
            // SAFETY: successful documented result owns a NUL-terminated buffer. Read only until
            // that terminator, at most the OS path budget; the buffer is freed below.
            if unsafe { *name.add(len) } == 0 {
                use std::os::windows::ffi::OsStringExt;
                // SAFETY: preceding loop verified these len elements in the live buffer.
                let wide = unsafe { std::slice::from_raw_parts(name, len) };
                return Ok(PathBuf::from(std::ffi::OsString::from_wide(wide)));
            }
        }
        Err(io::Error::other("known folder length"))
    })();
    // SAFETY: the documented CoTaskMem buffer returned by the one API call, released once.
    unsafe { CoTaskMemFree(name.cast()) };
    path
}

#[cfg(not(windows))]
fn user_local() -> io::Result<PathBuf> {
    Err(io::Error::new(
        io::ErrorKind::Unsupported,
        "fixed local NTFS required",
    ))
}

// Hosted fixture root derives from current runner TEMP plus a fixed generated identifier.
// No owner-profile path argument, no transport listener, no destructive support.
fn home(fixture: Option<&str>) -> io::Result<PathBuf> {
    if let Some(ticket) = fixture {
        if cfg!(windows)
            && std::env::var("GITHUB_ACTIONS").as_deref() == Ok("true")
            && std::env::var("RUNNER_ENVIRONMENT").as_deref() == Ok("github-hosted")
            && std::env::var("RUNNER_OS").as_deref() == Ok("Windows")
            && ticket.len() == 32
            && ticket
                .bytes()
                .all(|b| b.is_ascii_digit() || matches!(b, b'a'..=b'f'))
        {
            let _ = user_local()?; // Exercise the same known-folder API without scanning it.
            return Ok(std::env::temp_dir().join(format!("NEXORA-care-v20-{ticket}")));
        }
        return Err(io::Error::other("hosted fixture unavailable"));
    }
    user_local()
}

fn frame(
    out: &mut impl Write,
    id: u8,
    status: u8,
    sequence: u32,
    batch: ScanBatch,
    rows: &[PreviewRow],
) -> io::Result<()> {
    out.write_all(MAGIC)?;
    out.write_all(&[1, id, status, rows.len() as u8])?;
    out.write_all(&sequence.to_le_bytes())?;
    for n in [
        batch.stats.visited,
        batch.stats.inaccessible,
        batch.stats.enumeration_errors,
    ] {
        out.write_all(&n.to_le_bytes())?;
    }
    for row in rows {
        out.write_all(&row.meta.volume.to_le_bytes())?;
        for n in [
            row.meta.file_id,
            row.meta.modified_100ns,
            row.meta.logical_bytes,
        ] {
            out.write_all(&n.to_le_bytes())?;
        }
        out.write_all(&row.name)?;
    }
    out.flush()
}

fn produce(out: &mut impl Write, id: u8, home: &Path, cancel: &AtomicBool) -> io::Result<()> {
    let Some((rule, path, days)) = location(id, home) else {
        return Err(io::Error::other("unsupported scanner rule"));
    };
    let now = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_err(io::Error::other)?;
    let cutoff = u64::try_from(now.as_nanos() / 100).map_err(io::Error::other)? + FILETIME_EPOCH
        - days * 86400 * 10_000_000;
    let empty = ScanBatch {
        stats: Default::default(),
        state: ScanState::Complete,
    };
    let mut cursor = match ScanCursor::open(
        &path,
        ScanCursorOptions {
            max_entries: LIMIT,
            max_depth: 0,
        },
    ) {
        Ok(c) => c,
        Err(_) => {
            // Absence is explicitly not a successful empty total: an unavailable root or
            // failing path resolution cannot be told apart without more authority.
            return frame(out, id, 4, 1, empty, &[]);
        }
    };
    for sequence in 1..=LIMIT.div_ceil(u64::from(PAGE)) as u32 + 1 {
        let (batch, rows) = cursor
            .next_rule_plan_batch(PAGE, cutoff, rule, cancel)
            .map_err(|_| io::Error::other("incomplete scanner rule"))?;
        let status = match batch.state {
            ScanState::More => 0,
            ScanState::Complete => {
                if batch.stats.inaccessible + batch.stats.enumeration_errors == 0 {
                    1
                } else {
                    2
                }
            }
            ScanState::LimitReached => 2,
            ScanState::Cancelled => 3,
        };
        frame(out, id, status, sequence, batch, &rows)?;
        if status != 0 {
            return Ok(());
        }
    }
    Err(io::Error::other("frame budget"))
}

pub(crate) fn run(fixture: Option<&str>) -> u8 {
    // Limit both a stuck input read and a blocked stdout/Win32 call if the parent dies.
    std::thread::spawn(|| {
        std::thread::sleep(Duration::from_secs(190));
        std::process::exit(2);
    });
    let mut input = io::stdin().lock();
    let mut request = [0; 8];
    if input.read_exact(&mut request).is_err()
        || request[..4] != *MAGIC
        || request[4] != 1
        || !matches!(request[5], 1..=7)
        || request[6..] != [0; 2]
    {
        return 2;
    }
    drop(input);
    std::thread::spawn(|| {
        // Exactly one request. A byte (cancel) or EOF (caller has gone) stops observation.
        let _ = io::stdin().lock().read(&mut [0]);
        CANCELLED.store(true, Ordering::Release);
    });
    let Ok(home) = home(fixture) else {
        return 2;
    };
    let mut output = io::BufWriter::with_capacity(16 * 1024, io::stdout().lock());
    if produce(&mut output, request[5], &home, &CANCELLED).is_ok() {
        0
    } else {
        2
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn production_selector_always_derives_an_exact_child() {
        let home = Path::new("base");
        assert!(location(0, home).is_none());
        assert!(location(8, home).is_none());
        assert_eq!(
            location(5, home).unwrap().1,
            home.join("Temp").join("MSBuildTemp")
        );
        assert_eq!(
            location(7, home).unwrap().1,
            home.join("NEXORA").join("wallpapers")
        );
        assert!(super::home(Some("../outside")).is_err());
    }
    #[test]
    fn binary_frame_carries_bounded_fact_and_explicit_status() {
        let mut bytes = Vec::new();
        let batch = ScanBatch {
            stats: nexora_cleanup::ScanProgress {
                visited: 1,
                ..Default::default()
            },
            state: ScanState::Complete,
        };
        let row = PreviewRow {
            name: [b'a'; 109],
            meta: nexora_cleanup::PreviewMeta {
                volume: 3,
                file_id: 12,
                modified_100ns: 33,
                logical_bytes: 100,
            },
        };
        frame(&mut bytes, 1, 1, 2, batch, &[row]).unwrap();
        assert_eq!(bytes.len(), 36 + 137);
        assert_eq!(&bytes[..12], b"NC20\x01\x01\x01\x01\x02\0\0\0");
        assert_eq!(&bytes[36..40], &[3, 0, 0, 0]);
        assert_eq!(&bytes[40..48], &12u64.to_le_bytes());
        assert_eq!(&bytes[64..], &[b'a'; 109]);
    }
}
