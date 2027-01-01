use crate::{ScanError, ScanOptions, ScanSummary};
use std::ffi::{OsString, c_void};
use std::fs;
use std::os::windows::ffi::{OsStrExt, OsStringExt};
use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use std::path::Path;
use std::ptr;

mod cursor;
#[cfg(any(test, feature = "owned-lab"))]
mod fixture_executor;
pub(crate) mod http_cache;
pub(super) use cursor::Cursor;
#[cfg(feature = "owned-lab")]
pub use fixture_executor::run_owned_diagnostics;

const MAX_DOS_UNITS: usize = 4096;
const MAX_COMPONENTS: usize = 64;
const EXTENDED_DOS: [u16; 4] = [92, 92, 63, 92];
const FIXED_DRIVE: u32 = 3;
const FILE_READ_ATTRIBUTES: u32 = 0x80;
const FILE_SHARE_READ: u32 = 1;
const OPEN_EXISTING: u32 = 3;
const BACKUP_SEMANTICS: u32 = 0x0200_0000;
const OPEN_REPARSE_POINT: u32 = 0x0020_0000;
const DIRECTORY: u32 = 0x10;
const ARCHIVE: u32 = 0x20;
const NORMAL: u32 = 0x80;
const REPARSE_OR_OFFLINE: u32 = 0x400 | 0x1000 | 0x40000 | 0x400000;
type RawHandle = *mut c_void;

#[repr(C)]
#[derive(Default)]
struct FileInfo {
    attributes: u32,
    times: [u32; 6],
    volume: u32,
    size_high: u32,
    size_low: u32,
    links: u32,
    index: [u32; 2],
}

const _: () = assert!(std::mem::size_of::<FileInfo>() == 52);

#[link(name = "kernel32")]
unsafe extern "system" {
    fn CreateFileW(
        path: *const u16,
        access: u32,
        share: u32,
        security: *mut c_void,
        disposition: u32,
        flags: u32,
        template: RawHandle,
    ) -> RawHandle;
    fn GetFileInformationByHandle(handle: RawHandle, info: *mut FileInfo) -> i32;
    fn GetFinalPathNameByHandleW(handle: RawHandle, path: *mut u16, max: u32, flags: u32) -> u32;
    fn CompareStringOrdinal(
        first: *const u16,
        first_len: i32,
        second: *const u16,
        second_len: i32,
        ignore_case: i32,
    ) -> i32;
    fn GetDriveTypeW(root: *const u16) -> u32;
    fn GetVolumeInformationByHandleW(
        handle: RawHandle,
        volume_name: *mut u16,
        volume_name_len: u32,
        serial: *mut u32,
        max_component: *mut u32,
        flags: *mut u32,
        fs_name: *mut u16,
        fs_name_len: u32,
    ) -> i32;
}

struct Handle(OwnedHandle);

impl Handle {
    fn open_read_attributes(path: &[u16]) -> Result<Self, ScanError> {
        Self::open(path, FILE_READ_ATTRIBUTES)
    }

    fn open(path: &[u16], access: u32) -> Result<Self, ScanError> {
        Self::open_shared(path, access, FILE_SHARE_READ)
    }

    fn open_shared(path: &[u16], access: u32, sharing: u32) -> Result<Self, ScanError> {
        debug_assert_eq!(path.last(), Some(&0));
        // SAFETY: path was built as a bounded NUL-terminated absolute DOS string.
        // No create/write/delete permission, no privilege escalation, do not follow
        // a reparse point at this component, and disallow subsequent write/delete handles.
        let result = unsafe {
            CreateFileW(
                path.as_ptr(),
                access,
                sharing,
                ptr::null_mut(),
                OPEN_EXISTING,
                BACKUP_SEMANTICS | OPEN_REPARSE_POINT,
                ptr::null_mut(),
            )
        };
        if result.is_null() || result as isize == -1 {
            Err(ScanError::Inaccessible)
        } else {
            // SAFETY: CreateFileW returned a live, owned, non-null handle exclusively to us.
            Ok(Self(unsafe { OwnedHandle::from_raw_handle(result) }))
        }
    }

    fn info(&self) -> Result<FileInfo, ScanError> {
        let mut info = FileInfo::default();
        // SAFETY: own a live handle and aligned writable ABI-sized struct.
        let ok = unsafe { GetFileInformationByHandle(self.0.as_raw_handle(), &mut info) };
        if ok == 0 {
            Err(ScanError::Inaccessible)
        } else {
            Ok(info)
        }
    }

    fn matches_path(&self, expected: &[u16], buffer: &mut [u16]) -> bool {
        // SAFETY: live handle, bounded writable buffer; normalize name to DOS spelling.
        let n = unsafe {
            GetFinalPathNameByHandleW(
                self.0.as_raw_handle(),
                buffer.as_mut_ptr(),
                buffer.len() as u32,
                0,
            )
        } as usize;
        if n == 0 || n >= buffer.len() || n + 1 != expected.len() {
            return false;
        }
        // SAFETY: each slice has at least n elements, and n is bounded below i32::MAX.
        unsafe {
            CompareStringOrdinal(buffer.as_ptr(), n as i32, expected.as_ptr(), n as i32, 1) == 2
        }
    }

    fn is_ntfs(&self) -> Result<bool, ScanError> {
        let mut name = [0u16; 32];
        // SAFETY: optional outputs may be null; the name pointer is writable for 32 units.
        let ok = unsafe {
            GetVolumeInformationByHandleW(
                self.0.as_raw_handle(),
                ptr::null_mut(),
                0,
                ptr::null_mut(),
                ptr::null_mut(),
                ptr::null_mut(),
                name.as_mut_ptr(),
                name.len() as u32,
            )
        };
        if ok == 0 {
            Err(ScanError::Inaccessible)
        } else {
            Ok(name[..5] == [78, 84, 70, 83, 0])
        }
    }
}

fn dos_case(u: u16) -> u16 {
    if (u16::from(b'a')..=u16::from(b'z')).contains(&u) {
        u - 32
    } else {
        u
    }
}

fn valid_component(s: &[u16]) -> bool {
    if s.is_empty()
        || s.len() > 255
        || s.last().is_some_and(|&u| u == 46 || u == 32)
        || s.iter()
            .any(|&u| matches!(u, 0..=31 | 34 | 42 | 47 | 58 | 60 | 62 | 63 | 92 | 124))
    {
        return false;
    }
    let stem = s.split(|&u| u == 46).next().unwrap_or(&[]);
    let ascii = |b: &[u8]| {
        stem.len() == b.len()
            && stem
                .iter()
                .zip(b)
                .all(|(&x, &y)| dos_case(x) == u16::from(y))
    };
    if ascii(b"CON")
        || ascii(b"PRN")
        || ascii(b"AUX")
        || ascii(b"NUL")
        || ascii(b"CONIN$")
        || ascii(b"CONOUT$")
    {
        return false;
    }
    !(stem.len() == 4
        && (stem[..3].iter().map(|&u| dos_case(u)).eq([67, 79, 77])
            || stem[..3].iter().map(|&u| dos_case(u)).eq([76, 80, 84]))
        && matches!(stem[3], 49..=57 | 178 | 179 | 185))
}

fn canonical_dos(path: &Path) -> Result<Vec<u16>, ScanError> {
    let mut raw = path
        .as_os_str()
        .encode_wide()
        .take(MAX_DOS_UNITS + 1)
        .collect::<Vec<_>>();
    if raw.len() < 4 || raw.len() > MAX_DOS_UNITS || raw[1] != 58 || raw[2] != 92 {
        return Err(ScanError::InvalidPath);
    }
    raw[0] = dos_case(raw[0]);
    if !(65..=90).contains(&raw[0]) {
        return Err(ScanError::InvalidPath);
    }
    for (i, part) in raw[3..].split(|&u| u == 92).enumerate() {
        if i >= MAX_COMPONENTS || !valid_component(part) {
            return Err(ScanError::InvalidPath);
        }
    }
    Ok(raw)
}

fn extended(path: &[u16]) -> Vec<u16> {
    let mut wide = Vec::with_capacity(path.len() + 5);
    wide.extend_from_slice(&EXTENDED_DOS);
    wide.extend_from_slice(path);
    wide.push(0);
    wide
}

pub(super) fn scan(root: &Path, options: ScanOptions) -> Result<ScanSummary, ScanError> {
    let dos = canonical_dos(root)?;
    let drive = [dos[0], 58, 92, 0];
    // SAFETY: drive is a validated, NUL-terminated absolute drive root.
    if unsafe { GetDriveTypeW(drive.as_ptr()) } != FIXED_DRIVE {
        return Err(ScanError::InvalidPath);
    }
    let mut name_buffer = vec![0u16; MAX_DOS_UNITS + 5];
    let mut pinned = Vec::new();
    let mut volume = None;
    // Keep an attributes-only, no-share-write/delete handle on every parent:
    // opening a single leaf with OPEN_REPARSE_POINT would not cover ancestors.
    for end in (3..dos.len()).filter(|&n| dos[n] == 92).chain([dos.len()]) {
        let path = extended(&dos[..end]);
        let handle = Handle::open_read_attributes(&path)?;
        let info = handle.info()?;
        if info.attributes & (DIRECTORY | REPARSE_OR_OFFLINE) != DIRECTORY
            || volume.is_some_and(|v| v != info.volume)
            || !handle.matches_path(&path, &mut name_buffer)
        {
            return Err(ScanError::InvalidPath);
        }
        volume = Some(info.volume);
        pinned.push(handle);
    }
    let last = pinned.last().ok_or(ScanError::InvalidPath)?;
    if !last.is_ntfs()? {
        return Err(ScanError::Unsupported);
    }
    let mut full = extended(&dos);
    let list_path = OsString::from_wide(&full[..full.len() - 1]);
    let mut entries = fs::read_dir(list_path).map_err(|_| ScanError::Inaccessible)?;
    let mut stats = ScanSummary::default();

    while stats.visited < options.max_entries {
        let Some(entry) = entries.next() else {
            return Ok(stats);
        };
        let entry = entry.map_err(|_| ScanError::Inaccessible)?;
        stats.visited += 1;
        let leaf = entry
            .file_name()
            .encode_wide()
            .take(256)
            .collect::<Vec<_>>();
        let mut next = || -> Result<Option<u64>, ScanError> {
            if !valid_component(&leaf) || dos.len() + 1 + leaf.len() > MAX_DOS_UNITS {
                return Ok(None);
            }
            full.truncate(dos.len() + EXTENDED_DOS.len());
            full.push(92);
            full.extend_from_slice(&leaf);
            full.push(0);
            let handle = Handle::open_read_attributes(&full)?;
            let info = handle.info()?;
            if !matches!(info.attributes, ARCHIVE | NORMAL)
                || info.links != 1
                || volume != Some(info.volume)
                || !handle.matches_path(&full, &mut name_buffer)
            {
                return Ok(None);
            }
            Ok(Some(
                u64::from(info.size_high) << 32 | u64::from(info.size_low),
            ))
        };
        // A missing, locked or otherwise uncertain entry contributes no bytes.
        if let Ok(Some(bytes)) = next() {
            stats.eligible_files += 1;
            stats.logical_bytes = stats
                .logical_bytes
                .checked_add(bytes)
                .ok_or(ScanError::Inaccessible)?;
        } else {
            stats.skipped += 1;
        }
    }
    stats.truncated = match entries.next() {
        Some(Ok(_)) => true,
        Some(Err(_)) => return Err(ScanError::Inaccessible),
        None => false,
    };
    Ok(stats)
}

// Called only after explicit owner selection. Retains ancestors with read and no
// write/delete sharing, does not traverse junctions or follow reparse/offline files.
pub fn read_selected_local_lyrics(
    path: &Path,
    cancel: &std::sync::atomic::AtomicBool,
) -> Result<Vec<u8>, ScanError> {
    use std::io::Read;
    use std::sync::atomic::Ordering::Acquire;
    const LIMIT: u64 = 64 * 1024;
    let ext = path
        .extension()
        .and_then(|x| x.to_str())
        .ok_or(ScanError::InvalidPath)?;
    if !(ext.eq_ignore_ascii_case("txt") || ext.eq_ignore_ascii_case("lrc")) {
        return Err(ScanError::InvalidPath);
    }
    let dos = canonical_dos(path)?;
    let drive = [dos[0], 58, 92, 0];
    if cancel.load(Acquire) || unsafe { GetDriveTypeW(drive.as_ptr()) } != FIXED_DRIVE {
        return Err(ScanError::InvalidPath);
    }
    let mut names = vec![0u16; MAX_DOS_UNITS + 5];
    let mut guards = Vec::new();
    let mut volume = None;
    // Include a real drive-root pin, then each directory, before acquiring the leaf.
    for end in std::iter::once(3).chain((3..dos.len()).filter(|&i| dos[i] == 92)) {
        if cancel.load(Acquire) {
            return Err(ScanError::Inaccessible);
        }
        let p = extended(&dos[..end]);
        let h = Handle::open(&p, FILE_READ_ATTRIBUTES | 1)?;
        let i = h.info()?;
        if i.attributes & (DIRECTORY | REPARSE_OR_OFFLINE) != DIRECTORY
            || volume.is_some_and(|v| v != i.volume)
            || !h.matches_path(&p, &mut names)
            || !h.is_ntfs()?
        {
            return Err(ScanError::InvalidPath);
        }
        volume = Some(i.volume);
        guards.push(h);
    }
    if cancel.load(Acquire) {
        return Err(ScanError::Inaccessible);
    }
    let p = extended(&dos);
    let h = Handle::open(&p, 0x8000_0000 | FILE_READ_ATTRIBUTES)?;
    let before = h.info()?;
    let valid = |i: &FileInfo| {
        i.attributes & (DIRECTORY | REPARSE_OR_OFFLINE) == 0
            && i.links == 1
            && i.index != [0, 0]
            && Some(i.volume) == volume
            && i.size_high == 0
            && u64::from(i.size_low) <= LIMIT
    };
    if !valid(&before) || !h.matches_path(&p, &mut names) {
        return Err(ScanError::InvalidPath);
    }
    if cancel.load(Acquire) {
        return Err(ScanError::Inaccessible);
    }
    let mut bytes = Vec::new();
    let mut f = fs::File::from(h.0.try_clone().map_err(|_| ScanError::Inaccessible)?);
    (&mut f)
        .take(LIMIT + 1)
        .read_to_end(&mut bytes)
        .map_err(|_| ScanError::Inaccessible)?;
    let after = h.info()?;
    if cancel.load(Acquire)
        || !valid(&after)
        || after.index != before.index
        || after.times[4..] != before.times[4..]
        || before.size_low != after.size_low
        || bytes.len() != before.size_low as usize
        || !h.matches_path(&p, &mut names)
    {
        return Err(ScanError::InvalidPath);
    }
    Ok(bytes)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::scan_files;
    use std::{
        env,
        time::{SystemTime, UNIX_EPOCH},
    };

    #[test]
    fn rejects_unc_alias_components_and_dot_paths() {
        for s in [
            r"D:",
            r"D:foo",
            r"\\share\x\y",
            r"\\?\C:\foo",
            r"C:\x\..\foo",
            r"C:\x\.\foo",
            r"C:\x\",
            r"C:\x\aux.bin",
            r"C:\x\file:payload",
            "C:/cache",
            r"C:\trailing.\f",
            r"C:\x\\folder",
        ] {
            assert_eq!(
                scan_files(Path::new(s), ScanOptions::default()),
                Err(ScanError::InvalidPath),
                "{s}"
            );
        }
    }

    struct Fixture(std::path::PathBuf);
    impl Drop for Fixture {
        fn drop(&mut self) {
            // Path is unique and was created exclusively by this fixture.
            let _ = fs::remove_dir_all(&self.0);
        }
    }
    impl Fixture {
        fn create() -> Self {
            let now = SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .unwrap()
                .as_nanos();
            let base =
                env::temp_dir().join(format!("NexoraV10Native-{}-{now}", std::process::id()));
            fs::create_dir(&base).unwrap();
            let mut owned = Self(base);
            // Windows workers can put an 8.3 alias in TEMP. Resolve only our own fixture
            // before passing an absolute, plain DOS path to the product entry point.
            let canonical = fs::canonicalize(&owned.0).unwrap();
            let wide = canonical.as_os_str().encode_wide().collect::<Vec<_>>();
            let dos = wide.strip_prefix(&EXTENDED_DOS).unwrap();
            owned.0 = std::path::PathBuf::from(OsString::from_wide(dos));
            owned
        }
    }

    #[test]
    fn real_disposable_windows_directory_is_read_only_bounded_and_nonrecursive() {
        let base = Fixture::create();
        let nested = base
            .0
            .join("x".repeat(130))
            .join(format!("каталог{}", "y".repeat(120)));
        assert!(nested.as_os_str().encode_wide().count() > 260);
        fs::create_dir_all(&nested).unwrap();
        let one = nested.join("record-a");
        let two = nested.join("record-b");
        fs::write(&one, b"abc").unwrap();
        fs::write(&two, b"test").unwrap();
        let child = nested.join("not-recursed");
        fs::create_dir(&child).unwrap();
        fs::write(child.join("ignored"), b"ignored").unwrap();
        let source = base.0.join("hardlink-source");
        fs::write(&source, b"dontcount").unwrap();
        fs::hard_link(&source, nested.join("not-counted-twice")).unwrap();
        let report = scan_files(&nested, ScanOptions::default()).unwrap();
        assert_eq!(
            report,
            ScanSummary {
                visited: 4,
                eligible_files: 2,
                skipped: 2,
                logical_bytes: 7,
                truncated: false
            }
        );
        let limited = scan_files(&nested, ScanOptions { max_entries: 2 }).unwrap();
        assert_eq!(limited.visited, 2);
        assert!(limited.truncated);
        assert_eq!(fs::read(one).unwrap(), b"abc");
        assert_eq!(fs::read(two).unwrap(), b"test");
        assert_eq!(fs::read(source).unwrap(), b"dontcount");
    }

    #[test]
    fn cursor_reports_empty_root_as_complete() {
        use crate::{ScanCursor, ScanCursorOptions, ScanState};
        use std::sync::atomic::AtomicBool;

        let base = Fixture::create();
        let mut scanner = ScanCursor::open(
            &base.0,
            ScanCursorOptions {
                max_entries: 1,
                max_depth: 0,
            },
        )
        .unwrap();
        let report = scanner.next_batch(1, &AtomicBool::new(false)).unwrap();
        assert_eq!(report.state, ScanState::Complete);
        assert_eq!(report.stats.visited, 0);
        assert_eq!(report.stats.enumeration_errors, 0);
        assert_eq!(report.stats.directories_visited, 1);
    }

    #[test]
    fn cursor_batches_are_cumulative_and_exact_caps_distinguish_completion() {
        use crate::{ScanCursor, ScanCursorOptions, ScanState};
        use std::sync::atomic::AtomicBool;

        let base = Fixture::create();
        for (name, data) in [("a", &b"aaa"[..]), ("b", &b"bb"[..]), ("c", &b"c"[..])] {
            fs::write(base.0.join(name), data).unwrap();
        }
        let cancel = AtomicBool::new(false);
        let mut scanner = ScanCursor::open(
            &base.0,
            ScanCursorOptions {
                max_entries: 3,
                max_depth: 0,
            },
        )
        .unwrap();
        assert!(matches!(
            scanner.next_batch(0, &cancel),
            Err(ScanError::InvalidOptions)
        ));
        for visited in 1..=3 {
            let batch = scanner.next_batch(1, &cancel).unwrap();
            assert_eq!(batch.stats.visited, visited);
            assert_eq!(batch.stats.eligible_files, visited);
            assert_eq!(batch.stats.inaccessible, 0);
            assert_eq!(batch.stats.enumeration_errors, 0);
            assert_eq!(
                batch.state,
                if visited == 3 {
                    ScanState::Complete
                } else {
                    ScanState::More
                }
            );
        }
        let report = scanner.next_batch(1, &cancel).unwrap();
        assert_eq!(report.stats.logical_bytes, 6);
        assert_eq!(report, scanner.next_batch(1, &cancel).unwrap());

        let mut limited = ScanCursor::open(
            &base.0,
            ScanCursorOptions {
                max_entries: 2,
                max_depth: 0,
            },
        )
        .unwrap();
        let report = limited.next_batch(2, &cancel).unwrap();
        assert_eq!(report.stats.visited, 2);
        assert_eq!(report.state, ScanState::LimitReached);
        assert!(
            !scan_files(&base.0, ScanOptions { max_entries: 3 })
                .unwrap()
                .truncated
        );
    }

    #[test]
    fn cursor_walks_nested_unicode_paths_and_policy_skip_is_not_inaccessible() {
        use crate::{ScanCursor, ScanCursorOptions, ScanState};
        use std::sync::atomic::AtomicBool;

        let base = Fixture::create();
        let top = base.0.join("д".repeat(155));
        let leaf = top.join("я".repeat(140));
        fs::create_dir_all(&leaf).unwrap();
        fs::write(base.0.join("root-record"), b"abcd").unwrap();
        fs::write(leaf.join("данные"), b"abc").unwrap();
        let original = base.0.join("shared-data");
        fs::write(&original, b"not-included").unwrap();
        fs::hard_link(&original, leaf.join("hardlink")).unwrap();

        let cancel = AtomicBool::new(false);
        let mut deep = ScanCursor::open(
            &base.0,
            ScanCursorOptions {
                max_entries: 20,
                max_depth: 2,
            },
        )
        .unwrap();
        let mut result = deep.next_batch(1, &cancel).unwrap();
        for _ in 0..10 {
            if result.state != ScanState::More {
                break;
            }
            result = deep.next_batch(1, &cancel).unwrap();
        }
        assert_eq!(result.state, ScanState::Complete);
        assert_eq!(result.stats.visited, 6);
        assert_eq!(result.stats.directories_visited, 3);
        assert_eq!(result.stats.eligible_files, 2);
        assert_eq!(result.stats.logical_bytes, 7);
        assert_eq!(result.stats.skipped_by_policy, 2);
        assert_eq!(result.stats.inaccessible, 0);
        assert_eq!(result.stats.enumeration_errors, 0);

        let mut depth = ScanCursor::open(
            &base.0,
            ScanCursorOptions {
                max_entries: 20,
                max_depth: 1,
            },
        )
        .unwrap();
        let result = depth.next_batch(64, &cancel).unwrap();
        assert_eq!(result.state, ScanState::Complete);
        assert_eq!(result.stats.visited, 4);
        assert_eq!(result.stats.directories_visited, 2);
        assert_eq!(result.stats.eligible_files, 1);
        assert_eq!(result.stats.skipped_by_policy, 2);
        assert_eq!(fs::read(leaf.join("данные")).unwrap(), b"abc");
    }

    #[test]
    fn cancellation_closes_pinned_paths_and_does_not_resume() {
        use crate::{ScanCursor, ScanCursorOptions, ScanState};
        use std::sync::atomic::{AtomicBool, Ordering};
        fn assert_send<T: Send>() {}
        assert_send::<ScanCursor>();

        let base = Fixture::create();
        let selected = base.0.join("before");
        let renamed = base.0.join("after");
        fs::create_dir(&selected).unwrap();
        fs::write(selected.join("a"), b"a").unwrap();
        fs::write(selected.join("b"), b"b").unwrap();
        let cancel = AtomicBool::new(false);
        let mut scan = ScanCursor::open(&selected, ScanCursorOptions::default()).unwrap();
        let initial = scan.next_batch(1, &cancel).unwrap();
        assert_eq!(initial.state, ScanState::More);
        assert!(fs::rename(&selected, &renamed).is_err());
        cancel.store(true, Ordering::Release);
        let done = scan.next_batch(1, &cancel).unwrap();
        assert_eq!(done.state, ScanState::Cancelled);
        assert_eq!(done.stats, initial.stats);
        assert_eq!(done, scan.next_batch(1, &AtomicBool::new(false)).unwrap());
        fs::rename(&selected, &renamed).unwrap();
        assert_eq!(fs::read(renamed.join("a")).unwrap(), b"a");
    }

    #[test]
    fn named_stream_is_not_counted_as_main_file_metadata() {
        use std::ffi::OsString;
        use std::os::windows::ffi::{OsStrExt, OsStringExt};

        let base = Fixture::create();
        let data = base.0.join("data");
        fs::create_dir(&data).unwrap();
        let ordinary = data.join("ordinary.txt");
        fs::write(&ordinary, b"public").unwrap();
        let mut path: Vec<u16> = ordinary.as_os_str().encode_wide().collect();
        path.extend(":nexora-fixture-stream".encode_utf16());
        let stream = std::path::PathBuf::from(OsString::from_wide(&path));
        fs::write(&stream, b"owned metadata marker").unwrap();
        let options = crate::ScanCursorOptions::default();
        let mut cursor = crate::ScanCursor::open(&data, options).unwrap();
        let cancellation = std::sync::atomic::AtomicBool::new(false);
        let got = cursor.next_batch(16, &cancellation).unwrap();
        assert_eq!(got.state, crate::ScanState::Complete);
        assert_eq!((got.stats.eligible_files, got.stats.logical_bytes), (1, 6));
        assert!(matches!(
            crate::ScanCursor::open(&stream, options),
            Err(ScanError::InvalidPath)
        ));
        assert_eq!(fs::read(stream).unwrap(), b"owned metadata marker");
    }

    #[test]
    #[ignore = "needs a disposable Windows account allowed to create symbolic links"]
    fn real_symlink_entries_and_directory_ancestors_are_not_followed() {
        let base = Fixture::create();
        let data = base.0.join("data");
        let target = base.0.join("unrelated");
        fs::create_dir(&data).unwrap();
        fs::create_dir(&target).unwrap();
        fs::create_dir(target.join("child")).unwrap();
        let sentinel = target.join("protected");
        fs::write(&sentinel, b"sentinel").unwrap();
        let file_link = data.join("file-alias");
        let directory_link = data.join("directory-alias");
        std::os::windows::fs::symlink_file(&sentinel, file_link).unwrap();
        std::os::windows::fs::symlink_dir(&target, &directory_link).unwrap();
        let report = scan_files(&data, ScanOptions::default()).unwrap();
        assert_eq!(report.visited, 2);
        assert_eq!(report.skipped, 2);
        assert_eq!(report.logical_bytes, 0);
        assert_eq!(
            scan_files(&directory_link, ScanOptions::default()),
            Err(ScanError::InvalidPath)
        );
        assert_eq!(
            scan_files(&directory_link.join("child"), ScanOptions::default()),
            Err(ScanError::InvalidPath)
        );
        let cancel = std::sync::atomic::AtomicBool::new(false);
        let options = crate::ScanCursorOptions::default();
        let mut cursor = crate::ScanCursor::open(&data, options).unwrap();
        let report = cursor.next_batch(5, &cancel).unwrap();
        assert_eq!(report.state, crate::ScanState::Complete);
        assert_eq!(report.stats.visited, 2);
        assert_eq!(report.stats.skipped_by_policy, 2);
        assert_eq!(report.stats.eligible_files, 0);
        assert!(matches!(
            crate::ScanCursor::open(&directory_link.join("child"), options),
            Err(ScanError::InvalidPath)
        ));
        assert_eq!(fs::read(sentinel).unwrap(), b"sentinel");
    }
}
