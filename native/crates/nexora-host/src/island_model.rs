//! Event-driven model for the native Island: no I/O, threads, or background scheduler.
use std::time::{Duration, Instant};

/// Deliberately projected PC snapshot, not per-process, GPU or physical-disk counters.
/// No prior CPU sample = no CPU rate. Invalid memory totals and absent monotonic
/// timestamps are unavailable rather than synthetic zeroes.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub(crate) struct PcNumbers {
    pub(crate) cpu: Option<u32>,
    pub(crate) memory: Option<nexora_telemetry::Memory>,
    pub(crate) logical: Option<u32>,
    pub(crate) uptime_ms: Option<u64>,
}
impl PcNumbers {
    pub(crate) fn from_samples(
        first: &nexora_telemetry::RuntimeSnapshot,
        last: &nexora_telemetry::RuntimeSnapshot,
    ) -> Self {
        let sample = last.sample;
        Self {
            cpu: nexora_telemetry::cpu_rates(&first.sample, &sample).system_basis_points,
            memory: sample.memory.filter(|m| {
                sample.monotonic_100ns != 0
                    && m.physical_total_bytes != 0
                    && m.physical_available_bytes <= m.physical_total_bytes
            }),
            logical: (sample.logical_processors != 0).then_some(sample.logical_processors),
            uptime_ms: last.counters.uptime_millis,
        }
    }
}
const MAX_RESULT_AGE: Duration = Duration::from_secs(2);
// Documented broker cache bound; raw sample's QPC midpoint can be up to 100 ms
// from the oldest core counter. Neither bound alone covers slow extended reads.
const BROKER_CACHE_MAX: Duration = Duration::from_millis(300);
const CORE_COUNTER_MARGIN: Duration = Duration::from_millis(100);

pub(crate) fn pc_fresh_at(observed: Instant, at: Instant) -> bool {
    at.checked_duration_since(observed)
        .is_some_and(|age| age <= MAX_RESULT_AGE)
}
pub(crate) fn pc_observation_at(
    before_demand: Instant,
    after_reads: Instant,
    sample_qpc: u64,
    now_qpc: u64,
) -> Option<Instant> {
    // The broker timestamps cache age after extended counters finish. QPC age
    // is required too, so another caller's slow cached sample cannot appear new.
    let ticks = now_qpc.checked_sub(sample_qpc)?;
    if sample_qpc == 0 || ticks > 20_000_000 {
        return None;
    }
    let age = Duration::from_nanos(ticks * 100).checked_add(CORE_COUNTER_MARGIN)?;
    let clock_observation = after_reads.checked_sub(age)?;
    let conservative = before_demand.checked_sub(BROKER_CACHE_MAX + CORE_COUNTER_MARGIN)?;
    let observed = clock_observation.min(conservative);
    pc_fresh_at(observed, after_reads).then_some(observed)
}
#[cfg(test)]
mod pc_tests {
    use super::*;
    use nexora_telemetry::{Memory, RawSample, RuntimeSnapshot, SystemCpu};
    #[test]
    fn pc_receipt_rejects_stale_cached_or_delayed_sample() {
        let at = Instant::now() + Duration::from_secs(3);
        let now_qpc = 100_000_000;
        let demand = at - Duration::from_millis(100);
        let observed = pc_observation_at(demand, at, now_qpc - 900_000, now_qpc).unwrap();
        assert_eq!(at.duration_since(observed), Duration::from_millis(500));
        assert!(pc_fresh_at(observed, at + Duration::from_millis(1_500)));
        assert!(!pc_fresh_at(observed, at + Duration::from_millis(1_501)));
        assert!(!pc_fresh_at(observed, observed - Duration::from_millis(1)));
        assert!(pc_observation_at(demand, at, 0, now_qpc).is_none());
        assert!(pc_observation_at(demand, at, now_qpc + 1, now_qpc).is_none());
        // A broker receipt can be recent even though extended counters made the
        // actual QPC sample ancient. Reject old samples and incoherent clocks.
        assert!(pc_observation_at(demand, at, now_qpc - 19_000_001, now_qpc).is_none());
        assert!(pc_observation_at(at - Duration::from_secs(2), at, now_qpc, now_qpc).is_none());
    }

    #[test]
    fn actual_pc_counter_projection_distinguishes_unavailable_and_valid() {
        let bad = RuntimeSnapshot {
            sample: RawSample {
                memory: Some(Memory {
                    physical_total_bytes: 15,
                    physical_available_bytes: 16,
                }),
                ..RawSample::default()
            },
            ..RuntimeSnapshot::default()
        };
        let n = PcNumbers::from_samples(&RuntimeSnapshot::default(), &bad);
        assert_eq!(n, PcNumbers::default());
        let snap = |tick, idle, kernel, user| RuntimeSnapshot {
            sample: RawSample {
                monotonic_100ns: tick,
                logical_processors: 4,
                system_cpu: Some(SystemCpu {
                    idle_100ns: idle,
                    kernel_100ns: kernel,
                    user_100ns: user,
                }),
                memory: Some(Memory {
                    physical_total_bytes: 100,
                    physical_available_bytes: 40,
                }),
                ..RawSample::default()
            },
            ..RuntimeSnapshot::default()
        };
        let before = snap(1, 0, 0, 0);
        let after = snap(9_000_001, 40, 60, 40);
        let valid = PcNumbers::from_samples(&before, &after);
        assert_eq!(valid.cpu, Some(6000));
        assert_eq!(valid.logical, Some(4));
        assert_eq!(valid.memory.unwrap().physical_available_bytes, 40);
        assert_eq!(PcNumbers::from_samples(&after, &after).cpu, None);
        let zero_clock = RuntimeSnapshot {
            sample: RawSample {
                monotonic_100ns: 0,
                ..after.sample
            },
            ..after
        };
        assert_eq!(PcNumbers::from_samples(&before, &zero_clock).memory, None);
        let corrupt = RuntimeSnapshot {
            sample: RawSample {
                memory: Some(Memory {
                    physical_total_bytes: 100,
                    physical_available_bytes: 101,
                }),
                ..after.sample
            },
            ..after
        };
        assert_eq!(PcNumbers::from_samples(&before, &corrupt).memory, None);
        let zero_busy = snap(10_000_001, 100, 100, 0);
        assert_eq!(PcNumbers::from_samples(&before, &zero_busy).cpu, Some(0));
    }
}

pub(crate) const MOTION: Duration = Duration::from_millis(330);
const COLLAPSE_MOTION: Duration = Duration::from_millis(260);
// These are local menu IDs, not an IPC protocol or a public extension point.
#[derive(Clone, Copy, Eq, PartialEq, Debug)]
#[repr(u32)]
pub(crate) enum FocusCommand {
    Five = 0x4918,
    Fifteen,
    TwentyFive,
    FortyFive,
    Pause,
    Resume,
    Cancel,
    Dismiss,
}
impl FocusCommand {
    pub(crate) const ENTRIES: [(Self, &'static str); 8] = [
        (Self::Five, "Старт: 5 минут"),
        (Self::Fifteen, "Старт: 15 минут"),
        (Self::TwentyFive, "Старт: 25 минут"),
        (Self::FortyFive, "Старт: 45 минут"),
        (Self::Pause, "Приостановить"),
        (Self::Resume, "Продолжить"),
        (Self::Cancel, "Отменить отсчёт"),
        (Self::Dismiss, "Скрыть результат"),
    ];
    pub(crate) fn from_menu(id: u32) -> Option<Self> {
        Self::ENTRIES
            .iter()
            .map(|(c, _)| *c)
            .find(|c| *c as u32 == id)
    }
    fn minutes(self) -> Option<u64> {
        match self {
            Self::Five => Some(5),
            Self::Fifteen => Some(15),
            Self::TwentyFive => Some(25),
            Self::FortyFive => Some(45),
            _ => None,
        }
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub(crate) enum Focus {
    Idle,
    Running(Instant),
    Paused(Duration),
    Done,
}
impl Focus {
    pub(crate) fn allows(self, command: FocusCommand) -> bool {
        use FocusCommand::*;
        match command {
            Five | Fifteen | TwentyFive | FortyFive => matches!(self, Self::Idle | Self::Done),
            Pause => matches!(self, Self::Running(_)),
            Resume => matches!(self, Self::Paused(_)),
            Cancel => matches!(self, Self::Running(_) | Self::Paused(_)),
            Dismiss => self == Self::Done,
        }
    }
    pub(crate) fn primary(self) -> FocusCommand {
        match self {
            Self::Idle => FocusCommand::Five,
            Self::Running(_) => FocusCommand::Pause,
            Self::Paused(_) => FocusCommand::Resume,
            Self::Done => FocusCommand::Dismiss,
        }
    }
    pub(crate) fn apply(self, now: Instant, command: FocusCommand) -> Self {
        let settled = self.tick(now);
        if !settled.allows(command) {
            return settled;
        }
        if let Some(minutes) = command.minutes() {
            return Self::Running(now + Duration::from_secs(minutes * 60));
        }
        match (settled, command) {
            (Self::Running(end), FocusCommand::Pause) => Self::Paused(end.duration_since(now)),
            (Self::Paused(left), FocusCommand::Resume) => Self::Running(now + left),
            (_, FocusCommand::Cancel | FocusCommand::Dismiss) => Self::Idle,
            _ => settled,
        }
    }
    pub(crate) fn remaining(self, now: Instant) -> Option<u64> {
        let left = match self {
            Self::Running(deadline) => deadline.saturating_duration_since(now),
            Self::Paused(left) => left,
            _ => return None,
        };
        Some(left.as_secs() + u64::from(left.subsec_nanos() != 0))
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
    pub(crate) velocity: f64,
    pub(crate) to: f64,
}
impl Transition {
    fn duration(self) -> Duration {
        if self.to == 1. {
            MOTION
        } else {
            COLLAPSE_MOTION
        }
    }
    pub(crate) fn value(self, now: Instant) -> f64 {
        let t = (now.saturating_duration_since(self.start).as_secs_f64()
            / self.duration().as_secs_f64())
        .min(1.0);
        // Finite critically damped profile. Preserve velocity through a reversal.
        let n = if self.to == 1. { 7 } else { 6 };
        let a = self.from - self.to;
        let b = a * n as f64 + self.velocity * self.duration().as_secs_f64();
        if t == 0. {
            return self.from;
        }
        (self.to + (a + b * t) * (1. - t).powi(n)).clamp(0., 1.)
    }
    fn speed(self, now: Instant) -> f64 {
        let duration = self.duration().as_secs_f64();
        let t = (now.saturating_duration_since(self.start).as_secs_f64() / duration).min(1.);
        let n = if self.to == 1. { 7 } else { 6 };
        let a = self.from - self.to;
        let b = a * n as f64 + self.velocity * duration;
        (b * (1. - t) - n as f64 * (a + b * t)) * (1. - t).powi(n - 1) / duration
    }
    pub(crate) fn retarget(self, now: Instant, expanded: bool, reduced: bool) -> Self {
        let to = f64::from(expanded);
        if reduced {
            return Self {
                start: now,
                from: to,
                velocity: 0.,
                to,
            };
        }
        if to == self.to {
            return self;
        }
        Self {
            start: now,
            from: self.value(now),
            velocity: self.speed(now),
            to,
        }
    }
    pub(crate) fn animating(self, now: Instant) -> bool {
        self.from != self.to && now.saturating_duration_since(self.start) < self.duration()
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
            velocity: 0.,
            to: 0.,
        }
        .retarget(t, true, false);
        let half = t + MOTION / 2;
        let b = a.retarget(half, false, false);
        assert!(a.value(half) > 0.5 && a.value(half) < 1.);
        assert_eq!(b.value(half), a.value(half));
        assert!(b.animating(half + COLLAPSE_MOTION - Duration::from_millis(1)));
        assert_eq!(b.value(half + COLLAPSE_MOTION), 0.);
        assert_eq!(b.value(half + MOTION), 0.);
        assert!(!b.animating(half + MOTION));
    }
    #[test]
    fn repeated_events_do_not_restart_motion_and_reduced_is_immediate() {
        let t = Instant::now();
        let a = Transition {
            start: t,
            from: 0.,
            velocity: 0.,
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
        let length = Duration::from_secs(300);
        let f = Focus::Idle.apply(t, FocusCommand::Five);
        assert_eq!(f.remaining(t + Duration::from_millis(100)), Some(300));
        assert_eq!(f.tick(t + length), Focus::Done);
        assert_eq!(f.tick(t + length * 3), Focus::Done);
        assert_eq!(Focus::Idle.remaining(t), None);
    }
    #[test]
    fn focus_exact_time_pauses_resume_cancel_and_stale_commands() {
        use FocusCommand::*;
        let t = Instant::now();
        for (start, minutes) in [(Five, 5), (Fifteen, 15), (TwentyFive, 25), (FortyFive, 45)] {
            let selected = FocusCommand::from_menu(start as u32).unwrap();
            let running = Focus::Idle.apply(t, selected);
            let d = Duration::from_secs(minutes * 60);
            assert_eq!(running, Focus::Running(t + d));
            assert_eq!(running.apply(t, Five), running); // no live reset
            let spent = Duration::from_millis(1234);
            let pause = running.apply(t + spent, Pause);
            assert_eq!(pause, Focus::Paused(d - spent));
            let later = t + Duration::from_secs(86400);
            assert_eq!(pause.tick(later), pause);
            assert_eq!(pause.apply(later, Pause), pause);
            assert_eq!(pause.remaining(later), Some(minutes * 60 - 1));
            let resumed = pause.apply(later, Resume);
            assert_eq!(resumed.apply(later, Resume), resumed);
            assert_eq!(resumed.tick(later + d - spent), Focus::Done);
            assert_eq!(running.apply(t + d, Pause), Focus::Done);
            assert_eq!(running.apply(t + d, Cancel), Focus::Done);
            assert_eq!(pause.apply(later, Cancel), Focus::Idle);
            assert_eq!(resumed.apply(later, Cancel), Focus::Idle);
            assert_eq!(Focus::Done.apply(later, Dismiss), Focus::Idle);
            assert_eq!(
                Focus::Done.apply(later, TwentyFive),
                Focus::Running(later + Duration::from_secs(1500))
            );
        }
        assert_eq!(FocusCommand::from_menu(0), None);
        for f in [
            Focus::Idle,
            Focus::Running(t),
            Focus::Paused(Duration::from_secs(7)),
            Focus::Done,
        ] {
            assert!(f.allows(f.primary()));
        }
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
    use crate::island_media_center::{Seek, Timeline};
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
        pub album: String,
        pub timeline: Option<Timeline>,
        pub track_revision: u64,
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
        pub(crate) fn accepts_seek(&self, req: Seek) -> bool {
            self.generation != 0
                && self.generation == req.generation
                && self.track_revision != 0
                && self.mode != Mode::ChooseAgain
                && (!self.title.is_empty() || !self.artist.is_empty())
                && self
                    .timeline
                    .is_some_and(|t| t.seek_ticks(req.elapsed_ms).is_some())
        }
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
        fn bounded_seek_only_for_current_known_track() {
            let mut view = Snapshot {
                generation: 2,
                track_revision: 5,
                title: "test".into(),
                timeline: Timeline::from_ticks(0, 100_000, 0, Some((0, 100_000))),
                ..Snapshot::default()
            };
            let q = Seek {
                generation: 2,
                elapsed_ms: 3,
            };
            assert!(view.accepts_seek(q));
            assert!(!view.accepts_seek(Seek { generation: 3, ..q }));
            assert!(!view.accepts_seek(Seek {
                elapsed_ms: 11,
                ..q
            }));
            view.track_revision = 0;
            assert!(!view.accepts_seek(q));
            view.track_revision = 3;
            view.mode = Mode::ChooseAgain;
            assert!(!view.accepts_seek(q));
        }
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

/// Default render endpoint volume only. Pure state and menu policy; no OS calls.
#[cfg(any(test, windows))]
pub(crate) mod volume {
    #[derive(Clone, Copy, PartialEq, Debug)]
    pub(crate) struct State {
        level: f32,
        muted: bool,
    }
    impl State {
        pub(crate) fn new(level: f32, muted: bool) -> Option<Self> {
            (level.is_finite() && (0.0..=1.0).contains(&level)).then_some(Self { level, muted })
        }
        #[cfg(windows)]
        pub(crate) fn display_percent(self) -> u32 {
            (self.level * 100.0).round() as u32
        }
        pub(crate) fn label(self) -> String {
            format!(
                "Громкость Windows: {}%{}",
                (self.level * 100.0).round() as u32,
                if self.muted {
                    " · звук выключен"
                } else {
                    ""
                }
            )
        }
        #[cfg(test)]
        pub(crate) fn level(self) -> f32 {
            self.level
        }
        pub(crate) fn muted(self) -> bool {
            self.muted
        }
    }
    // Endpoint ID is used only for the in-memory transaction fence, never
    // displayed/serialized/logged. It is not a process ID or an audio source.
    #[derive(Clone, PartialEq)]
    pub(crate) struct Snapshot {
        pub(crate) endpoint: Box<[u16]>,
        pub(crate) state: State,
    }
    #[derive(Clone, Copy, Eq, PartialEq, Debug)]
    #[repr(u32)]
    pub(crate) enum Command {
        Down = 0x4930,
        Up,
        Mute,
        Unmute,
    }
    impl Command {
        pub(crate) const ENTRIES: [(Self, &'static str); 4] = [
            (Self::Down, "Уменьшить (−5 п.п.)"),
            (Self::Up, "Увеличить (+5 п.п.)"),
            (Self::Mute, "Выключить звук"),
            (Self::Unmute, "Включить звук"),
        ];
        pub(crate) fn from_menu(id: u32) -> Option<Self> {
            Self::ENTRIES
                .iter()
                .map(|(c, _)| *c)
                .find(|c| *c as u32 == id)
        }
        pub(crate) fn change(self, state: State) -> Option<Change> {
            match self {
                Self::Down if state.level > 0.0 => {
                    Some(Change::Level((state.level - 0.05).max(0.0)))
                }
                Self::Up if state.level < 1.0 => Some(Change::Level((state.level + 0.05).min(1.0))),
                Self::Mute if !state.muted => Some(Change::Mute(true)),
                Self::Unmute if state.muted => Some(Change::Mute(false)),
                _ => None,
            }
        }
        pub(crate) fn confirms(self, before: State, after: State) -> bool {
            match self {
                Self::Down => after.level < before.level && after.muted == before.muted,
                Self::Up => after.level > before.level && after.muted == before.muted,
                Self::Mute => after.muted && after.level == before.level,
                Self::Unmute => !after.muted && after.level == before.level,
            }
        }
    }
    #[derive(Clone, Copy, PartialEq, Debug)]
    pub(crate) enum Change {
        Level(f32),
        Mute(bool),
    }
    #[derive(Clone, Copy, PartialEq, Debug)]
    pub(crate) enum Outcome {
        Applied(State),
        Stale,
        Unavailable,
        Unconfirmed,
    }
    impl Outcome {
        pub(crate) fn label(self) -> String {
            match self {
                Self::Applied(value) => format!("Подтверждено: {}", value.label()),
                Self::Stale => "Устройство или громкость изменились. Откройте меню снова.".into(),
                Self::Unavailable => "Громкость недоступна".into(),
                Self::Unconfirmed => "Изменение не подтверждено; повторов нет".into(),
            }
        }
    }
    pub(crate) fn plan(
        expected: &Snapshot,
        observed: &Snapshot,
        command: Command,
    ) -> Result<Change, Outcome> {
        if expected != observed {
            Err(Outcome::Stale)
        } else {
            command.change(expected.state).ok_or(Outcome::Stale)
        }
    }
    #[cfg(test)]
    mod tests {
        use super::*;
        #[test]
        fn volume_clamps_and_invalid_values_are_unavailable() {
            for n in [f32::NAN, f32::INFINITY, -0.01, 1.01] {
                assert!(State::new(n, false).is_none());
            }
            let s = State::new(0.03, true).unwrap();
            assert_eq!(s.label(), "Громкость Windows: 3% · звук выключен");
            assert!(s.muted() && s.level() == 0.03);
            assert_eq!(Command::Down.change(s), Some(Change::Level(0.0)));
            assert_eq!(
                Command::Up.change(State::new(0.98, false).unwrap()),
                Some(Change::Level(1.0))
            );
            assert_eq!(Command::Down.change(State::new(0.0, false).unwrap()), None);
            assert_eq!(Command::Up.change(State::new(1.0, false).unwrap()), None);
            assert_eq!(Command::Mute.change(s), None);
            assert_eq!(Command::Unmute.change(s), Some(Change::Mute(false)));
            assert_eq!(Command::from_menu(Command::Up as u32), Some(Command::Up));
            assert_eq!(Command::from_menu(0), None);
        }
        #[test]
        fn volume_exact_endpoint_and_state_and_confirmed_readback() {
            let state = State::new(0.5, false).unwrap();
            let a = Snapshot {
                endpoint: Box::new([1]),
                state,
            };
            let b = Snapshot {
                endpoint: Box::new([2]),
                state,
            };
            let c = Snapshot {
                endpoint: Box::new([1]),
                state: State::new(0.5, true).unwrap(),
            };
            assert_eq!(plan(&a, &b, Command::Up), Err(Outcome::Stale));
            assert_eq!(plan(&a, &c, Command::Mute), Err(Outcome::Stale));
            assert_eq!(plan(&a, &a, Command::Down), Ok(Change::Level(0.45)));
            assert!(Command::Down.confirms(state, State::new(0.45, false).unwrap()));
            assert!(!Command::Down.confirms(state, State::new(0.45, true).unwrap()));
            assert!(!Command::Up.confirms(state, state));
            assert!(Command::Mute.confirms(state, c.state));
            assert!(!Command::Mute.confirms(state, State::new(0.49, true).unwrap()));
            assert!(Outcome::Applied(c.state).label().contains("50%"));
            assert!(Outcome::Unavailable.label().contains("недоступна"));
            assert!(Outcome::Unconfirmed.label().contains("не подтверждено"));
        }
    }
}

// Default-disabled clipboard foundation; no listener registration.
pub(crate) mod clipboard;

pub(crate) mod clipboard_worker_wire;
