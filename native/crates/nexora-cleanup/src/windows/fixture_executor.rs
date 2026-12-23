//! Windows unit-test-only executor. It has no production, path-taking or FFI entry point.
//! All deletion-capable file handles are created new inside this fixture and never reopened.
use super::{
    ARCHIVE, CreateFileW, DIRECTORY, EXTENDED_DOS, FILE_READ_ATTRIBUTES, FIXED_DRIVE, FileInfo,
    GetDriveTypeW, Handle, MAX_DOS_UNITS, NORMAL, OPEN_REPARSE_POINT, REPARSE_OR_OFFLINE,
    RawHandle, ScanError, canonical_dos, cursor::single_stream, extended,
};
use crate::fixture_plan::{self, Approved, OwnedScope, Report};
use std::ffi::OsString;
use std::fs::{self, File};
use std::io::{self, Read, Seek, SeekFrom, Write};
use std::os::windows::ffi::{OsStrExt, OsStringExt};
use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use std::path::{Path, PathBuf};
use std::ptr;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::time::{SystemTime, UNIX_EPOCH};

const FILE_LIST_DIRECTORY: u32 = 1;
const DELETE: u32 = 0x0001_0000;
const GENERIC_RW: u32 = 0xC000_0000;
const CREATE_NEW: u32 = 1;
const FILE_DISPOSITION_INFO: i32 = 4;
const MAX_PAYLOAD: usize = 512;
const KNOWN: [Slot; 3] = [Slot::First, Slot::Second, Slot::Preserved];
static COUNTER: AtomicU64 = AtomicU64::new(0);

#[link(name = "kernel32")]
unsafe extern "system" {
    fn SetFileInformationByHandle(
        handle: RawHandle,
        class: i32,
        buffer: *const u8,
        bytes: u32,
    ) -> i32;
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
enum Slot {
    First = 0,
    Second = 1,
    Preserved = 2,
}

impl Slot {
    fn leaf(self) -> &'static str {
        match self {
            Self::First => "NexoraFixture_One.synthetic",
            Self::Second => "NexoraFixture_Two.synthetic",
            Self::Preserved => "NexoraFixture_Preserve.synthetic",
        }
    }

    fn initial(self) -> &'static [u8] {
        match self {
            Self::First => b"NEXORA synthetic fixture one",
            Self::Second => b"NEXORA synthetic fixture two",
            Self::Preserved => b"NEXORA preserve this fixture",
        }
    }
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
struct Identity {
    volume: u32,
    index: [u32; 2],
    created: [u32; 2],
}

impl From<&FileInfo> for Identity {
    fn from(file: &FileInfo) -> Self {
        Self {
            volume: file.volume,
            index: file.index,
            created: [file.times[0], file.times[1]],
        }
    }
}

#[derive(Clone, Debug, Eq, PartialEq)]
struct Seal {
    identity: Identity,
    modified: [u32; 2],
    bytes: Vec<u8>,
}

struct Generated {
    handle: Option<Handle>,
}

impl Generated {
    fn handle(&self) -> io::Result<&Handle> {
        self.handle.as_ref().ok_or_else(unsafe_fixture)
    }

    fn io(&self) -> io::Result<File> {
        self.handle()?.0.try_clone().map(File::from)
    }
}

impl Drop for Generated {
    fn drop(&mut self) {
        if let Some(handle) = self.handle.take() {
            // Teardown of the exact CREATE_NEW object, separate from the executor's result.
            // Never reopen a leaf to clean up and never walk a directory recursively.
            let _ = dispose_owned(&handle);
        }
    }
}

#[derive(Copy, Clone)]
enum Dataset {
    #[cfg(test)]
    Historical,
    Diagnostics,
}

impl Dataset {
    fn leaf(self, slot: Slot) -> &'static str {
        match (self, slot) {
            (Self::Diagnostics, Slot::First) => "MSI001a.log",
            (Self::Diagnostics, Slot::Second) => "hs_err_pid17.log",
            _ => slot.leaf(),
        }
    }
    fn content(self, slot: Slot) -> &'static [u8] {
        match (self,slot) {
            (Self::Diagnostics,Slot::First) => b"=== Verbose logging started: date Build type: SHIP UNICODE Calling process: app ===\nMSI (c) (00:00) synthetic\n=== Verbose logging stopped: date ===\n",
            (Self::Diagnostics,Slot::Second) => b"#\n# A fatal error has been detected by the Java Runtime Environment:\n# EXCEPTION, pid=17, tid=1\n# JRE version: QA\nEND.\n",
            _ => slot.initial(),
        }
    }
    fn recognizes(self, slot: Slot, bytes: &[u8]) -> bool {
        if bytes != self.content(slot) {
            return false;
        }
        match (self, slot) {
            (Self::Diagnostics, Slot::First) => crate::validate_completed_msi_log(bytes),
            (Self::Diagnostics, Slot::Second) => {
                crate::validate_format(crate::Format::HotspotFatal, self.leaf(slot), bytes)
            }
            #[cfg(test)]
            (Self::Historical, Slot::First | Slot::Second) => true,
            _ => false,
        }
    }
}

struct Fixture {
    dataset: Dataset,
    files: [Option<Generated>; 3],
    root: PathBuf,
    root_handle: Handle,
    identity: Identity,
    // These are retained until after the root's teardown.
    _parent_guards: Vec<Handle>,
}

fn unsafe_fixture() -> io::Error {
    io::Error::other("unsafe or unavailable synthetic fixture")
}

fn checked<T>(value: Result<T, ScanError>) -> io::Result<T> {
    value.map_err(|_| unsafe_fixture())
}

fn same_path(handle: &Handle, path: &Path) -> bool {
    let Ok(dos) = canonical_dos(path) else {
        return false;
    };
    let mut buffer = vec![0; MAX_DOS_UNITS + 5];
    handle.matches_path(&extended(&dos), &mut buffer)
}

fn dispose_owned(handle: &Handle) -> io::Result<()> {
    // FILE_DISPOSITION_INFO.DeleteFile is the Win32 BOOLEAN (one byte), not a BOOL.
    let delete: u8 = 1;
    // SAFETY: this test-only call receives only handles to CREATE_NEW synthetic
    // files, with DELETE access. No path, directory, reopened, or external handle
    // is accepted here. The one-byte structure lives through the call.
    let ok = unsafe {
        SetFileInformationByHandle(handle.0.as_raw_handle(), FILE_DISPOSITION_INFO, &delete, 1)
    };
    if ok != 0 {
        Ok(())
    } else {
        Err(io::Error::last_os_error())
    }
}

fn create_generated(path: &Path, volume: u32, initial: &[u8]) -> io::Result<Generated> {
    if initial.is_empty() || initial.len() > MAX_PAYLOAD {
        return Err(unsafe_fixture());
    }
    let target = extended(&checked(canonical_dos(path))?);
    // SAFETY: path contains a fixed leaf under the verified newly created fixture
    // root. CREATE_NEW cannot open any pre-existing file, even one with the same name.
    let raw = unsafe {
        CreateFileW(
            target.as_ptr(),
            GENERIC_RW | DELETE,
            0, // keep both the file and generation exclusively available to this fixture
            ptr::null_mut(),
            CREATE_NEW,
            OPEN_REPARSE_POINT,
            ptr::null_mut(),
        )
    };
    if raw.is_null() || raw as isize == -1 {
        return Err(io::Error::last_os_error());
    }
    // SAFETY: successful CREATE_NEW returned a uniquely owned file handle.
    let handle = Handle(unsafe { OwnedHandle::from_raw_handle(raw) });
    // Before writing or arming disposition in Generated::drop, prove that the
    // newly created handle is the ordinary empty leaf on the pinned volume.
    // On any uncertainty drop only the raw handle, leaving the empty file.
    let mut buffer = vec![0; MAX_DOS_UNITS + 5];
    if !handle.matches_path(&target, &mut buffer)
        || !valid_fresh_file(&checked(handle.info())?, volume)
    {
        return Err(unsafe_fixture());
    }
    let generated = Generated {
        handle: Some(handle),
    };
    let mut output = generated.io()?;
    output.write_all(initial)?;
    output.sync_all()?;
    Ok(generated)
}

fn ordinary_file(info: &FileInfo) -> bool {
    matches!(info.attributes, ARCHIVE | NORMAL) && info.links == 1 && info.size_high == 0
}

fn valid_fresh_file(info: &FileInfo, volume: u32) -> bool {
    ordinary_file(info) && info.volume == volume && info.index != [0, 0] && info.size_low == 0
}

fn allowed_file(info: &FileInfo) -> bool {
    ordinary_file(info) && (1..=MAX_PAYLOAD as u32).contains(&info.size_low)
}

fn seal(handle: &Handle, path: &Path, volume: u32) -> io::Result<Seal> {
    if !same_path(handle, path) {
        return Err(unsafe_fixture());
    }
    let before = checked(handle.info())?;
    if before.volume != volume
        || before.index == [0, 0]
        || !allowed_file(&before)
        || !single_stream(handle, u64::from(before.size_low))
    {
        return Err(unsafe_fixture());
    }
    let mut input = File::from(handle.0.try_clone()?);
    input.seek(SeekFrom::Start(0))?;
    let mut bytes = vec![0; before.size_low as usize];
    input.read_exact(&mut bytes)?;
    if input.read(&mut [0u8; 1])? != 0 {
        return Err(unsafe_fixture());
    }
    let after = checked(handle.info())?;
    if after.volume != volume
        || !allowed_file(&after)
        || before.size_low != after.size_low
        || Identity::from(&before) != Identity::from(&after)
        || before.times[4..] != after.times[4..]
        || !same_path(handle, path)
        || !single_stream(handle, u64::from(after.size_low))
    {
        return Err(unsafe_fixture());
    }
    Ok(Seal {
        identity: Identity::from(&after),
        modified: [after.times[4], after.times[5]],
        bytes,
    })
}

impl Fixture {
    // Scope cannot be provided by anyone or serialized. Temp anchors are checked,
    // and no existing directory can be adopted as the destructive fixture root.
    #[cfg(test)]
    fn create() -> io::Result<Self> {
        Self::new(Dataset::Historical)
    }

    fn new(dataset: Dataset) -> io::Result<Self> {
        let temp = fs::canonicalize(std::env::temp_dir())?;
        let encoded = temp.as_os_str().encode_wide().collect::<Vec<_>>();
        let plain = PathBuf::from(OsString::from_wide(
            encoded
                .strip_prefix(&EXTENDED_DOS)
                .ok_or_else(unsafe_fixture)?,
        ));
        let dos = checked(canonical_dos(&plain))?;
        let drive = [dos[0], 58, 92, 0];
        // SAFETY: valid NUL-terminated drive root, no I/O mutation.
        if unsafe { GetDriveTypeW(drive.as_ptr()) } != FIXED_DRIVE {
            return Err(unsafe_fixture());
        }
        let mut guards = Vec::new();
        let mut volume = None;
        let mut buffer = vec![0; MAX_DOS_UNITS + 5];
        for end in (3..dos.len()).filter(|&n| dos[n] == 92).chain([dos.len()]) {
            let extended = extended(&dos[..end]);
            let h = checked(Handle::open_shared(
                &extended,
                FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES,
                3,
            ))?;
            let info = checked(h.info())?;
            if !h.matches_path(&extended, &mut buffer)
                || info.attributes & (DIRECTORY | REPARSE_OR_OFFLINE) != DIRECTORY
                || volume.is_some_and(|known| known != info.volume)
            {
                return Err(unsafe_fixture());
            }
            volume = Some(info.volume);
            guards.push(h);
        }
        if !checked(guards.last().ok_or_else(unsafe_fixture)?.is_ntfs())? {
            return Err(unsafe_fixture());
        }
        let time = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map_err(|_| unsafe_fixture())?;
        let root = plain.join(format!(
            "Nexora-V15-Owned-QA-{}-{}-{}",
            std::process::id(),
            time.as_nanos(),
            COUNTER.fetch_add(1, Ordering::Relaxed),
        ));
        fs::create_dir(&root)?;
        let root_dos = extended(&checked(canonical_dos(&root))?);
        let root_handle = checked(Handle::open_shared(
            &root_dos,
            FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES,
            3,
        ))?;
        let root_info = checked(root_handle.info())?;
        if !same_path(&root_handle, &root)
            || root_info.attributes & (DIRECTORY | REPARSE_OR_OFFLINE) != DIRECTORY
            || root_info.index == [0, 0]
            || volume != Some(root_info.volume)
        {
            return Err(unsafe_fixture());
        }
        let mut fixture = Self {
            dataset,
            files: [None, None, None],
            root,
            root_handle,
            identity: Identity::from(&root_info),
            _parent_guards: guards,
        };
        for slot in KNOWN {
            fixture.verify_root()?;
            fixture.files[slot as usize] = Some(create_generated(
                &fixture.root.join(dataset.leaf(slot)),
                fixture.identity.volume,
                dataset.content(slot),
            )?);
        }
        Ok(fixture)
    }

    fn verify_root(&self) -> io::Result<()> {
        let info = checked(self.root_handle.info())?;
        if Identity::from(&info) != self.identity
            || !same_path(&self.root_handle, &self.root)
            || info.attributes & (DIRECTORY | REPARSE_OR_OFFLINE) != DIRECTORY
        {
            return Err(unsafe_fixture());
        }
        Ok(())
    }

    fn take_snapshot(&self, slot: Slot) -> io::Result<Seal> {
        let generated = self.files[slot as usize]
            .as_ref()
            .ok_or_else(unsafe_fixture)?;
        seal(
            generated.handle()?,
            &self.root.join(self.dataset.leaf(slot)),
            self.identity.volume,
        )
    }

    fn approve(&self, slots: &[Slot]) -> io::Result<Approved<Identity, Seal>> {
        if slots.len() > 2 {
            return Err(unsafe_fixture());
        }
        let mut indices = [0; 2];
        for (out, slot) in indices.iter_mut().zip(slots) {
            *out = *slot as usize;
        }
        fixture_plan::approve(self, &indices[..slots.len()])
    }

    fn apply(
        &mut self,
        plan: Approved<Identity, Seal>,
        cancelled: &AtomicBool,
    ) -> io::Result<Report> {
        fixture_plan::apply(self, plan, || cancelled.load(Ordering::Acquire))
    }

    #[cfg(test)]
    fn rewrite_owned(&self, slot: Slot, bytes: &[u8]) -> io::Result<()> {
        let generated = self.files[slot as usize]
            .as_ref()
            .ok_or_else(unsafe_fixture)?;
        let mut file = generated.io()?;
        file.seek(SeekFrom::Start(0))?;
        file.write_all(bytes)?;
        file.sync_all()
    }
}

impl OwnedScope for Fixture {
    type Generation = Identity;
    type Seal = Seal;

    fn verified_generation(&self) -> io::Result<Identity> {
        self.verify_root()?;
        Ok(self.identity)
    }

    fn observe(&self, slot: usize) -> io::Result<Seal> {
        self.take_snapshot(*KNOWN.get(slot).ok_or_else(unsafe_fixture)?)
    }

    fn approved_size(&self, slot: usize, seal: &Seal) -> Option<usize> {
        KNOWN
            .get(slot)
            .filter(|s| **s != Slot::Preserved && self.dataset.recognizes(**s, &seal.bytes))
            .map(|_| seal.bytes.len())
    }

    fn remove_held(&mut self, slot: usize) -> io::Result<bool> {
        let leaf = *KNOWN
            .get(slot)
            .filter(|s| **s != Slot::Preserved)
            .ok_or_else(unsafe_fixture)?;
        let generated = self.files[slot].as_mut().ok_or_else(unsafe_fixture)?;
        dispose_owned(generated.handle()?)?;
        // Never reopen the leaf for deletion. Count only confirmed disappearance.
        drop(generated.handle.take());
        Ok(
            fs::symlink_metadata(self.root.join(self.dataset.leaf(leaf)))
                .is_err_and(|e| e.kind() == io::ErrorKind::NotFound),
        )
    }
}

impl Drop for Fixture {
    fn drop(&mut self) {
        for file in &mut self.files {
            drop(file.take());
        }
        // The empty sandbox directory may remain until the test stand is discarded.
        // No path-based directory deletion or disposable-environment assumption is used to
        // change permissions, delete contents, or reopen a file for deletion.
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::fixture_plan::Decision;

    #[test]
    fn only_approved_owned_entry_removed_and_others_byte_exact() {
        let mut fixture = Fixture::create().unwrap();
        let plan = fixture.approve(&[Slot::First]).unwrap();
        let result = fixture.apply(plan, &AtomicBool::new(false)).unwrap();
        assert_eq!(result.decisions, [Decision::Removed, Decision::NotSelected]);
        assert_eq!(result.logical_bytes_removed, Slot::First.initial().len());
        assert_eq!(
            fixture.take_snapshot(Slot::Second).unwrap().bytes,
            Slot::Second.initial()
        );
        assert_eq!(
            fixture.take_snapshot(Slot::Preserved).unwrap().bytes,
            Slot::Preserved.initial()
        );
        assert!(fixture.approve(&[Slot::First]).is_err());
    }

    #[test]
    fn changed_owned_payload_is_preserved_and_other_selection_proceeds() {
        let mut fixture = Fixture::create().unwrap();
        let plan = fixture.approve(&[Slot::First, Slot::Second]).unwrap();
        let mut changed = Slot::First.initial().to_vec();
        changed[0] = b'X';
        fixture.rewrite_owned(Slot::First, &changed).unwrap();
        let result = fixture.apply(plan, &AtomicBool::new(false)).unwrap();
        assert_eq!(result.decisions, [Decision::Changed, Decision::Removed]);
        assert_eq!(result.logical_bytes_removed, Slot::Second.initial().len());
        assert_eq!(fixture.take_snapshot(Slot::First).unwrap().bytes, changed);
        assert!(fixture.approve(&[Slot::First]).is_err());
    }

    #[test]
    fn cancelled_mismatched_and_disallowed_plans_refuse_without_mutation() {
        let fixture = Fixture::create().unwrap();
        let mut other = Fixture::create().unwrap();
        assert!(fixture.approve(&[]).is_err());
        assert!(fixture.approve(&[Slot::Preserved]).is_err());
        assert!(fixture.approve(&[Slot::First, Slot::First]).is_err());
        let foreign = fixture.approve(&[Slot::First]).unwrap();
        assert!(other.apply(foreign, &AtomicBool::new(false)).is_err());

        let own = other.approve(&[Slot::First, Slot::Second]).unwrap();
        let report = other.apply(own, &AtomicBool::new(true)).unwrap();
        assert_eq!(report.decisions, [Decision::CancelledBeforeMutation; 2]);
        assert_eq!(report.logical_bytes_removed, 0);
        for slot in KNOWN {
            assert_eq!(fixture.take_snapshot(slot).unwrap().bytes, slot.initial());
            assert_eq!(other.take_snapshot(slot).unwrap().bytes, slot.initial());
        }
    }

    #[test]
    fn snapshot_policy_rejects_nonordinary_linked_and_unbounded_metadata() {
        let mut info = FileInfo {
            attributes: ARCHIVE,
            links: 1,
            volume: 12,
            index: [1, 0],
            ..FileInfo::default()
        };
        assert!(valid_fresh_file(&info, 12));
        assert!(!valid_fresh_file(&info, 13));
        info.size_low = 7;
        assert!(!valid_fresh_file(&info, 12));
        assert!(allowed_file(&info));
        info.links = 2;
        assert!(!allowed_file(&info));
        info.links = 1;
        info.attributes |= 0x400;
        assert!(!allowed_file(&info));
        info.attributes = NORMAL;
        info.size_low = MAX_PAYLOAD as u32 + 1;
        assert!(!allowed_file(&info));
    }
}

#[cfg(test)]
mod v16_tests {
    use super::*;
    use crate::fixture_plan::Decision;

    #[test]
    fn exclusive_fixture_guards_retain_paths_during_ordinary_rename_attempts() {
        let mut f = Fixture::create().unwrap();
        let approved = f.approve(&[Slot::First]).unwrap();
        let leaf = f.root.join(Slot::First.leaf());
        // These are normal operations only against the test's own disposable
        // directory and file. No substitute handles are supplied to the adapter.
        assert!(fs::rename(&leaf, f.root.join("unused-test-name.synthetic")).is_err());
        assert!(fs::rename(&f.root, f.root.with_extension("unused-test-name")).is_err());
        assert_eq!(
            f.take_snapshot(Slot::First).unwrap().bytes,
            Slot::First.initial()
        );
        let r = f.apply(approved, &AtomicBool::new(true)).unwrap();
        assert_eq!(r.decisions[0], Decision::CancelledBeforeMutation);
        assert_eq!(r.logical_bytes_removed, 0);
    }

    #[test]
    fn competing_approvals_do_not_count_the_same_file_twice() {
        let mut f = Fixture::create().unwrap();
        let a = f.approve(&[Slot::First]).unwrap();
        let b = f.approve(&[Slot::First]).unwrap();
        let r = f.apply(a, &AtomicBool::new(false)).unwrap();
        assert_eq!(r.decisions[0], Decision::Removed);
        let r = f.apply(b, &AtomicBool::new(false)).unwrap();
        assert_eq!(r.decisions[0], Decision::Blocked);
        assert_eq!(r.logical_bytes_removed, 0);
    }

    #[test]
    fn size_growth_is_excluded_without_blocking_a_separate_owned_item() {
        let mut f = Fixture::create().unwrap();
        let a = f.approve(&[Slot::First, Slot::Second]).unwrap();
        let mut changed = Slot::First.initial().to_vec();
        changed.extend_from_slice(b" +");
        f.rewrite_owned(Slot::First, &changed).unwrap();
        let r = f.apply(a, &AtomicBool::new(false)).unwrap();
        assert_eq!(r.decisions, [Decision::Changed, Decision::Removed]);
        assert_eq!(r.logical_bytes_removed, Slot::Second.initial().len());
        assert_eq!(f.take_snapshot(Slot::First).unwrap().bytes, changed);
    }
}

// This experiment cannot receive paths, handles, plans, file contents or names.
// Identity was acquired via CREATE_NEW and exclusive handles are held throughout.
// Bits 0..15: confirmed logical bytes; 16,17: confirmed selected slots; 18:
// unchanged sentinel; 19: empty retained lab directory, verified while pinned.
pub fn run_owned_diagnostics() -> io::Result<u32> {
    let mut lab = Fixture::new(Dataset::Diagnostics)?;
    let selection = lab.approve(&[Slot::First, Slot::Second])?;
    let result = lab.apply(selection, &AtomicBool::new(false))?;
    let mut receipt = u32::try_from(result.logical_bytes_removed).map_err(|_| unsafe_fixture())?;
    for (index, decision) in result.decisions.iter().enumerate() {
        if *decision == crate::fixture_plan::Decision::Removed {
            receipt |= 1 << (16 + index);
        }
    }
    if lab
        .take_snapshot(Slot::Preserved)
        .is_ok_and(|s| s.bytes == Slot::Preserved.initial())
    {
        receipt |= 1 << 18;
    }
    // Cleanup only our original handles. Never recurse and never reopen unknown objects to delete.
    for file in &mut lab.files {
        drop(file.take());
    }
    if lab.verify_root().is_ok() && fs::read_dir(&lab.root)?.next().is_none() {
        receipt |= 1 << 19;
    }
    Ok(receipt)
}

#[cfg(test)]
mod v19_tests {
    use super::*;
    #[test]
    fn typed_diagnostic_plan_confirms_both_dispositions_and_empty_retained_sandbox() {
        let bytes = Dataset::Diagnostics.content(Slot::First).len()
            + Dataset::Diagnostics.content(Slot::Second).len();
        assert_eq!(run_owned_diagnostics().unwrap(), 0xf0000 + bytes as u32);
    }
    #[test]
    fn wrong_content_is_not_a_typed_diagnostic_receipt() {
        assert!(
            !Dataset::Diagnostics
                .recognizes(Slot::First, Dataset::Diagnostics.content(Slot::Second))
        );
        assert!(!Dataset::Diagnostics.recognizes(Slot::Preserved, Slot::Preserved.initial()));
    }
}

#[cfg(test)]
mod v17_tests {
    use super::*;
    use crate::fixture_plan::Decision;

    #[test]
    fn cancelled_batch_does_not_resume_if_signal_was_transient() {
        let mut f = Fixture::create().unwrap();
        let p = f.approve(&[Slot::First, Slot::Second]).unwrap();
        let mut sample = 0;
        let receipt = fixture_plan::apply(&mut f, p, || {
            sample += 1;
            sample == 2
        })
        .unwrap();
        assert_eq!(receipt.decisions, [Decision::CancelledBeforeMutation; 2]);
        assert_eq!(receipt.logical_bytes_removed, 0);
        for slot in KNOWN {
            assert_eq!(f.take_snapshot(slot).unwrap().bytes, slot.initial());
        }
    }
}
