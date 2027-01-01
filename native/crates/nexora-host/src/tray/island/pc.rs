//! Explicit, bounded, read-only PC snapshot. Uses the existing process-wide
//! demand broker; no acquisition timer, subscription, GPU COM, network or process enumeration.
//! A cancelled/in-flight OS read cannot spawn an unbounded line of replacement workers.
use super::{PowerView, sample_power};
use crate::island_model::{PcNumbers, pc_fresh_at, pc_observation_at};
use nexora_telemetry::runtime_snapshot_shared;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, mpsc};
use std::thread;
use std::time::{Duration, Instant};

pub(super) const DEADLINE: Duration = Duration::from_secs(4);
const SAMPLE_WINDOW: Duration = Duration::from_millis(900);
#[link(name = "kernel32")]
unsafe extern "system" {
    fn QueryPerformanceCounter(ticks: *mut i64) -> i32;
    fn QueryPerformanceFrequency(frequency: *mut i64) -> i32;
}
/// Same documented clock and units as `RawSample::monotonic_100ns`. Querying
/// the clock here does not sample telemetry or schedule acquisition.
fn qpc_100ns() -> Option<u64> {
    let (mut ticks, mut frequency) = (0i64, 0i64);
    // SAFETY: output pointers are writable LARGE_INTEGER-compatible scalars.
    if unsafe { QueryPerformanceFrequency(&mut frequency) } == 0
        || frequency <= 0
        || unsafe { QueryPerformanceCounter(&mut ticks) } == 0
        || ticks <= 0
    {
        return None;
    }
    let scaled = (ticks as u128 * 10_000_000 / frequency as u128)
        .try_into()
        .ok()?;
    (scaled != 0).then_some(scaled)
}
static BUSY: AtomicBool = AtomicBool::new(false);
#[cfg(test)]
static READS: std::sync::atomic::AtomicUsize = std::sync::atomic::AtomicUsize::new(0);
#[cfg(test)]
pub(super) fn acquisition_count() -> usize {
    READS.load(Ordering::Acquire)
}
#[cfg(test)]
pub(super) fn worker_busy() -> bool {
    BUSY.load(Ordering::Acquire)
}
fn demand() -> nexora_telemetry::RuntimeSnapshot {
    #[cfg(test)]
    READS.fetch_add(1, Ordering::AcqRel);
    runtime_snapshot_shared()
}

pub(super) struct Reading {
    pub(super) numbers: PcNumbers,
    pub(super) power: PowerView,
    observed: Instant,
}
impl Reading {
    pub(super) fn fresh(&self) -> bool {
        pc_fresh_at(self.observed, Instant::now())
    }
    #[cfg(all(test, feature = "gsmtc-media"))]
    pub(super) fn fixture(numbers: PcNumbers, power: PowerView) -> Self {
        Self {
            numbers,
            power,
            observed: Instant::now(),
        }
    }
}
#[derive(Default)]
pub(super) enum View {
    #[default]
    Idle,
    Reading,
    Busy,
    Unavailable,
    Ready(Reading),
}

struct Lease;
impl Lease {
    fn acquire() -> Option<Self> {
        BUSY.compare_exchange(false, true, Ordering::AcqRel, Ordering::Acquire)
            .ok()
            .map(|_| Self)
    }
}
impl Drop for Lease {
    fn drop(&mut self) {
        BUSY.store(false, Ordering::Release);
    }
}

pub(super) enum StartError {
    Busy,
    Unavailable,
}
pub(super) struct Job {
    pub(super) deadline: Instant,
    cancelled: Arc<AtomicBool>,
    thread: thread::Thread,
    reply: mpsc::Receiver<Option<Reading>>,
}
impl Job {
    pub(super) fn start() -> Result<Self, StartError> {
        let lease = Lease::acquire().ok_or(StartError::Busy)?;
        let deadline = Instant::now()
            .checked_add(DEADLINE)
            .ok_or(StartError::Unavailable)?;
        let cancelled = Arc::new(AtomicBool::new(false));
        let stop = cancelled.clone();
        let (send, reply) = mpsc::sync_channel(1);
        let worker = thread::Builder::new()
            .name("nexora-island-pc-read".into())
            .spawn(move || {
                let result = std::panic::catch_unwind(|| acquire(&stop)).ok().flatten();
                // No HWND or Win32 message crosses the worker boundary. Only its
                // private receiver, owned by the exact visible panel generation,
                // can consume this immutable result. A dropped receiver is inert.
                drop(lease);
                if !stop.load(Ordering::Acquire) {
                    let _ = send.send(result);
                }
            })
            .map_err(|_| StartError::Unavailable)?;
        // Never join an OS acquisition on the tray thread. Drop signals cancellation;
        // at most one already in-flight acquisition can outlive its dismissed window.
        Ok(Self {
            deadline,
            cancelled,
            thread: worker.thread().clone(),
            reply,
        })
    }
    #[cfg(all(test, feature = "gsmtc-media"))]
    pub(super) fn fixture_completed(mut value: Option<Reading>, stale: bool) -> Self {
        // The real receiver/deadline is consumed by poll_pc; no worker, OS acquisition,
        // foreground inspection, hardware read or asynchronous publishing is started.
        if let Some(reading) = value.as_mut()
            && stale
        {
            reading.observed = Instant::now() - Duration::from_secs(3);
        }
        let (send, reply) = mpsc::sync_channel(1);
        send.send(value).expect("owned synthetic PC reply");
        Self {
            deadline: Instant::now() + DEADLINE,
            cancelled: Arc::new(AtomicBool::new(false)),
            thread: thread::current(),
            reply,
        }
    }
    /// `None` means still in flight, `Some(None)` means failed/disconnected.
    pub(super) fn take(&self) -> Option<Option<Reading>> {
        match self.reply.try_recv() {
            Ok(value) => Some(value),
            Err(mpsc::TryRecvError::Disconnected) => Some(None),
            Err(mpsc::TryRecvError::Empty) => None,
        }
    }
}
impl Drop for Job {
    fn drop(&mut self) {
        self.cancelled.store(true, Ordering::Release);
        self.thread.unpark();
    }
}

fn acquire(cancelled: &AtomicBool) -> Option<Reading> {
    if cancelled.load(Ordering::Acquire) {
        return None;
    }
    let first = demand();
    // The existing broker's max cached age is 300 ms. A deliberate 900 ms
    // interval permits a >=500 ms CPU rate even if a nearby demand was cached.
    // A spurious park wake does not cause a second read early.
    let deadline = Instant::now().checked_add(SAMPLE_WINDOW)?;
    loop {
        if cancelled.load(Ordering::Acquire) {
            return None;
        }
        let remaining = deadline.saturating_duration_since(Instant::now());
        if remaining.is_zero() {
            break;
        }
        thread::park_timeout(remaining);
    }
    if cancelled.load(Ordering::Acquire) {
        return None;
    }
    let before_demand = Instant::now();
    let last = demand();
    if cancelled.load(Ordering::Acquire) {
        return None;
    }
    let power = sample_power();
    if cancelled.load(Ordering::Acquire) {
        return None;
    }
    // Capture Instant before QPC to be conservative even at that boundary.
    let after_reads = Instant::now();
    let observed = pc_observation_at(
        before_demand,
        after_reads,
        last.sample.monotonic_100ns,
        qpc_100ns()?,
    )?;
    (!cancelled.load(Ordering::Acquire)).then(|| Reading {
        numbers: PcNumbers::from_samples(&first, &last),
        power,
        observed,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn pc_read_globally_bounded_and_cancelled_before_acquisition() {
        let a = Lease::acquire().unwrap();
        assert!(Lease::acquire().is_none());
        drop(a);
        assert!(Lease::acquire().is_some());
        assert!(acquire(&AtomicBool::new(true)).is_none());
    }
}
