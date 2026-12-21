//! Pull-based broker. No subscribers means no sampler call, timer or worker.
//! Concurrent callers share a fresh immutable snapshot instead of polling
//! Windows independently; explicit raw sampling remains available for benchmarks.

use crate::{RawSample, RuntimeSnapshot};
use std::sync::{Mutex, OnceLock};
use std::time::{Duration, Instant};

const SHARED_MAX_AGE: Duration = Duration::from_millis(300);

#[derive(Default)]
struct Broker {
    sample: Mutex<Option<(Instant, RuntimeSnapshot)>>,
}

impl Broker {
    fn get(
        &self,
        max_age: Duration,
        now: impl Fn() -> Instant,
        acquire: impl FnOnce() -> RuntimeSnapshot,
    ) -> RuntimeSnapshot {
        // After a panic while acquiring, a preceding validated sample remains
        // intact; no partial fields have been committed to the mutex.
        let mut sample = self.sample.lock().unwrap_or_else(|e| e.into_inner());
        if let Some((_, value)) = sample.filter(|(at, _)| {
            now()
                .checked_duration_since(*at)
                .is_some_and(|age| age < max_age)
        }) {
            return value;
        }
        let value = acquire();
        *sample = Some((now(), value));
        value
    }
}

/// Samples on demand, reusing a result no more than 300 ms old across nearby
/// requests in this process. This does not share state across process boundaries.
pub fn sample_shared() -> RawSample {
    runtime_snapshot_shared().sample
}

/// Shares the same cache and acquisition as `sample_shared`.
pub fn runtime_snapshot_shared() -> RuntimeSnapshot {
    static BROKER: OnceLock<Broker> = OnceLock::new();
    BROKER
        .get_or_init(Broker::default)
        .get(SHARED_MAX_AGE, Instant::now, crate::runtime_snapshot)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::cell::Cell;
    use std::sync::{
        atomic::{AtomicU64, Ordering},
        Barrier,
    };

    #[test]
    fn refreshes_only_on_demand_at_expiration() {
        let start = Instant::now();
        let delta = Cell::new(0);
        let acquisitions = Cell::new(0);
        let broker = Broker::default();
        let sample = || {
            broker.get(
                SHARED_MAX_AGE,
                || start + Duration::from_millis(delta.get()),
                || {
                    acquisitions.set(acquisitions.get() + 1);
                    RuntimeSnapshot {
                        sample: RawSample {
                            monotonic_100ns: acquisitions.get(),
                            ..RawSample::default()
                        },
                        counters: crate::RuntimeCounters {
                            uptime_millis: Some(acquisitions.get() * 1000),
                            ..crate::RuntimeCounters::default()
                        },
                    }
                },
            )
        };
        assert_eq!(acquisitions.get(), 0);
        assert_eq!(sample().sample.monotonic_100ns, 1);
        assert_eq!(sample().counters.uptime_millis, Some(1000));
        delta.set(299);
        assert_eq!(sample().sample.monotonic_100ns, 1);
        assert_eq!(sample().counters.uptime_millis, Some(1000));
        delta.set(300);
        assert_eq!(acquisitions.get(), 1);
        assert_eq!(sample().sample.monotonic_100ns, 2);
        assert_eq!(sample().counters.uptime_millis, Some(2000));
    }

    #[test]
    fn simultaneous_callers_share_the_same_acquisition() {
        let start = Instant::now();
        let broker = Broker::default();
        let gate = Barrier::new(8);
        let acquisitions = AtomicU64::new(0);
        std::thread::scope(|scope| {
            let callers: Vec<_> = (0..8)
                .map(|_| {
                    scope.spawn(|| {
                        gate.wait();
                        broker.get(
                            SHARED_MAX_AGE,
                            || start,
                            || RuntimeSnapshot {
                                sample: RawSample {
                                    monotonic_100ns: acquisitions.fetch_add(1, Ordering::Relaxed)
                                        + 1,
                                    ..RawSample::default()
                                },
                                ..RuntimeSnapshot::default()
                            },
                        )
                    })
                })
                .collect();
            for caller in callers {
                assert_eq!(caller.join().unwrap().sample.monotonic_100ns, 1);
            }
        });
        assert_eq!(acquisitions.load(Ordering::Relaxed), 1);
    }
}
