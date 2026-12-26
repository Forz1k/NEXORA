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

#[cfg(any(test, all(windows, feature = "gsmtc-media")))]
pub(crate) mod media {
    /// A snapshot generation identifies the exact locally displayed session, not a process ID.
    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    pub(crate) enum Action {
        Previous,
        Play,
        Pause,
        Next,
    }
    impl Action {
        pub(crate) fn bit(self) -> u8 {
            match self {
                Self::Previous => 1,
                Self::Play => 2,
                Self::Pause => 4,
                Self::Next => 8,
            }
        }
        pub(crate) fn label(self) -> &'static str {
            match self {
                Self::Previous => "Назад",
                Self::Play => "Пуск",
                Self::Pause => "Пауза",
                Self::Next => "Далее",
            }
        }
    }
    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    pub(crate) struct Request {
        pub generation: u64,
        pub action: Action,
    }
    pub(crate) const MAX_SESSIONS: usize = 8;
    #[derive(Debug, Default, Clone, Copy, PartialEq, Eq)]
    pub(crate) enum Mode {
        #[default]
        FollowWindows,
        Fixed,
        ChooseAgain,
    }
    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    pub(crate) enum Choice {
        FollowWindows,
        Session(u8),
    }
    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    pub(crate) struct Select {
        pub generation: u64,
        pub choice: Choice,
    }
    #[derive(Debug, Clone, PartialEq, Eq)]
    pub(crate) struct Listed {
        pub id: u8,
        pub source: String,
        pub current: bool,
        pub selected: bool,
    }
    impl Listed {
        pub(crate) fn label(&self) -> String {
            let short = self
                .source
                .chars()
                .take(48)
                .collect::<String>()
                .replace('&', "&&");
            let short = if short.is_empty() {
                "Неизвестный источник".to_owned()
            } else {
                short
            };
            let tail = if self.source.chars().count() > 48 {
                "…"
            } else {
                ""
            };
            format!(
                "{}. {}{}{}",
                self.id as usize + 1,
                short,
                tail,
                if self.current {
                    " · текущая Windows"
                } else {
                    ""
                }
            )
        }
    }
    #[derive(Debug, Clone, Default, PartialEq, Eq)]
    pub(crate) struct Snapshot {
        pub generation: u64,
        pub title: String,
        pub artist: String,
        pub source: String,
        pub state: &'static str,
        pub actions: u8,
        pub result: &'static str,
        pub mode: Mode,
        pub listed: Vec<Listed>,
        pub list_known: bool,
        pub truncated: bool,
        pub current_unmapped: bool,
    }
    impl Snapshot {
        pub(crate) fn accepts_selection(&self, req: Select) -> bool {
            self.generation != 0
                && self.generation == req.generation
                && match req.choice {
                    Choice::FollowWindows => true,
                    Choice::Session(id) => {
                        self.list_known
                            && (id as usize) < MAX_SESSIONS
                            && self.listed.iter().any(|row| row.id == id)
                    }
                }
        }
        pub(crate) fn accepts(&self, req: Request) -> bool {
            self.generation != 0
                && self.generation == req.generation
                && self.mode != Mode::ChooseAgain
                && self.actions & req.action.bit() != 0
        }
        pub(crate) fn actions(&self) -> impl Iterator<Item = Action> + '_ {
            [Action::Previous, Action::Play, Action::Pause, Action::Next]
                .into_iter()
                .filter(|a| self.actions & a.bit() != 0)
        }
    }
    /// Metadata is untrusted display text, never an argument, a path, or a command.
    /// Bound work at the UTF-16 input and remove control & bidi override characters.
    pub(crate) fn display_text(s: &[u16]) -> String {
        char::decode_utf16(s.iter().copied().take(256))
            .map(|r| r.unwrap_or(char::REPLACEMENT_CHARACTER))
            .filter(|&c| !c.is_control() && !matches!(c,'\u{061c}'|'\u{200e}'|'\u{200f}'|'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
            .take(120)
            .collect::<String>().trim().to_owned()
    }
    #[cfg(test)]
    mod tests {
        use super::*;
        #[test]
        fn exact_current_generation_and_capability_only() {
            let s = Snapshot {
                generation: 3,
                actions: Action::Pause.bit(),
                ..Snapshot::default()
            };
            assert!(s.accepts(Request {
                generation: 3,
                action: Action::Pause
            }));
            assert!(!s.accepts(Request {
                generation: 2,
                action: Action::Pause
            }));
            assert!(!s.accepts(Request {
                generation: 3,
                action: Action::Play
            }));
            assert!(!Snapshot::default().accepts(Request {
                generation: 0,
                action: Action::Pause
            }));
            assert_eq!(
                s.actions().map(|a| a.label()).collect::<Vec<_>>(),
                ["Пауза"]
            );
        }
        #[test]
        fn exact_selection_revision_bounded_list_and_missing_fence() {
            let mut s = Snapshot {
                generation: 10,
                mode: Mode::ChooseAgain,
                list_known: true,
                actions: Action::Play.bit(),
                listed: vec![
                    Listed {
                        id: 1,
                        source: "Same publisher".into(),
                        current: false,
                        selected: false,
                    },
                    Listed {
                        id: 2,
                        source: "Same publisher".into(),
                        current: true,
                        selected: false,
                    },
                ],
                ..Snapshot::default()
            };
            assert_eq!(
                Listed {
                    id: 1,
                    source: "A&B".into(),
                    current: true,
                    selected: false
                }
                .label(),
                "2. A&&B · текущая Windows"
            );
            assert!(s.accepts_selection(Select {
                generation: 10,
                choice: Choice::Session(2)
            }));
            assert!(s.accepts_selection(Select {
                generation: 10,
                choice: Choice::FollowWindows
            }));
            assert!(!s.accepts_selection(Select {
                generation: 9,
                choice: Choice::Session(2)
            }));
            assert!(!s.accepts_selection(Select {
                generation: 10,
                choice: Choice::Session(0)
            }));
            assert!(!s.accepts_selection(Select {
                generation: 10,
                choice: Choice::Session(9)
            }));
            assert!(!s.accepts(Request {
                generation: 10,
                action: Action::Play
            }));
            s.list_known = false;
            assert!(!s.accepts_selection(Select {
                generation: 10,
                choice: Choice::Session(2)
            }));
            assert!(s.accepts_selection(Select {
                generation: 10,
                choice: Choice::FollowWindows
            }));
            s.mode = Mode::Fixed;
            assert!(s.accepts(Request {
                generation: 10,
                action: Action::Play
            }));
            assert!(!Snapshot::default().accepts_selection(Select {
                generation: 0,
                choice: Choice::FollowWindows
            }));
        }
        #[test]
        fn display_text_is_bounded_and_inert() {
            let hostile: Vec<_> = "\0song\u{202e}\n".repeat(5000).encode_utf16().collect();
            let result = display_text(&hostile);
            assert!(
                result.chars().count() <= 120
                    && !result.contains('\u{202e}')
                    && !result.contains('\0')
                    && !result.contains('\n')
            );
            assert_eq!(display_text(&[0xd800]), "�");
        }
    }
}
