//! Optional, read-only snapshot of Windows and the calling NEXORA process.
//! No process enumeration, object-path discovery, private data, registry changes,
//! settings writes, background threads, network traffic, or polling inside this crate.
#![deny(unsafe_op_in_unsafe_fn)]

mod broker;
pub use broker::{runtime_snapshot_shared, sample_shared};
mod gpu;
pub use gpu::{hardware_gpu_snapshot, HardwareGpuSnapshot};
mod network;
pub use network::{
    interface_network_rates, interface_network_sample, interface_network_status, local_link_status,
    InterfaceNetworkRates, InterfaceNetworkSample, InterfaceNetworkStatus, LocalLinkState,
    LocalLinks,
};

#[cfg(windows)]
mod windows;

const TICKS_PER_SECOND: u64 = 10_000_000;
const MIN_PROCESS_CPU: u64 = TICKS_PER_SECOND / 4;
const MIN_SYSTEM_CPU: u64 = TICKS_PER_SECOND / 2;
const MAX_CPU: u64 = 8 * TICKS_PER_SECOND;
const MAX_IO: u64 = 30 * TICKS_PER_SECOND;
const BASIS: u128 = 10_000;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct SystemCpu {
    pub idle_100ns: u64,
    /// Kernel CPU time already includes idle.
    pub kernel_100ns: u64,
    pub user_100ns: u64,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Memory {
    pub physical_total_bytes: u64,
    pub physical_available_bytes: u64,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct ProcessSample {
    pub cpu_100ns: Option<u64>,
    pub working_set_bytes: Option<u64>,
    pub private_bytes: Option<u64>,
    /// Cumulative transfers; not a physical disk or network-only counter.
    pub read_transfer_bytes: Option<u64>,
    pub write_transfer_bytes: Option<u64>,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct RawSample {
    /// QPC converted to 100ns ticks. Zero means no reliable rate timestamp.
    pub monotonic_100ns: u64,
    /// Active logical processors in the Windows group being sampled; zero denotes unknown.
    pub logical_processors: u32,
    pub system_cpu: Option<SystemCpu>,
    pub memory: Option<Memory>,
    pub process: ProcessSample,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct CpuRates {
    /// 100 basis points = 1%. Aggregate busy fraction (idle is part of kernel).
    pub system_basis_points: Option<u32>,
    /// Share of visible group capacity, not percentage of one core.
    pub process_basis_points: Option<u32>,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct IoRates {
    pub read_bytes_per_second: Option<u64>,
    pub write_bytes_per_second: Option<u64>,
}

/// Additional read-only runtime metrics. Unavailable readings are `None`.
/// The system process/thread counts are machine-wide, not counts for NEXORA.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct RuntimeCounters {
    /// Time since Windows boot (milliseconds), not calling process age.
    pub uptime_millis: Option<u64>,
    pub system_commit_bytes: Option<u64>,
    pub system_commit_limit_bytes: Option<u64>,
    pub system_process_count: Option<u32>,
    pub system_thread_count: Option<u32>,
    pub own_handle_count: Option<u32>,
    /// Peak since this process started, not the current working set.
    pub own_peak_working_set_bytes: Option<u64>,
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct RuntimeSnapshot {
    pub sample: RawSample,
    pub counters: RuntimeCounters,
}

/// Returns the same on-demand cached sample consumed by `runtime_snapshot_shared`.
pub fn runtime_counters() -> RuntimeCounters {
    runtime_snapshot_shared().counters
}

/// Direct combined acquisition without the broker, for bounded QA only.
pub fn runtime_snapshot() -> RuntimeSnapshot {
    #[cfg(windows)]
    return windows::runtime_snapshot();
    #[cfg(not(windows))]
    RuntimeSnapshot::default()
}

/// Returns absent fields for unavailable counters; never creates a synthetic zero reading.
pub fn sample() -> RawSample {
    #[cfg(windows)]
    return windows::sample();
    #[cfg(not(windows))]
    RawSample::default()
}

fn interval(previous: &RawSample, current: &RawSample, min: u64, max: u64) -> Option<u64> {
    if previous.monotonic_100ns == 0 {
        return None;
    }
    current
        .monotonic_100ns
        .checked_sub(previous.monotonic_100ns)
        .filter(|n| (min..=max).contains(n))
}

fn system_between(before: SystemCpu, after: SystemCpu) -> Option<u32> {
    let idle = after.idle_100ns.checked_sub(before.idle_100ns)?;
    let kernel = after.kernel_100ns.checked_sub(before.kernel_100ns)?;
    let user = after.user_100ns.checked_sub(before.user_100ns)?;
    let busy = u128::from(kernel.checked_sub(idle)?) + u128::from(user);
    let total = u128::from(kernel) + u128::from(user);
    if total == 0 {
        return None;
    }
    Some((busy * BASIS / total) as u32)
}

fn process_between(before: &RawSample, after: &RawSample, ticks: u64) -> Option<u32> {
    if before.logical_processors == 0 || before.logical_processors != after.logical_processors {
        return None;
    }
    let busy = u128::from(
        after
            .process
            .cpu_100ns?
            .checked_sub(before.process.cpu_100ns?)?,
    );
    let total = u128::from(ticks) * u128::from(after.logical_processors);
    // Sampling skew just above 100% should behave like the existing managed collector.
    Some((busy * BASIS / total).min(BASIS) as u32)
}

/// Pair snapshots from the same NEXORA process. First/stale/reset/corrupt counters are absent.
pub fn cpu_rates(previous: &RawSample, current: &RawSample) -> CpuRates {
    let mut result = CpuRates::default();
    if let Some(ticks) = interval(previous, current, MIN_PROCESS_CPU, MAX_CPU) {
        result.process_basis_points = process_between(previous, current, ticks);
    }
    if interval(previous, current, MIN_SYSTEM_CPU, MAX_CPU).is_some()
        && previous.logical_processors != 0
        && previous.logical_processors == current.logical_processors
    {
        if let (Some(a), Some(b)) = (previous.system_cpu, current.system_cpu) {
            result.system_basis_points = system_between(a, b);
        }
    }
    result
}

fn transfer(before: Option<u64>, after: Option<u64>, ticks: u64) -> Option<u64> {
    let count = u128::from(after?.checked_sub(before?)?);
    (count * u128::from(TICKS_PER_SECOND) / u128::from(ticks))
        .try_into()
        .ok()
}

pub fn process_io_rates(previous: &RawSample, current: &RawSample) -> IoRates {
    match interval(previous, current, MIN_SYSTEM_CPU, MAX_IO) {
        Some(ticks) => IoRates {
            read_bytes_per_second: transfer(
                previous.process.read_transfer_bytes,
                current.process.read_transfer_bytes,
                ticks,
            ),
            write_bytes_per_second: transfer(
                previous.process.write_transfer_bytes,
                current.process.write_transfer_bytes,
                ticks,
            ),
        },
        None => IoRates::default(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn raw(time: u64, cpus: u32, cpu: (u64, u64, u64, u64), io: (u64, u64)) -> RawSample {
        RawSample {
            monotonic_100ns: time,
            logical_processors: cpus,
            system_cpu: Some(SystemCpu {
                idle_100ns: cpu.0,
                kernel_100ns: cpu.1,
                user_100ns: cpu.2,
            }),
            process: ProcessSample {
                cpu_100ns: Some(cpu.3),
                read_transfer_bytes: Some(io.0),
                write_transfer_bytes: Some(io.1),
                ..ProcessSample::default()
            },
            ..RawSample::default()
        }
    }
    #[test]
    fn cpu_system_subtracts_idle_and_normalizes_process_capacity() {
        let a = raw(10_000_000, 4, (60, 75, 12, 4), (0, 0));
        let b = raw(20_000_000, 4, (120, 166, 21, 10_000_004), (0, 0));
        assert_eq!(
            cpu_rates(&a, &b),
            CpuRates {
                system_basis_points: Some(4000),
                process_basis_points: Some(2500)
            }
        );
    }
    #[test]
    fn all_idle_is_real_zero_but_unchanged_counter_is_absent() {
        let a = raw(10_000_000, 4, (60, 75, 12, 4), (0, 0));
        let b = raw(20_000_000, 4, (80, 95, 12, 4), (0, 0));
        let c = RawSample {
            monotonic_100ns: 30_000_000,
            ..b
        };
        assert_eq!(cpu_rates(&a, &b).system_basis_points, Some(0));
        assert_eq!(cpu_rates(&b, &c).system_basis_points, None);
        assert_eq!(cpu_rates(&b, &c).process_basis_points, Some(0));
    }
    #[test]
    fn clock_reset_first_sample_and_stale_sample_are_not_readings() {
        let b = raw(20_000_000, 4, (120, 166, 21, 10_000_004), (100, 8));
        for time in [0, 20_000_000, 19_999_999, 20_000_001, 400_000_001] {
            let other = RawSample {
                monotonic_100ns: time,
                ..b
            };
            assert_eq!(cpu_rates(&b, &other), CpuRates::default());
            assert_eq!(process_io_rates(&b, &other), IoRates::default());
        }
        let a = RawSample {
            monotonic_100ns: 0,
            ..b
        };
        assert_eq!(cpu_rates(&a, &b), CpuRates::default());
        assert_eq!(process_io_rates(&a, &b), IoRates::default());
    }
    #[test]
    fn cpu_topology_change_invalidates_capacity() {
        let a = raw(10_000_000, 4, (60, 75, 12, 4), (0, 0));
        let b = raw(20_000_000, 8, (120, 166, 21, 10_000_004), (0, 0));
        assert_eq!(cpu_rates(&a, &b), CpuRates::default());
    }
    #[test]
    fn invalid_system_delta_does_not_discard_own_cpu() {
        let a = raw(10_000_000, 2, (60, 75, 12, 40), (0, 0));
        let b = raw(20_000_000, 2, (120, 125, 21, 10_000_040), (0, 0));
        assert_eq!(
            cpu_rates(&a, &b),
            CpuRates {
                system_basis_points: None,
                process_basis_points: Some(5000)
            }
        );
    }
    #[test]
    fn transfer_uses_elapsed_and_preserves_a_valid_zero_direction() {
        let a = raw(10_000_000, 2, (0, 0, 0, 0), (100, 100));
        let b = raw(15_000_000, 2, (0, 0, 0, 0), (220, 100));
        assert_eq!(
            process_io_rates(&a, &b),
            IoRates {
                read_bytes_per_second: Some(240),
                write_bytes_per_second: Some(0)
            }
        );
        let reset = raw(20_000_000, 2, (0, 0, 0, 0), (10, 102));
        assert_eq!(
            process_io_rates(&b, &reset),
            IoRates {
                read_bytes_per_second: None,
                write_bytes_per_second: Some(4)
            }
        );
    }
    #[test]
    fn overflow_and_missing_directions_stay_unavailable() {
        let a = raw(10_000_000, 2, (0, 0, 0, 0), (0, 100));
        let mut b = raw(15_000_000, 2, (0, 0, 0, 0), (u64::MAX, 102));
        b.process.write_transfer_bytes = None;
        assert_eq!(process_io_rates(&a, &b), IoRates::default());
    }
    #[test]
    #[cfg(not(windows))]
    fn non_windows_does_not_publish_synthetic_counters() {
        assert_eq!(sample(), RawSample::default());
    }
    #[test]
    #[cfg(windows)]
    fn genuine_windows_self_and_memory_snapshot() {
        let a = sample();
        std::thread::sleep(std::time::Duration::from_millis(650));
        let b = sample();
        assert!(b.monotonic_100ns > a.monotonic_100ns && b.logical_processors > 0);
        let m = b.memory.expect("physical memory");
        assert!(m.physical_total_bytes > 0 && m.physical_available_bytes <= m.physical_total_bytes);
        assert!(b.process.working_set_bytes.unwrap_or_default() > 0);
        assert!(b.process.private_bytes.unwrap_or_default() > 0);
        assert!(cpu_rates(&a, &b).process_basis_points.is_some());
        assert!(process_io_rates(&a, &b).read_bytes_per_second.is_some());
        assert!(process_io_rates(&a, &b).write_bytes_per_second.is_some());
    }
}

#[test]
#[cfg(not(windows))]
fn runtime_never_invents_non_windows_measurements() {
    assert_eq!(runtime_snapshot(), RuntimeSnapshot::default());
    assert_eq!(runtime_snapshot_shared(), RuntimeSnapshot::default());
    assert_eq!(runtime_counters(), RuntimeCounters::default());
}
