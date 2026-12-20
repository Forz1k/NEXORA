use crate::{Memory, ProcessSample, RawSample, SystemCpu, TICKS_PER_SECOND};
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
    RawSample {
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
    }
}
