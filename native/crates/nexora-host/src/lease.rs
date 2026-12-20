//! Keep protocol and QA bounds separate from the user's opt-in desktop session.
//! The persistent variant has no elapsed-time or connection-count expiration.
use std::time::{Duration, Instant};

pub(crate) enum Lease {
    Timed { end: Instant, remaining: u32 },
    DesktopSession,
}

impl Lease {
    pub(crate) fn new(now: Instant, timed: Option<(Duration, u32)>) -> Self {
        match timed {
            Some((budget, clients)) => Self::Timed {
                end: now + budget,
                remaining: clients,
            },
            None => Self::DesktopSession,
        }
    }

    pub(crate) fn next(&mut self, now: Instant) -> bool {
        match self {
            Self::Timed { end, remaining } => {
                if now >= *end || *remaining == 0 {
                    return false;
                }
                *remaining -= 1;
                true
            }
            Self::DesktopSession => true,
        }
    }

    pub(crate) fn deadline(&self) -> Option<Instant> {
        match self {
            Self::Timed { end, .. } => Some(*end),
            Self::DesktopSession => None,
        }
    }

    pub(crate) fn wait_for_client(&self, now: Instant, tray: bool) -> Option<Instant> {
        self.deadline().map(|end| {
            if tray {
                end
            } else {
                end.min(now + Duration::from_secs(120))
            }
        })
    }
}

/// Each active peer/frame still has a finite bound even in desktop session mode.
pub(crate) fn frame_deadline(
    now: Instant,
    span: Duration,
    process_end: Option<Instant>,
) -> Instant {
    let own = now + span;
    process_end.map_or(own, |end| end.min(own))
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn old_headless_keeps_idle_and_total_deadlines() {
        let start = Instant::now();
        let lease = Lease::new(start, Some((Duration::from_secs(4_200), 4096)));
        assert_eq!(
            lease.wait_for_client(start, false),
            Some(start + Duration::from_secs(120))
        );
        let last = start + Duration::from_secs(4_198);
        assert_eq!(
            lease.wait_for_client(last, false),
            Some(last + Duration::from_secs(2))
        );
        assert_eq!(
            lease.wait_for_client(start, true),
            Some(start + Duration::from_secs(4_200))
        );
    }

    #[test]
    fn timed_bounds_expire_at_exact_limit() {
        let start = Instant::now();
        let mut lease = Lease::new(start, Some((Duration::from_secs(3_600), 2)));
        assert!(lease.next(start));
        assert!(lease.next(start + Duration::from_secs(3_599)));
        assert!(!lease.next(start + Duration::from_secs(3_599)));
        let mut time_only = Lease::new(start, Some((Duration::from_secs(3_600), 256)));
        assert!(!time_only.next(start + Duration::from_secs(3_600)));
    }

    #[test]
    fn desktop_session_never_expires_while_single_frames_remain_finite() {
        let start = Instant::now();
        let mut lease = Lease::new(start, None);
        let later = start + Duration::from_secs(48 * 3600);
        for _ in 0..20_000 {
            assert!(lease.next(later));
        }
        assert_eq!(lease.wait_for_client(later, true), None);
        assert_eq!(
            frame_deadline(later, Duration::from_secs(2), lease.deadline()),
            later + Duration::from_secs(2)
        );
        let end = later + Duration::from_secs(1);
        assert_eq!(
            frame_deadline(later, Duration::from_secs(2), Some(end)),
            end
        );
    }
}
