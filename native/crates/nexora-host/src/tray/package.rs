//! Constrain tray launch to the already-running Studio's verified package.
use std::collections::{BTreeSet, HashSet};
use std::ffi::{OsString, c_void};
use std::fs::{File, OpenOptions};
use std::io::{self, Read};
use std::os::windows::ffi::OsStringExt;
use std::os::windows::fs::{MetadataExt, OpenOptionsExt};
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::ptr::{null, null_mut};

type Handle = *mut c_void;
const FILES: [&str; 5] = [
    "Nexora.exe",
    "Nexora.dll",
    "Nexora.Core.dll",
    "Nexora.deps.json",
    "Nexora.runtimeconfig.json",
];
const MAX_FILE: u64 = 16 * 1024 * 1024;
const MANIFEST: &str = "nexora-app-local.sha256";
const MAX_MANIFEST: u64 = 256 * 1024;
const MAX_APP_LOCAL_FILE: u64 = 64 * 1024 * 1024;
const MAX_TOTAL: u64 = 384 * 1024 * 1024;
const MAX_LEAVES: usize = 1024;

#[repr(C)]
struct ProcessEntry {
    size: u32,
    usage: u32,
    pid: u32,
    heap: usize,
    module: u32,
    threads: u32,
    parent: u32,
    priority: i32,
    flags: u32,
    exe: [u16; 260],
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn CreateToolhelp32Snapshot(flags: u32, pid: u32) -> Handle;
    fn Process32FirstW(snapshot: Handle, entry: *mut ProcessEntry) -> i32;
    fn Process32NextW(snapshot: Handle, entry: *mut ProcessEntry) -> i32;
    fn OpenProcess(access: u32, inherit: i32, pid: u32) -> Handle;
    fn QueryFullProcessImageNameW(
        handle: Handle,
        flags: u32,
        buffer: *mut u16,
        len: *mut u32,
    ) -> i32;
    fn WaitForSingleObject(handle: Handle, millis: u32) -> u32;
    fn CloseHandle(handle: Handle) -> i32;
}
#[link(name = "bcrypt")]
unsafe extern "system" {
    fn BCryptOpenAlgorithmProvider(
        algorithm: *mut Handle,
        id: *const u16,
        provider: *const u16,
        flags: u32,
    ) -> i32;
    fn BCryptHash(
        algorithm: Handle,
        secret: *const u8,
        secret_size: u32,
        data: *const u8,
        data_size: u32,
        output: *mut u8,
        output_size: u32,
    ) -> i32;
    fn BCryptCloseAlgorithmProvider(algorithm: Handle, flags: u32) -> i32;
}
struct Kernel(Handle);
impl Kernel {
    fn checked(handle: Handle) -> io::Result<Self> {
        if handle.is_null() || handle.addr() == usize::MAX {
            Err(io::Error::last_os_error())
        } else {
            Ok(Self(handle))
        }
    }
}
impl Drop for Kernel {
    fn drop(&mut self) {
        // SAFETY: this wrapper owns a CloseHandle-compatible Win32 object.
        unsafe { CloseHandle(self.0) };
    }
}
struct Hash(Handle);
impl Hash {
    fn open() -> io::Result<Self> {
        let mut handle = null_mut();
        let name = [83u16, 72, 65, 50, 53, 54, 0];
        // SAFETY: nul-terminated "SHA256" algorithm name and writable handle pointer.
        if unsafe { BCryptOpenAlgorithmProvider(&mut handle, name.as_ptr(), null(), 0) } < 0
            || handle.is_null()
        {
            return Err(invalid());
        }
        Ok(Self(handle))
    }
    fn digest(&self, bytes: &[u8]) -> io::Result<[u8; 32]> {
        let length = u32::try_from(bytes.len()).map_err(|_| invalid())?;
        let mut result = [0; 32];
        // SAFETY: provider is a live SHA256 handle; input and output buffers are valid and disjoint.
        if unsafe {
            BCryptHash(
                self.0,
                null(),
                0,
                bytes.as_ptr(),
                length,
                result.as_mut_ptr(),
                32,
            )
        } < 0
        {
            return Err(invalid());
        }
        Ok(result)
    }
}
impl Drop for Hash {
    fn drop(&mut self) {
        // SAFETY: owned algorithm provider handle.
        unsafe { BCryptCloseAlgorithmProvider(self.0, 0) };
    }
}
fn invalid() -> io::Error {
    io::ErrorKind::InvalidData.into()
}
pub(super) fn parent_pid() -> io::Result<u32> {
    // SAFETY: TH32CS_SNAPPROCESS observes process identities only; ownership is transferred to Kernel.
    let snapshot = Kernel::checked(unsafe { CreateToolhelp32Snapshot(2, 0) })?;
    let mut entry = ProcessEntry {
        size: size_of::<ProcessEntry>() as u32,
        usage: 0,
        pid: 0,
        heap: 0,
        module: 0,
        threads: 0,
        parent: 0,
        priority: 0,
        flags: 0,
        exe: [0; 260],
    };
    // SAFETY: the OS writes only the x64 ProcessEntry layout to this initialized structure.
    let mut found = unsafe { Process32FirstW(snapshot.0, &mut entry) };
    for _ in 0..65_536 {
        if found == 0 {
            break;
        }
        if entry.pid == std::process::id() {
            return Ok(entry.parent);
        }
        // SAFETY: snapshot and entry are still live as above.
        found = unsafe { Process32NextW(snapshot.0, &mut entry) };
    }
    Err(invalid())
}
fn running_parent_image(parent: &Kernel) -> io::Result<PathBuf> {
    let mut path = [0u16; 1024];
    let mut count = path.len() as u32;
    // SAFETY: process handle is query-only, live; buffer and length are writable and disjoint.
    if unsafe { QueryFullProcessImageNameW(parent.0, 0, path.as_mut_ptr(), &mut count) } == 0
        || count == 0
        || count as usize >= path.len()
    {
        return Err(invalid());
    }
    Ok(PathBuf::from(OsString::from_wide(&path[..count as usize])))
}
fn pin(path: &Path, directory: bool, max: u64) -> io::Result<File> {
    let file = OpenOptions::new()
        .read(true)
        .access_mode(if directory { 0x80 } else { 0x8000_0000 })
        .share_mode(if directory { 3 } else { 1 })
        .custom_flags(if directory { 0x0220_0000 } else { 0x0020_0000 })
        .open(path)?;
    let meta = file.metadata()?;
    if meta.file_attributes() & 0x400 != 0
        || meta.is_dir() != directory
        || (!directory && (!meta.is_file() || meta.len() == 0 || meta.len() > max))
    {
        return Err(invalid());
    }
    Ok(file)
}

pub(super) struct StudioPackage {
    exe: PathBuf,
    folder: PathBuf,
    // Preserve the verified exact file generation and ancestor paths until the Host exits.
    _pinned: Vec<File>,
    app_local: Option<BTreeSet<String>>,
    identity: String,
    native_leaf: &'static str,
}
impl StudioPackage {
    pub(super) fn from_parent(pid: u32, hex: &str) -> io::Result<Self> {
        Self::verify_parent(pid, hex, false, false)
    }
    /// Native clipboard child must have the exact app-local native host as
    /// actual OS parent, and independently revalidate the full manifest.
    pub(super) fn from_native_parent(pid: u32, hex: &str) -> io::Result<Self> {
        Self::verify_parent(pid, hex, true, false)
    }
    pub(super) fn from_island_parent(pid: u32, hex: &str) -> io::Result<Self> {
        Self::verify_parent(pid, hex, false, true)
    }
    pub(super) fn identity(&self) -> &str {
        &self.identity
    }
    /// Duplicate existing verified File handles, preserving original pins;
    /// use at a safe setup boundary (not WndProc) before moving to a broker.
    pub(super) fn clipboard_broker_package(&self) -> io::Result<Self> {
        if self.app_local.is_none() {
            return Err(invalid());
        }
        let pins = self
            ._pinned
            .iter()
            .map(File::try_clone)
            .collect::<io::Result<Vec<_>>>()?;
        Ok(Self {
            exe: self.exe.clone(),
            folder: self.folder.clone(),
            _pinned: pins,
            app_local: self.app_local.clone(),
            identity: self.identity.clone(),
            native_leaf: self.native_leaf,
        })
    }
    fn verify_parent(pid: u32, hex: &str, native: bool, island: bool) -> io::Result<Self> {
        if pid == 0
            || hex.len() != 64
            || !hex
                .bytes()
                .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
        {
            return Err(invalid());
        }
        let tool = std::env::current_exe()?;
        let role = tool
            .parent()
            .and_then(Path::file_name)
            .and_then(|n| n.to_str())
            .ok_or_else(invalid)?;
        let native_leaf = if role.eq_ignore_ascii_case("island") && (native || island) {
            "island/nexora-host.exe"
        } else if role.eq_ignore_ascii_case("native-runtime") && !island {
            "native-runtime/nexora-host.exe"
        } else {
            return Err(invalid());
        };
        let folder = tool
            .parent()
            .and_then(Path::parent)
            .ok_or_else(invalid)?
            .to_owned();
        if !tool
            .file_name()
            .and_then(|x| x.to_str())
            .is_some_and(|n| n.eq_ignore_ascii_case("nexora-host.exe"))
            || !folder.is_absolute()
            || parent_pid()? != pid
        {
            return Err(invalid());
        }
        let exe = folder.join(FILES[0]);
        // SAFETY: only the validated current parent PID is opened, read-only plus wait access.
        let parent = Kernel::checked(unsafe { OpenProcess(0x0010_1000, 0, pid) })?;
        if !running_parent_image(&parent)?
            .to_string_lossy()
            .eq_ignore_ascii_case(&if native {
                tool.to_string_lossy()
            } else {
                exe.to_string_lossy()
            })
        {
            return Err(invalid());
        }
        // SAFETY: pinned handle denotes that same original parent. WAIT_TIMEOUT means live.
        if unsafe { WaitForSingleObject(parent.0, 0) } != 258 {
            return Err(invalid());
        }
        let mut chain: Vec<_> = folder
            .ancestors()
            .skip_while(|p| p.as_os_str().is_empty())
            .collect();
        if chain.len() > 64 {
            return Err(invalid());
        }
        chain.reverse();
        let mut pins = Vec::new();
        // Pin ancestors top-down before reading any launch target.
        for directory in chain {
            // Path roots remain stable while mounted; drive-root opening is not needed.
            if directory.parent().is_some() {
                pins.push(pin(directory, true, 0)?);
            }
        }
        let sha = Hash::open()?;
        let mut source_identity = Vec::with_capacity(192);
        for leaf in FILES {
            let file = pin(&folder.join(leaf), false, MAX_FILE)?;
            let mut contents = Vec::new();
            (&file).take(MAX_FILE + 1).read_to_end(&mut contents)?;
            if contents.len() as u64 > MAX_FILE {
                return Err(invalid());
            }
            source_identity.extend(sha.digest(&contents)?);
            pins.push(file);
        }
        let manifest = match pin(&folder.join(MANIFEST), false, MAX_MANIFEST) {
            Ok(file) => {
                let mut bytes = Vec::new();
                (&file).take(MAX_MANIFEST + 1).read_to_end(&mut bytes)?;
                if bytes.len() as u64 > MAX_MANIFEST {
                    return Err(invalid());
                }
                source_identity.extend(sha.digest(&bytes)?);
                pins.push(file);
                Some(bytes)
            }
            Err(e)
                if e.kind() == io::ErrorKind::NotFound
                    && !folder.join("hostfxr.dll").try_exists()? =>
            {
                None
            }
            Err(e) => return Err(e),
        };
        let result = sha.digest(&source_identity)?;
        for (i, chunk) in hex.as_bytes().as_chunks::<2>().0.iter().enumerate() {
            let digit = |b| if b <= b'9' { b - b'0' } else { b - b'a' + 10 };
            if result[i] != (digit(chunk[0]) << 4) + digit(chunk[1]) {
                return Err(invalid());
            }
        }
        let app_local = manifest
            .map(|bytes| pin_app_local(&folder, &sha, &bytes, &mut pins))
            .transpose()?;
        if (native || island)
            && !app_local
                .as_ref()
                .is_some_and(|leaves| leaves.contains(native_leaf))
        {
            return Err(invalid());
        }
        Ok(Self {
            exe,
            folder,
            _pinned: pins,
            app_local,
            identity: hex.to_owned(),
            native_leaf,
        })
    }

    pub(super) fn open_studio(&self, persistent: bool, isolated: bool) -> io::Result<Child> {
        self.open_exact(if isolated {
            Some("--desktop-studio-v19-qa")
        } else if persistent {
            Some("--runtime-v15-reopened")
        } else {
            None
        })
    }

    pub(super) fn qa_reopen(&self) -> io::Result<Child> {
        if self.app_local.is_none() {
            return Err(invalid());
        }
        self.open_exact(Some("--qa-v18-app-local-child"))
    }

    pub(super) fn desktop_available(&self) -> bool {
        self.app_local.is_some()
    }

    pub(super) fn desktop(&self, isolated: bool, diagnostic: bool) -> io::Result<Child> {
        if !self.desktop_available() {
            return Err(invalid());
        }
        self.open_exact(Some(if diagnostic {
            "--qa-v20-desktop-control-child"
        } else if isolated {
            "--desktop-worker-v19-qa"
        } else {
            "--desktop-worker-v19"
        }))
    }

    /// Dormant clipboard child launch boundary. Only the immutable borrow
    /// obtained from an explicitly opted-in, active History can reach this
    /// fixed-path probe launcher; no public Runtime route calls it.
    ///
    /// This probe does NOT capture. Product main has no handler for the fixed
    /// probe flag yet; the hosted package fixture exercises the exact package
    /// validator and fixed launcher with a harmless handshake-only child.
    #[allow(dead_code)]
    pub(super) fn clipboard_native_probe(
        &self,
        permit: &crate::island_model::clipboard::LaunchPermit<'_>,
    ) -> io::Result<Child> {
        self.clipboard_native_launch(permit, false)
    }
    pub(super) fn clipboard_worker(
        &self,
        permit: &crate::island_model::clipboard::LaunchPermit<'_>,
    ) -> io::Result<Child> {
        self.clipboard_native_launch(permit, true)
    }
    fn clipboard_native_launch(
        &self,
        permit: &crate::island_model::clipboard::LaunchPermit<'_>,
        worker: bool,
    ) -> io::Result<Child> {
        let expected = self.app_local.as_ref().ok_or_else(invalid)?;
        if !expected.contains(self.native_leaf) || permit.epoch() == 0 || permit.allow().is_empty()
        {
            return Err(invalid());
        }
        verify_app_local_tree(&self.folder, expected)?;
        let image = self
            .native_leaf
            .split('/')
            .fold(self.folder.clone(), |path, part| path.join(part));
        if !std::env::current_exe()?
            .to_string_lossy()
            .eq_ignore_ascii_case(&image.to_string_lossy())
        {
            return Err(invalid());
        }
        // The exact manifest leaf and ancestors remain pinned by self; the
        // caller must retain this package through the whole owned worker life.
        let mut command = Command::new(image);
        command
            .current_dir(&self.folder)
            .arg(if worker {
                "--owned-clipboard-worker-v1"
            } else {
                "--owned-clipboard-probe-v1"
            })
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null())
            .creation_flags(0x0800_0000);
        for (name, _) in std::env::vars_os() {
            let n = name.to_string_lossy().to_ascii_uppercase();
            if n.starts_with("DOTNET_")
                || n.starts_with("COREHOST_")
                || n.starts_with("COMPLUS_")
                || n.starts_with("CORECLR_")
                || n.starts_with("COR_")
            {
                command.env_remove(name);
            }
        }
        // MUST assign exact returned child to private owned job before sending
        // any frame. It accepts only inherited stdio in the fixture, no payload.
        command.spawn()
    }

    fn open_exact(&self, reason: Option<&str>) -> io::Result<Child> {
        // No rehash needed: verified leaves stay held with sharing limited to readers.
        // Rechecking the closed tree prevents treating new unmanifested modules as part of the package.
        if let Some(expected) = &self.app_local {
            verify_app_local_tree(&self.folder, expected)?;
        }
        let mut command = Command::new(&self.exe);
        command
            .current_dir(&self.folder)
            .stdin(
                if matches!(
                    reason,
                    Some(
                        "--desktop-worker-v19"
                            | "--desktop-worker-v19-qa"
                            | "--qa-v20-desktop-control-child"
                    )
                ) || (reason == Some("--runtime-v15-reopened") && self.app_local.is_some())
                {
                    Stdio::piped()
                } else {
                    Stdio::null()
                },
            )
            .stdout(
                if matches!(
                    reason,
                    Some(
                        "--desktop-worker-v19"
                            | "--desktop-worker-v19-qa"
                            | "--qa-v20-desktop-control-child"
                    )
                ) {
                    Stdio::piped()
                } else {
                    Stdio::null()
                },
            )
            .stderr(Stdio::null())
            .creation_flags(0x0800_0000);
        // No instructions from the pipe, caller, registry or terminal; remove runtime
        // override/profiling variables before opening this fixed package.
        for (name, _) in std::env::vars_os() {
            let n = name.to_string_lossy().to_ascii_uppercase();
            if n.starts_with("DOTNET_")
                || n.starts_with("COREHOST_")
                || n.starts_with("COMPLUS_")
                || n.starts_with("CORECLR_")
                || n.starts_with("COR_")
            {
                command.env_remove(name);
            }
        }
        // Fixed launch reason, never arguments supplied by the named protocol.
        if let Some(reason) = reason {
            command.arg(reason);
        }
        command.spawn()
    }
}

fn hex_digest(raw: &str) -> Option<[u8; 32]> {
    if raw.len() != 64
        || !raw
            .bytes()
            .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
    {
        return None;
    }
    let val = |b| if b <= b'9' { b - b'0' } else { b - b'a' + 10 };
    let mut result = [0; 32];
    for (out, pair) in result.iter_mut().zip(raw.as_bytes().as_chunks::<2>().0) {
        *out = (val(pair[0]) << 4) + val(pair[1]);
    }
    Some(result)
}

fn allowed_leaf(path: &str) -> bool {
    path.len() <= 240
        && path.split('/').all(|part| {
            let stem = part.split('.').next().unwrap_or("").to_ascii_uppercase();
            !part.is_empty()
                && part.len() <= 100
                && !part.starts_with('.')
                && !part.ends_with('.')
                && part
                    .bytes()
                    .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'_' | b'-' | b'.'))
                && !matches!(stem.as_str(), "CON" | "NUL" | "PRN" | "AUX")
                && !(stem.len() == 4
                    && (stem.starts_with("COM") || stem.starts_with("LPT"))
                    && stem.as_bytes()[3].is_ascii_digit())
        })
}

fn verify_app_local_tree(folder: &Path, leaves: &BTreeSet<String>) -> io::Result<()> {
    let mut dirs = BTreeSet::new();
    for file in leaves {
        for (i, _) in file.match_indices('/') {
            dirs.insert(&file[..i]);
        }
    }
    // Stop immediately at an out-of-scope entry; no unbounded recursion.
    let mut queue = vec![(String::new(), folder.to_owned())];
    let mut found = 0;
    while let Some((relative, directory)) = queue.pop() {
        for e in directory.read_dir()? {
            let item = e?;
            let component = item.file_name().into_string().map_err(|_| invalid())?;
            if !allowed_leaf(&component) || component.contains('/') {
                return Err(invalid());
            }
            let name = if relative.is_empty() {
                component
            } else {
                format!("{relative}/{component}")
            };
            let kind = item.file_type()?;
            if item.metadata()?.file_attributes() & 0x400 != 0 {
                return Err(invalid());
            }
            if kind.is_dir() {
                if !dirs.remove(name.as_str()) {
                    return Err(invalid());
                }
                queue.push((name, item.path()));
            } else if kind.is_file() && leaves.contains(&name) {
                found += 1;
            } else {
                return Err(invalid());
            }
        }
    }
    if found != leaves.len() || !dirs.is_empty() {
        return Err(invalid());
    }
    Ok(())
}

fn pin_app_local(
    folder: &Path,
    sha: &Hash,
    manifest: &[u8],
    pins: &mut Vec<File>,
) -> io::Result<BTreeSet<String>> {
    let manifest = std::str::from_utf8(manifest).map_err(|_| invalid())?;
    if !manifest.ends_with('\n') {
        return Err(invalid());
    }
    let mut lines = manifest.split_terminator('\n');
    if lines.next() != Some("NEXORA-APP-LOCAL-V1") {
        return Err(invalid());
    }
    let mut leaves: BTreeSet<String> = FILES
        .into_iter()
        .chain([MANIFEST])
        .map(str::to_owned)
        .collect();
    let mut case: HashSet<_> = leaves
        .iter()
        .map(|name| name.to_ascii_lowercase())
        .collect();
    let mut entries = Vec::new();
    let mut previous = "";
    for line in lines {
        let (token, file) = line.split_once("  ").ok_or_else(invalid)?;
        let expected = hex_digest(token).ok_or_else(invalid)?;
        if !allowed_leaf(file)
            || !case.insert(file.to_ascii_lowercase())
            || file <= previous
            || entries.len() >= MAX_LEAVES
        {
            return Err(invalid());
        }
        previous = file;
        leaves.insert(file.to_owned());
        entries.push((file, expected));
    }
    if ![
        "hostfxr.dll",
        "hostpolicy.dll",
        "coreclr.dll",
        "PresentationFramework.dll",
        "native-runtime/nexora-host.exe",
    ]
    .into_iter()
    .all(|file| leaves.contains(file))
    {
        return Err(invalid());
    }
    let mut directories = HashSet::new();
    for (relative, _) in &entries {
        for (at, _) in relative.match_indices('/') {
            let dir = &relative[..at];
            if directories.insert(dir) {
                if directories.len() > 128 || dir.matches('/').count() >= 4 {
                    return Err(invalid());
                }
                pins.push(pin(&folder.join(dir), true, 0)?);
            }
        }
    }
    verify_app_local_tree(folder, &leaves)?;
    let mut total = 0u64;
    let mut buffer = Vec::new();
    for (relative, expected) in entries {
        let file = pin(&folder.join(relative), false, MAX_APP_LOCAL_FILE)?;
        buffer.clear();
        (&file)
            .take(MAX_APP_LOCAL_FILE + 1)
            .read_to_end(&mut buffer)?;
        total += buffer.len() as u64;
        if total > MAX_TOTAL
            || buffer.len() as u64 > MAX_APP_LOCAL_FILE
            || sha.digest(&buffer)? != expected
        {
            return Err(invalid());
        }
        pins.push(file);
    }
    verify_app_local_tree(folder, &leaves)?;
    Ok(leaves)
}
