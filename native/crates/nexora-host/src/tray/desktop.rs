//! An explicitly started, verified app-local desktop child. No command strings, paths,
//! restart timer, shell, system service or executable supplied through the named protocol.
use super::package::StudioPackage;
use std::ffi::c_void;
use std::io::{self, Write};
use std::os::windows::io::AsRawHandle;
use std::process::Child;
use std::ptr::{null, null_mut};

type Raw = *mut c_void;
#[repr(C)]
#[derive(Default)]
struct BasicLimits {
    process_time: i64,
    job_time: i64,
    flags: u32,
    min_working_set: usize,
    max_working_set: usize,
    active_processes: u32,
    affinity: usize,
    priority: u32,
    scheduling: u32,
}
#[repr(C)]
#[derive(Default)]
struct ExtendedLimits {
    basic: BasicLimits,
    io_counters: [u64; 6],
    process_memory_limit: usize,
    job_memory_limit: usize,
    peak_process_memory: usize,
    peak_job_memory: usize,
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn CreateJobObjectW(attributes: Raw, name: *const u16) -> Raw;
    fn SetInformationJobObject(job: Raw, class: i32, info: *const ExtendedLimits, size: u32)
    -> i32;
    fn AssignProcessToJobObject(job: Raw, process: Raw) -> i32;
    fn WaitForSingleObject(handle: Raw, timeout: u32) -> u32;
    fn CloseHandle(handle: Raw) -> i32;
}
struct Job(Raw);
impl Job {
    fn new() -> io::Result<Self> {
        if size_of::<ExtendedLimits>() != 144 || std::mem::offset_of!(BasicLimits, flags) != 16 {
            return Err(io::ErrorKind::Unsupported.into());
        }
        // SAFETY: unnamed, non-inheritable kernel object; private to this owner.
        let raw = unsafe { CreateJobObjectW(null_mut(), null()) };
        if raw.is_null() {
            return Err(io::Error::last_os_error());
        }
        let job = Self(raw);
        let mut limits = ExtendedLimits::default();
        limits.basic.flags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        // SAFETY: class 9 expects this initialized x64 JOBOBJECT_EXTENDED_LIMIT_INFORMATION.
        if unsafe { SetInformationJobObject(raw, 9, &limits, size_of::<ExtendedLimits>() as u32) }
            == 0
        {
            return Err(io::Error::last_os_error());
        }
        Ok(job)
    }
}
impl Drop for Job {
    fn drop(&mut self) {
        // SAFETY: only this RAII owner holds the non-inheritable job handle.
        unsafe { CloseHandle(self.0) };
    }
}

pub(super) struct Owned {
    child: Child,
    _job: Job,
    sent: u16,
}
impl Owned {
    pub(super) fn start(package: &StudioPackage, isolated: bool) -> io::Result<Self> {
        let job = Job::new()?;
        let mut child = package.desktop(isolated)?;
        // No app settings may be read or applied by child until the start byte is sent AFTER assignment.
        // SAFETY: both handles are live and owned here. Only this just-created process is assigned.
        if unsafe { AssignProcessToJobObject(job.0, child.as_raw_handle()) } == 0 {
            let error = io::Error::last_os_error();
            drop(child.stdin.take()); // child sees EOF and rejects startup
            let _ = child.kill();
            return Err(error);
        }
        let mut owned = Self {
            child,
            _job: job,
            sent: 0,
        };
        owned
            .child
            .stdin
            .as_mut()
            .ok_or(io::ErrorKind::BrokenPipe)?
            .write_all(&[0x19])?;
        Ok(owned)
    }
    pub(super) fn finished(&mut self) -> bool {
        matches!(self.child.try_wait(), Ok(Some(_)))
    }
    pub(super) fn command(&mut self, byte: u8) {
        // Even a frozen worker can never fill its stdin: fewer than 65 total host bytes
        // per generation, below the private Windows pipe quota. At the bound close for
        // orderly reconfiguration; an explicit fresh start is required.
        if self.sent >= 63 || !matches!(byte, 1..=6) {
            self.close_input();
            return;
        }
        if let Some(writer) = self.child.stdin.as_mut() {
            self.sent += 1;
            if writer.write_all(&[byte]).is_err() {
                self.close_input();
            }
        }
    }
    pub(super) fn stopping(&self) -> bool {
        self.child.stdin.is_none()
    }
    pub(super) fn close_input(&mut self) {
        drop(self.child.stdin.take());
    }
}
impl Drop for Owned {
    fn drop(&mut self) {
        self.close_input();
        if self.finished() {
            return;
        }
        // One bounded, event-driven wait, not polling. Graceful cleanup of windows and
        // GPU resources first; on a hung process closing our dedicated job is the fallback.
        // SAFETY: wait only for this retained original child's handle.
        unsafe { WaitForSingleObject(self.child.as_raw_handle(), 1200) };
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn windows_job_layout_and_ownership() {
        assert_eq!(size_of::<ExtendedLimits>(), 144);
        assert!(Job::new().is_ok());
    }
}
