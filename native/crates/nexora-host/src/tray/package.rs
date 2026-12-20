//! Constrain tray launch to the already-running Studio's verified package.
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
fn parent_pid() -> io::Result<u32> {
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
fn pin(path: &Path, directory: bool) -> io::Result<File> {
    let file = OpenOptions::new()
        .read(true)
        .access_mode(if directory { 0x80 } else { 0x8000_0000 })
        .share_mode(if directory { 3 } else { 1 })
        .custom_flags(if directory { 0x0220_0000 } else { 0x0020_0000 })
        .open(path)?;
    let meta = file.metadata()?;
    if meta.file_attributes() & 0x400 != 0
        || meta.is_dir() != directory
        || (!directory && (!meta.is_file() || meta.len() == 0 || meta.len() > MAX_FILE))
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
}
impl StudioPackage {
    pub(super) fn from_parent(pid: u32, hex: &str) -> io::Result<Self> {
        if pid == 0
            || hex.len() != 64
            || !hex
                .bytes()
                .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
        {
            return Err(invalid());
        }
        let tool = std::env::current_exe()?;
        let folder = tool
            .parent()
            .filter(|p| {
                p.file_name()
                    .and_then(|n| n.to_str())
                    .is_some_and(|n| n.eq_ignore_ascii_case("native-runtime"))
            })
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
            .eq_ignore_ascii_case(&exe.to_string_lossy())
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
                pins.push(pin(directory, true)?);
            }
        }
        let sha = Hash::open()?;
        let mut source_identity = [0; 160];
        for (index, leaf) in FILES.iter().enumerate() {
            let file = pin(&folder.join(leaf), false)?;
            let mut contents = Vec::new();
            (&file).take(MAX_FILE + 1).read_to_end(&mut contents)?;
            if contents.len() as u64 > MAX_FILE {
                return Err(invalid());
            }
            source_identity[32 * index..32 * (index + 1)].copy_from_slice(&sha.digest(&contents)?);
            pins.push(file);
        }
        let result = sha.digest(&source_identity)?;
        for (i, chunk) in hex.as_bytes().as_chunks::<2>().0.iter().enumerate() {
            let digit = |b| if b <= b'9' { b - b'0' } else { b - b'a' + 10 };
            if result[i] != (digit(chunk[0]) << 4) + digit(chunk[1]) {
                return Err(invalid());
            }
        }
        Ok(Self {
            exe,
            folder,
            _pinned: pins,
        })
    }

    pub(super) fn open_studio(&self, persistent: bool) -> io::Result<Child> {
        let mut command = Command::new(&self.exe);
        command
            .current_dir(&self.folder)
            .stdin(Stdio::null())
            .stdout(Stdio::null())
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
        if persistent {
            // Fixed launch reason, never arguments supplied by the named protocol.
            command.arg("--runtime-v15-reopened");
        }
        command.spawn()
    }
}
