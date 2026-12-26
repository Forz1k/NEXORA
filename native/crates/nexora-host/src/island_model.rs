//! Event-driven model for the native Island: no I/O, threads, or background scheduler.
use std::time::{Duration, Instant};

pub(crate) const MOTION: Duration = Duration::from_millis(180);
pub(crate) const FOCUS: Duration = Duration::from_secs(5 * 60);

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub(crate) enum Focus {
    Idle,
    Running(Instant),
    Done,
}
impl Focus {
    pub(crate) fn remaining(self, now: Instant) -> Option<u64> {
        match self {
            Self::Running(deadline) => {
                let left = deadline.saturating_duration_since(now);
                Some(left.as_secs() + u64::from(left.subsec_nanos() != 0))
            }
            _ => None,
        }
    }
    pub(crate) fn tick(self, now: Instant) -> Self {
        match self {
            Self::Running(deadline) if now >= deadline => Self::Done,
            other => other,
        }
    }
}

#[derive(Clone, Copy, Debug)]
pub(crate) struct Transition {
    pub(crate) start: Instant,
    pub(crate) from: f64,
    pub(crate) to: f64,
}
impl Transition {
    pub(crate) fn value(self, now: Instant) -> f64 {
        let t = (now.saturating_duration_since(self.start).as_secs_f64() / MOTION.as_secs_f64())
            .min(1.0);
        self.from + (self.to - self.from) * (1.0 - (1.0 - t).powi(3))
    }
    pub(crate) fn retarget(self, now: Instant, expanded: bool, reduced: bool) -> Self {
        let to = f64::from(expanded);
        if reduced {
            return Self {
                start: now,
                from: to,
                to,
            };
        }
        if to == self.to {
            return self;
        }
        Self {
            start: now,
            from: self.value(now),
            to,
        }
    }
    pub(crate) fn animating(self, now: Instant) -> bool {
        self.from != self.to && now.saturating_duration_since(self.start) < MOTION
    }
}

pub(crate) fn power_label(ac: u8, flag: u8, percent: u8) -> String {
    let source = match ac {
        0 => "От батареи",
        1 => "Электросеть",
        _ => "Источник не определён",
    };
    match (flag, percent) {
        (255, _) | (128, _) | (_, 101..) => source.to_owned(),
        (_, p) => format!("{source} · {p}%"),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn inverse_target_starts_at_current_presentation_not_previous_endpoint() {
        let t = Instant::now();
        let a = Transition {
            start: t,
            from: 0.,
            to: 0.,
        }
        .retarget(t, true, false);
        let half = t + MOTION / 2;
        let b = a.retarget(half, false, false);
        assert!(a.value(half) > 0.5 && a.value(half) < 1.);
        assert_eq!(b.value(half), a.value(half));
        assert_eq!(b.value(half + MOTION), 0.);
        assert!(!b.animating(half + MOTION));
    }
    #[test]
    fn repeated_events_do_not_restart_motion_and_reduced_is_immediate() {
        let t = Instant::now();
        let a = Transition {
            start: t,
            from: 0.,
            to: 1.,
        };
        assert_eq!(a.retarget(t + MOTION / 2, true, false).start, t);
        let b = a.retarget(t + MOTION / 2, true, true);
        assert!(!b.animating(t));
        assert_eq!(b.value(t), 1.);
    }
    #[test]
    fn timer_uses_elapsed_deadline_and_does_not_count_down_in_ticks() {
        let t = Instant::now();
        let f = Focus::Running(t + FOCUS);
        assert_eq!(f.remaining(t + Duration::from_millis(100)), Some(300));
        assert_eq!(f.tick(t + FOCUS), Focus::Done);
        assert_eq!(f.tick(t + FOCUS * 3), Focus::Done);
        assert_eq!(Focus::Idle.remaining(t), None);
    }
    #[test]
    fn real_zero_and_unknown_are_distinct() {
        assert_eq!(power_label(0, 1, 0), "От батареи · 0%");
        assert_eq!(power_label(1, 128, 255), "Электросеть");
        assert_eq!(power_label(255, 255, 255), "Источник не определён");
    }
}
