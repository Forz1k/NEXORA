//! Two cheap system-wide counters for the visible Home page: processor time and physical memory.
//! Bounded in-memory CPU/RAM series only while the Home or PC page is visible. No process list/GPU query. Reading stops with the page.
use super::{Data, KillTimer, Raw, SetTimer};
use std::ptr::null_mut;
use std::time::{Duration, Instant};

pub(super) const LOAD_TICK: usize = 0x4e58_4c44;
const INTERVAL: Duration = Duration::from_millis(900);

#[derive(Clone, Copy, Default)]
pub(super) struct HomeLoad {
    /// Tenths of a percent between the two latest observations.
    pub(super) cpu: Option<u32>,
    /// Used and total bytes.
    pub(super) memory: Option<(u64, u64)>,
    seen: Option<(Instant, u64, u64)>,
}

#[derive(Default)]
pub(super) struct History(std::collections::VecDeque<(Option<u32>, Option<u32>)>);
impl History {
    pub fn push(&mut self, cpu: Option<u32>, ram: Option<u32>) {
        self.0
            .push_back((cpu.filter(|v| *v <= 1000), ram.filter(|v| *v <= 1000)));
        if self.0.len() > 24 {
            self.0.pop_front();
        }
    }
    pub fn series(&self, ram: bool) -> Vec<Option<u32>> {
        self.0.iter().map(|v| if ram { v.1 } else { v.0 }).collect()
    }
}
#[repr(C)]
struct MemoryStatus {
    length: u32,
    load: u32,
    total: u64,
    available: u64,
    rest: [u64; 5],
}
#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetSystemTimes(idle: *mut u64, kernel: *mut u64, user: *mut u64) -> i32;
    fn GlobalMemoryStatusEx(status: *mut MemoryStatus) -> i32;
}
#[cfg(not(test))]
#[link(name = "shell32")]
unsafe extern "system" {
    fn ShellExecuteW(
        owner: Raw,
        verb: *const u16,
        file: *const u16,
        arguments: *const u16,
        folder: *const u16,
        show: i32,
    ) -> Raw;
}

/// Decorative cache is optional. If physical memory is scarce or the OS cannot
/// report it, use the static contour rather than retaining extra full-frame buffers.
pub(super) fn cache_memory_available() -> bool {
    let mut status = MemoryStatus {
        length: size_of::<MemoryStatus>() as u32,
        load: 0,
        total: 0,
        available: 0,
        rest: [0; 5],
    };
    (unsafe { GlobalMemoryStatusEx(&mut status) } != 0)
        && status.available <= status.total
        && status.available >= 256 * 1024 * 1024
        && status.load < 98
}
fn observe(before: HomeLoad) -> HomeLoad {
    let now = Instant::now();
    if before
        .seen
        .is_some_and(|(at, _, _)| now.duration_since(at) < INTERVAL)
    {
        return before;
    }
    let (mut idle, mut kernel, mut user) = (0u64, 0u64, 0u64);
    let mut next = HomeLoad::default();
    if unsafe { GetSystemTimes(&mut idle, &mut kernel, &mut user) } != 0 {
        // Kernel time already includes idle time.
        let total = kernel.wrapping_add(user);
        next.seen = Some((now, idle, total));
        next.cpu = before.seen.and_then(|(at, old_idle, old_total)| {
            let span = total.checked_sub(old_total).filter(|v| *v > 0)?;
            let rest = idle.checked_sub(old_idle)?.min(span);
            (now.duration_since(at) < Duration::from_secs(10))
                .then(|| ((span - rest) as u128 * 1000 / span as u128) as u32)
        });
    }
    let mut status = MemoryStatus {
        length: size_of::<MemoryStatus>() as u32,
        load: 0,
        total: 0,
        available: 0,
        rest: [0; 5],
    };
    if unsafe { GlobalMemoryStatusEx(&mut status) } != 0 && status.total >= status.available {
        next.memory = Some((status.total - status.available, status.total));
    }
    next
}

impl Data {
    /// Called while the Home page is being painted. Arms one follow-up reading.
    pub(super) fn home_load(&self) -> HomeLoad {
        #[cfg(test)]
        if self.reference_clock.get().is_some() {
            // Labelled synthetic numbers of the hosted reference frames only.
            return HomeLoad {
                cpu: Some(50),
                memory: Some((15_461_882_265, 34_359_738_368)),
                seen: None,
            };
        }
        let allowed = matches!(self.page.get(), super::Page::Home | super::Page::Pc)
            && self.curve.get().to == 1.
            && self.frame.get().is_some_and(|g| !g.compact() && !g.morph)
            && self.focus_pointer_available(self.window.get())
            && !self.suspended.get();
        if !allowed {
            return self.home_load.get();
        }
        let now = Instant::now();
        if self
            .load_attempt
            .get()
            .is_none_or(|last| now.saturating_duration_since(last) >= INTERVAL)
        {
            self.load_attempt.set(Some(now));
            let next = observe(self.home_load.get());
            self.home_load.set(next);
            let ram = next.memory.and_then(|(used, total)| {
                (total > 0 && used <= total).then(|| (used as u128 * 1000 / total as u128) as u32)
            });
            self.load_history.borrow_mut().push(next.cpu, ram);
        }
        let next = self.home_load.get();
        let delay = if next.cpu.is_none() { 1000 } else { 2000 };
        // Ambient/RGB redraw is not permission to rearm an existing Win32 timer.
        if !self.load_timer.get() {
            self.load_timer
                .set(unsafe { SetTimer(self.window.get(), LOAD_TICK, delay, null_mut()) } != 0);
        }
        next
    }
    pub(super) fn stop_load(&self) {
        if self.load_timer.replace(false) {
            unsafe { KillTimer(self.window.get(), LOAD_TICK) };
        }
        self.home_load.set(HomeLoad::default());
        self.load_attempt.set(None);
        *self.load_history.borrow_mut() = History::default();
    }
    pub(super) fn home_load_tick(&self, w: Raw) {
        unsafe { KillTimer(w, LOAD_TICK) };
        if !self.load_timer.replace(false) {
            return;
        }
        if matches!(self.page.get(), super::Page::Home | super::Page::Pc)
            && self.curve.get().to == 1.
            && !self.suppressed.get()
            && !self.suspended.get()
        {
            self.redraw();
        } else {
            self.stop_load();
        }
    }
}

/// Opens one fixed Windows page after the owner's click. The hosted tests never launch it.
pub(super) fn open_settings(link: super::scene::SettingsLink) {
    let _uri = link.uri();
    #[cfg(not(test))]
    unsafe {
        ShellExecuteW(
            null_mut(),
            super::wide("open").as_ptr(),
            super::wide(_uri).as_ptr(),
            std::ptr::null(),
            std::ptr::null(),
            1,
        );
    }
}

#[cfg(test)]
#[test]
fn history_bounds_and_missing_do_not_turn_into_zero() {
    let mut h = History::default();
    for i in 0..30 {
        h.push(Some(i), None);
    }
    assert_eq!(h.series(false).len(), 24);
    assert_eq!(h.series(false)[0], Some(6));
    h.push(Some(1001), Some(0));
    assert_eq!(h.series(false).last(), Some(&None));
    assert_eq!(h.series(true).last(), Some(&Some(0)));
}
