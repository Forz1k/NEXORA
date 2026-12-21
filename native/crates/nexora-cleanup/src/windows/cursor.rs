use super::{
    ARCHIVE, DIRECTORY, FILE_READ_ATTRIBUTES, FIXED_DRIVE, FileInfo, GetDriveTypeW, Handle,
    MAX_DOS_UNITS, NORMAL, REPARSE_OR_OFFLINE, RawHandle, canonical_dos, extended, valid_component,
};
use crate::{
    PreviewMeta, ScanBatch, ScanCursorOptions, ScanError, ScanProgress, ScanState, directory_record,
};
use std::ffi::c_void;
use std::os::windows::io::AsRawHandle;
use std::path::Path;
use std::sync::atomic::{AtomicBool, Ordering};

const FILE_LIST_DIRECTORY: u32 = 1;
const FILE_ID_BOTH_DIRECTORY_INFO: i32 = 10;
const ERROR_NO_MORE_FILES: u32 = 18;
const ERROR_FILE_NOT_FOUND: u32 = 2;
const BUFFER_SIZE: usize = 16 * 1024;

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetFileInformationByHandleEx(
        handle: RawHandle,
        class: i32,
        result: *mut c_void,
        len: u32,
    ) -> i32;
    fn GetLastError() -> u32;
}

#[repr(align(8))]
struct DirectoryBuffer([u8; BUFFER_SIZE]);

struct Stream {
    handle: Handle,
    // Restore the parent spelling without retaining a second path per frame.
    dos_len: usize,
    buffer: Box<DirectoryBuffer>,
    position: Option<usize>,
    started: bool,
}

impl Stream {
    fn new(handle: Handle, dos_len: usize) -> Self {
        Self {
            handle,
            dos_len,
            buffer: Box::new(DirectoryBuffer([0; BUFFER_SIZE])),
            position: None,
            started: false,
        }
    }

    fn next_record(&mut self) -> Result<Option<directory_record::Record>, ScanError> {
        if self.position.is_none() {
            self.buffer.0.fill(0);
            // SAFETY: this live directory handle is opened with FILE_LIST_DIRECTORY.
            // Buffer is owned, writable, and eight-byte aligned for the required info class.
            // The structure contains offsets only; successive calls resume this same handle.
            let ok = unsafe {
                GetFileInformationByHandleEx(
                    self.handle.0.as_raw_handle(),
                    FILE_ID_BOTH_DIRECTORY_INFO,
                    self.buffer.0.as_mut_ptr().cast(),
                    BUFFER_SIZE as u32,
                )
            };
            if ok == 0 {
                // SAFETY: retrieving this thread's extended error code has no pointers.
                let error = unsafe { GetLastError() };
                if error == ERROR_NO_MORE_FILES || (!self.started && error == ERROR_FILE_NOT_FOUND)
                {
                    return Ok(None);
                }
                return Err(ScanError::Inaccessible);
            }
            self.started = true;
            self.position = Some(0);
        }

        let position = self.position.ok_or(ScanError::Inaccessible)?;
        let raw = self
            .buffer
            .0
            .get(position..)
            .ok_or(ScanError::Inaccessible)?;
        let (entry, next) = directory_record::record(raw).ok_or(ScanError::Inaccessible)?;
        self.position = (next != 0).then_some(position + next);
        Ok(Some(entry))
    }
}

pub(crate) struct Cursor {
    options: ScanCursorOptions,
    volume: u32,
    dos: Vec<u16>,
    name_buffer: Vec<u16>,
    ancestors: Vec<Handle>,
    stack: Vec<Stream>,
    pending: Option<directory_record::Record>,
    stats: ScanProgress,
    state: ScanState,
    thumbnail_bytes_left: u64,
}

impl Cursor {
    pub(crate) fn open(root: &Path, options: ScanCursorOptions) -> Result<Self, ScanError> {
        let dos = canonical_dos(root)?;
        let drive = [dos[0], 58, 92, 0];
        // SAFETY: drive is a validated, bounded, NUL-terminated drive root, not a UNC or device path.
        if unsafe { GetDriveTypeW(drive.as_ptr()) } != FIXED_DRIVE {
            return Err(ScanError::InvalidPath);
        }
        let mut name_buffer = vec![0u16; MAX_DOS_UNITS + 5];
        let mut ancestors = Vec::new();
        let mut volume = None;
        let mut stream = None;
        for end in (3..dos.len()).filter(|&n| dos[n] == 92).chain([dos.len()]) {
            let path = extended(&dos[..end]);
            // Request directory read access on every ancestor. An attributes-only
            // Windows handle does not enforce the same share-mode constraints.
            let handle = Handle::open(&path, FILE_READ_ATTRIBUTES | FILE_LIST_DIRECTORY)?;
            let info = handle.info()?;
            if !check_directory(&info)
                || volume.is_some_and(|v| v != info.volume)
                || !handle.matches_path(&path, &mut name_buffer)
            {
                return Err(ScanError::InvalidPath);
            }
            volume = Some(info.volume);
            if end == dos.len() {
                if !handle.is_ntfs()? {
                    return Err(ScanError::Unsupported);
                }
                stream = Some(Stream::new(handle, end));
            } else {
                ancestors.push(handle);
            }
        }
        Ok(Self {
            options,
            volume: volume.ok_or(ScanError::InvalidPath)?,
            dos,
            name_buffer,
            ancestors,
            stack: vec![stream.ok_or(ScanError::InvalidPath)?],
            pending: None,
            stats: ScanProgress {
                directories_visited: 1,
                ..ScanProgress::default()
            },
            state: ScanState::More,
            thumbnail_bytes_left: 64 * 1024 * 1024,
        })
    }

    pub(crate) fn next_batch(
        &mut self,
        budget: u32,
        cancelled: &AtomicBool,
    ) -> Result<ScanBatch, ScanError> {
        self.next_with(budget, cancelled, None, |_, _| {})
    }

    pub(crate) fn next_with(
        &mut self,
        budget: u32,
        cancelled: &AtomicBool,
        rule: Option<(crate::PlanRule, u64)>,
        mut observed: impl FnMut(&[u16], PreviewMeta),
    ) -> Result<ScanBatch, ScanError> {
        if self.state != ScanState::More {
            return Ok(self.snapshot());
        }
        let end = (self.stats.visited + u64::from(budget)).min(self.options.max_entries);
        loop {
            if cancelled.load(Ordering::Acquire) {
                return Ok(self.finish(ScanState::Cancelled));
            }
            // One bounded lookahead detects exact exhaustion, without counting or opening a
            // candidate beyond the caller's entry budget.
            let next = self.pending.take().or_else(|| self.next_record());
            if cancelled.load(Ordering::Acquire) {
                return Ok(self.finish(ScanState::Cancelled));
            }
            let Some(entry) = next else {
                return Ok(self.finish(ScanState::Complete));
            };
            if self.stats.visited == end {
                if end == self.options.max_entries {
                    return Ok(self.finish(ScanState::LimitReached));
                }
                self.pending = Some(entry);
                return Ok(self.snapshot());
            }
            self.stats.visited += 1;
            // The owned preview audit is deliberately narrower than the generic
            // scanner. Unrelated names cannot make its parity inconclusive through
            // an otherwise unnecessary open or alternate-stream query.
            if rule.is_some_and(|(r, _)| r.leaf(&entry.name[..entry.units]).is_none()) {
                self.stats.skipped_by_policy += 1;
                continue;
            }
            let outcome = self.classify(&entry, rule);
            match outcome {
                EntryOutcome::File(meta) => {
                    let Some(total) = self.stats.logical_bytes.checked_add(meta.logical_bytes)
                    else {
                        self.finish(ScanState::Cancelled);
                        return Err(ScanError::Inaccessible);
                    };
                    self.stats.logical_bytes = total;
                    self.stats.eligible_files += 1;
                    observed(&entry.name[..entry.units], meta);
                }
                EntryOutcome::Directory => self.stats.directories_visited += 1,
                EntryOutcome::Excluded => self.stats.skipped_by_policy += 1,
                EntryOutcome::Unavailable => self.stats.inaccessible += 1,
            }
        }
    }

    fn next_record(&mut self) -> Option<directory_record::Record> {
        while let Some(top) = self.stack.last_mut() {
            match top.next_record() {
                Ok(Some(r)) if matches!(&r.name[..r.units], [46] | [46, 46]) => {}
                Ok(Some(r)) => return Some(r),
                finished => {
                    if finished.is_err() {
                        self.stats.enumeration_errors += 1;
                    }
                    self.stack.pop();
                    self.dos.truncate(self.stack.last()?.dos_len);
                }
            }
        }
        None
    }

    fn classify(
        &mut self,
        entry: &directory_record::Record,
        rule: Option<(crate::PlanRule, u64)>,
    ) -> EntryOutcome {
        let name = &entry.name[..entry.units];
        let dir = entry.attrs & DIRECTORY != 0;
        // The DOS component count is bound at root and additionally by recursion depth and
        // UTF-16 path length. Never form a UNC, device, traversal, or alternate stream path.
        if !valid_component(name)
            || char::decode_utf16(name.iter().copied()).any(|unit| unit.is_err())
            || self.dos.len() + 1 + name.len() > MAX_DOS_UNITS
            || entry.attrs & REPARSE_OR_OFFLINE != 0
            || (dir && self.stack.len() > self.options.max_depth as usize)
            || (!dir && !matches!(entry.attrs, ARCHIVE | NORMAL))
        {
            return EntryOutcome::Excluded;
        }
        let mut path = extended(&self.dos);
        path.pop();
        path.push(92);
        path.extend_from_slice(name);
        path.push(0);
        let access = if dir {
            FILE_READ_ATTRIBUTES | FILE_LIST_DIRECTORY
        } else {
            FILE_READ_ATTRIBUTES
        };
        let handle = if rule.is_some() && !dir {
            // Same exclusive read permissions as the managed diagnostic receipt
            // precheck, without writing or reading the payload.
            Handle::open_shared(&path, 0x8000_0000, 0)
        } else {
            Handle::open(&path, access)
        };
        let Ok(handle) = handle else {
            return EntryOutcome::Unavailable;
        };
        let Ok(info) = handle.info() else {
            return EntryOutcome::Unavailable;
        };
        if info.volume != self.volume
            || file_id(&info) != entry.file_id
            || !handle.matches_path(&path, &mut self.name_buffer)
            || (info.attributes & DIRECTORY != 0) != dir
        {
            return EntryOutcome::Unavailable;
        }
        if dir {
            if !check_directory(&info) {
                return EntryOutcome::Excluded;
            }
            self.dos.push(92);
            self.dos.extend_from_slice(name);
            self.stack.push(Stream::new(handle, self.dos.len()));
            return EntryOutcome::Directory;
        }
        if !matches!(info.attributes, ARCHIVE | NORMAL) || info.links != 1 {
            return EntryOutcome::Excluded;
        }
        let logical_bytes = u64::from(info.size_high) << 32 | u64::from(info.size_low);
        if rule.is_some() && !single_stream(&handle, logical_bytes) {
            // An unrecognized/unsupported stream query cannot be called a known policy match.
            return EntryOutcome::Unavailable;
        }
        let modified_100ns = u64::from(info.times[5]) << 32 | u64::from(info.times[4]);
        if let Some((r, cutoff)) = rule.filter(|(r, _)| *r != crate::PlanRule::Video) {
            if modified_100ns == 0
                || modified_100ns >= cutoff
                || !(64..=r.max_bytes()).contains(&logical_bytes)
            {
                return EntryOutcome::Excluded;
            }
            if r == crate::PlanRule::ChromiumHttp {
                use std::os::windows::ffi::OsStringExt;
                // Refuse multi-stream and sparse Simple Cache entries; never open sidecar contents.
                let mut side = path[..path.len() - 1].to_vec();
                for suffix in *b"1s" {
                    *side.last_mut().expect("bounded verified name") = u16::from(suffix);
                    match std::fs::symlink_metadata(std::ffi::OsString::from_wide(&side)) {
                        Ok(_) => return EntryOutcome::Excluded,
                        Err(e) if e.kind() == std::io::ErrorKind::NotFound => (),
                        Err(_) => return EntryOutcome::Unavailable,
                    }
                }
            }
            if matches!(
                r,
                crate::PlanRule::FirefoxThumb
                    | crate::PlanRule::FirefoxHttp
                    | crate::PlanRule::ChromiumHttp
                    | crate::PlanRule::NexoraImportStaging
            ) {
                let Some(left) = self.thumbnail_bytes_left.checked_sub(logical_bytes) else {
                    return EntryOutcome::Unavailable;
                };
                self.thumbnail_bytes_left = left;
            }
            // Consume the verified original exclusive handle, not another path open.
            match crate::asset_format::check_plan_payload(
                r,
                name,
                logical_bytes,
                std::fs::File::from(handle.0),
            ) {
                Ok(true) => {}
                Ok(false) => return EntryOutcome::Excluded,
                Err(_) => return EntryOutcome::Unavailable,
            }
        }
        EntryOutcome::File(PreviewMeta {
            volume: info.volume,
            file_id: file_id(&info),
            modified_100ns,
            logical_bytes,
        })
    }

    fn snapshot(&self) -> ScanBatch {
        ScanBatch {
            stats: self.stats,
            state: self.state,
        }
    }

    fn finish(&mut self, reason: ScanState) -> ScanBatch {
        self.state = reason;
        self.stack.clear();
        self.ancestors.clear();
        self.pending = None;
        self.snapshot()
    }
}

enum EntryOutcome {
    Directory,
    File(PreviewMeta),
    Excluded,
    Unavailable,
}

fn check_directory(info: &FileInfo) -> bool {
    info.attributes & (DIRECTORY | REPARSE_OR_OFFLINE) == DIRECTORY
}

fn file_id(info: &FileInfo) -> u64 {
    u64::from(info.index[0]) << 32 | u64::from(info.index[1])
}

pub(super) fn single_stream(handle: &Handle, size: u64) -> bool {
    const FILE_STREAM_INFO: i32 = 7;
    #[repr(align(8))]
    struct Buffer([u8; 128]);
    let mut result = Buffer([0; 128]);
    // SAFETY: this live fixed-NTFS file handle and aligned writable buffer outlive
    // the synchronous call. The output is never used for file I/O or a path.
    let ok = unsafe {
        GetFileInformationByHandleEx(
            handle.0.as_raw_handle(),
            FILE_STREAM_INFO,
            result.0.as_mut_ptr().cast(),
            128,
        )
    };
    ok != 0 && is_single_unnamed_stream(&result.0, size)
}

fn is_single_unnamed_stream(data: &[u8; 128], size: u64) -> bool {
    data[..4] == [0; 4]
        && u64::from_le_bytes(data[8..16].try_into().unwrap()) == size
        && (data[4..8] == [0; 4]
            || (data[4..8] == [14, 0, 0, 0] && data[24..38] == *b":\0:\0$\0D\0A\0T\0A\0"))
}

#[cfg(test)]
#[test]
fn rejects_metadata_with_additional_or_named_streams() {
    let mut entry = [0; 128];
    entry[4..8].copy_from_slice(&14u32.to_le_bytes());
    entry[8..16].copy_from_slice(&16u64.to_le_bytes());
    entry[24..38].copy_from_slice(b":\0:\0$\0D\0A\0T\0A\0");
    assert!(is_single_unnamed_stream(&entry, 16));
    assert!(!is_single_unnamed_stream(&entry, 17));
    entry[..4].copy_from_slice(&40u32.to_le_bytes());
    assert!(!is_single_unnamed_stream(&entry, 16));
    entry[..4].fill(0);
    entry[26] = b'A';
    assert!(!is_single_unnamed_stream(&entry, 16));
}
