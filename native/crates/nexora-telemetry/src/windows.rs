use crate::{
    Memory, ProcessSample, RawSample, RuntimeCounters, RuntimeSnapshot, SystemCpu, TICKS_PER_SECOND,
};
use std::ffi::c_void;
use std::mem::size_of;
use std::sync::OnceLock;

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct FileTime {
    low: u32,
    high: u32,
}
impl FileTime {
    fn ticks(self) -> u64 {
        (u64::from(self.high) << 32) | u64::from(self.low)
    }
}

#[repr(C)]
#[derive(Default)]
struct MemoryStatus {
    length: u32,
    load: u32,
    physical: u64,
    available_physical: u64,
    pagefile: u64,
    available_pagefile: u64,
    virtual_bytes: u64,
    available_virtual: u64,
    available_extended_virtual: u64,
}

#[repr(C)]
#[derive(Default)]
struct ProcessMemoryEx {
    length: u32,
    faults: u32,
    peak_working_set: usize,
    working_set: usize,
    peak_quota_paged_pool: usize,
    quota_paged_pool: usize,
    peak_quota_nonpaged_pool: usize,
    quota_nonpaged_pool: usize,
    pagefile: usize,
    peak_pagefile: usize,
    private_usage: usize,
}

// Win32 PERFORMANCE_INFORMATION (psapi.h), counters in pages until converted below.
#[repr(C)]
#[derive(Default)]
struct PerformanceInformation {
    length: u32,
    commit_total: usize,
    commit_limit: usize,
    commit_peak: usize,
    physical_total: usize,
    physical_available: usize,
    system_cache: usize,
    kernel_total: usize,
    kernel_paged: usize,
    kernel_nonpaged: usize,
    page_size: usize,
    handle_count: u32,
    process_count: u32,
    thread_count: u32,
}

#[repr(C)]
#[derive(Default)]
struct IoCounters {
    read_operations: u64,
    write_operations: u64,
    other_operations: u64,
    read_bytes: u64,
    write_bytes: u64,
    other_bytes: u64,
}

const _: () = {
    assert!(size_of::<FileTime>() == 8);
    assert!(size_of::<MemoryStatus>() == 64);
    assert!(size_of::<ProcessMemoryEx>() == 8 + 9 * size_of::<usize>());
    assert!(size_of::<IoCounters>() == 48);
    assert!(
        size_of::<PerformanceInformation>() == 56 || size_of::<PerformanceInformation>() == 104
    );
    assert!(std::mem::offset_of!(PerformanceInformation, commit_total) == size_of::<usize>());
};

#[link(name = "kernel32")]
extern "system" {
    fn GetCurrentProcess() -> *mut c_void;
    fn GetActiveProcessorGroupCount() -> u16;
    fn GetActiveProcessorCount(group: u16) -> u32;
    fn GetSystemTimes(idle: *mut FileTime, kernel: *mut FileTime, user: *mut FileTime) -> i32;
    fn GlobalMemoryStatusEx(stats: *mut MemoryStatus) -> i32;
    fn GetProcessTimes(
        handle: *mut c_void,
        created: *mut FileTime,
        exited: *mut FileTime,
        kernel: *mut FileTime,
        user: *mut FileTime,
    ) -> i32;
    fn K32GetProcessMemoryInfo(handle: *mut c_void, mem: *mut ProcessMemoryEx, size: u32) -> i32;
    fn GetProcessHandleCount(handle: *mut c_void, handle_count: *mut u32) -> i32;
    fn K32GetPerformanceInfo(stats: *mut PerformanceInformation, size: u32) -> i32;
    fn GetTickCount64() -> u64;
    fn GetProcessIoCounters(handle: *mut c_void, counters: *mut IoCounters) -> i32;
    fn QueryPerformanceCounter(ticks: *mut i64) -> i32;
    fn QueryPerformanceFrequency(frequency: *mut i64) -> i32;
}

fn time_now() -> u64 {
    static FREQUENCY: OnceLock<Option<u64>> = OnceLock::new();
    let freq = FREQUENCY.get_or_init(|| {
        let mut result = 0i64;
        // SAFETY: pointer to an initialized Windows LARGE_INTEGER-compatible scalar.
        let ok = unsafe { QueryPerformanceFrequency(&mut result) };
        (ok != 0 && result > 0).then_some(result as u64)
    });
    let Some(freq) = freq else {
        return 0;
    };
    let mut ticks = 0i64;
    // SAFETY: output address is valid for one LARGE_INTEGER.
    let ok = unsafe { QueryPerformanceCounter(&mut ticks) };
    if ok == 0 || ticks <= 0 {
        return 0;
    }
    (ticks as u128 * u128::from(TICKS_PER_SECOND) / u128::from(*freq))
        .try_into()
        .unwrap_or(0)
}

pub(crate) fn sample() -> RawSample {
    collect(false).sample
}

pub(crate) fn runtime_snapshot() -> RuntimeSnapshot {
    collect(true)
}

fn collect(extended: bool) -> RuntimeSnapshot {
    let started = time_now();
    let mut physical = MemoryStatus {
        length: size_of::<MemoryStatus>() as u32,
        ..MemoryStatus::default()
    };
    let mut pm = ProcessMemoryEx {
        length: size_of::<ProcessMemoryEx>() as u32,
        ..ProcessMemoryEx::default()
    };
    let mut io = IoCounters::default();
    let (mut idle, mut kernel, mut user) = (
        FileTime::default(),
        FileTime::default(),
        FileTime::default(),
    );
    let (mut creation, mut exit, mut self_kernel, mut self_user) = (
        FileTime::default(),
        FileTime::default(),
        FileTime::default(),
        FileTime::default(),
    );
    // SAFETY: each output buffer is live, exclusive and has the documented native layout
    // and length; GetCurrentProcess returns a borrowed pseudohandle used only by read APIs.
    let (logical_processors, system_ok, memory_ok, own_cpu_ok, own_memory_ok, io_ok) = unsafe {
        // GetSystemTimes is not necessarily global on a multi-group host. Do not mix
        // group-limited SystemTimes with a process possibly scheduled across groups.
        let count = if GetActiveProcessorGroupCount() == 1 {
            GetActiveProcessorCount(0)
        } else {
            0
        };
        let handle = GetCurrentProcess();
        (
            count,
            count > 0 && GetSystemTimes(&mut idle, &mut kernel, &mut user) != 0,
            GlobalMemoryStatusEx(&mut physical) != 0,
            GetProcessTimes(
                handle,
                &mut creation,
                &mut exit,
                &mut self_kernel,
                &mut self_user,
            ) != 0,
            K32GetProcessMemoryInfo(handle, &mut pm, size_of::<ProcessMemoryEx>() as u32) != 0,
            GetProcessIoCounters(handle, &mut io) != 0,
        )
    };
    let ended = time_now();
    // Reject slow/incoherent acquisitions instead of inventing a rate from distant counters.
    let timestamp = if started != 0 {
        ended
            .checked_sub(started)
            .filter(|n| *n <= TICKS_PER_SECOND / 10)
            .map_or(0, |dt| started + dt / 2)
    } else {
        0
    };
    let sample = RawSample {
        monotonic_100ns: timestamp,
        logical_processors,
        system_cpu: (system_ok && idle.ticks() <= kernel.ticks()).then_some(SystemCpu {
            idle_100ns: idle.ticks(),
            kernel_100ns: kernel.ticks(),
            user_100ns: user.ticks(),
        }),
        memory: (memory_ok
            && physical.physical > 0
            && physical.available_physical <= physical.physical)
            .then_some(Memory {
                physical_total_bytes: physical.physical,
                physical_available_bytes: physical.available_physical,
            }),
        process: ProcessSample {
            cpu_100ns: if own_cpu_ok {
                self_kernel.ticks().checked_add(self_user.ticks())
            } else {
                None
            },
            working_set_bytes: own_memory_ok.then_some(pm.working_set as u64),
            private_bytes: own_memory_ok.then_some(pm.private_usage as u64),
            read_transfer_bytes: io_ok.then_some(io.read_bytes),
            write_transfer_bytes: io_ok.then_some(io.write_bytes),
        },
    };
    let counters = if extended {
        runtime_counters(own_memory_ok.then_some(pm.peak_working_set as u64))
    } else {
        RuntimeCounters::default()
    };
    RuntimeSnapshot { sample, counters }
}

fn runtime_counters(own_peak_working_set_bytes: Option<u64>) -> RuntimeCounters {
    let len = size_of::<PerformanceInformation>() as u32;
    let mut info = PerformanceInformation {
        length: len,
        ..PerformanceInformation::default()
    };
    let mut handles = 0u32;
    // SAFETY: the initialized PERFORMANCE_INFORMATION buffer and a u32 out-pointer
    // have the documented sizes and are exclusive for the duration of these calls.
    // GetCurrentProcess gives a borrowed pseudohandle and GetTickCount64 has no arguments.
    let (info_ok, handles_ok, uptime) = unsafe {
        (
            K32GetPerformanceInfo(&mut info, len) != 0,
            GetProcessHandleCount(GetCurrentProcess(), &mut handles) != 0,
            GetTickCount64(),
        )
    };
    let pages_to_bytes = |pages: usize| {
        if info_ok && info.page_size != 0 {
            (pages as u64).checked_mul(info.page_size as u64)
        } else {
            None
        }
    };
    RuntimeCounters {
        uptime_millis: Some(uptime),
        system_commit_bytes: pages_to_bytes(info.commit_total),
        system_commit_limit_bytes: pages_to_bytes(info.commit_limit),
        system_process_count: info_ok.then_some(info.process_count),
        system_thread_count: info_ok.then_some(info.thread_count),
        own_handle_count: handles_ok.then_some(handles),
        own_peak_working_set_bytes,
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn native_runtime_counters_are_reads_from_this_process_and_host() {
        let first = super::runtime_snapshot();
        let second = super::runtime_snapshot();
        let t = second.counters;
        assert!(t.uptime_millis.unwrap() >= first.counters.uptime_millis.unwrap());
        assert!(t.system_commit_bytes.unwrap() > 0);
        assert!(t.system_commit_limit_bytes.unwrap() > 0);
        assert!(t.system_process_count.unwrap() > 0);
        assert!(t.system_thread_count.unwrap() >= t.system_process_count.unwrap());
        assert!(t.own_handle_count.is_some());
        assert!(
            t.own_peak_working_set_bytes.unwrap()
                >= second.sample.process.working_set_bytes.unwrap()
        );
    }
}
