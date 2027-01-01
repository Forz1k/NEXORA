//! Loudness history for the music pill: peak values of the default output meter, about eleven
//! times a second and only while a playing track is visible. No audio is captured or stored.
use super::{Data, KillTimer, Raw, SetTimer, volume};
use std::ptr::null_mut;

pub(super) const WAVE_TICK: usize = 0x4e58_5756;
pub(super) const BARS: usize = 64;

#[derive(Default)]
pub(super) struct Wave {
    meter: Option<volume::Meter>,
    rest: u32,
    values: std::collections::VecDeque<f32>,
}
/// Silence after silence draws the same dots, so that frame is not worth painting.
fn unchanged(values: &std::collections::VecDeque<f32>, next: f32) -> bool {
    next == 0. && values.iter().all(|v| *v == 0.)
}
impl Data {
    /// Newest first. An empty history draws quiet dots, never an invented wave.
    pub(super) fn wave_values(&self) -> Vec<f32> {
        self.wave.borrow().values.iter().copied().collect()
    }
    /// Called from a paint that shows a playing track; one more reading follows.
    pub(super) fn arm_wave(&self) {
        self.wave_shown.set(true);
        if !self.wave_timer.get()
            && !self.behavior.get().reduced
            && !self.living.get().energy
            && !self.reference_scene()
            && !self.no_motion.get()
            && !self.system_reduced.get()
        {
            self.wave_timer
                .set(unsafe { SetTimer(self.window.get(), WAVE_TICK, 90, null_mut()) } != 0);
        }
    }
    pub(super) fn stop_wave(&self) {
        if self.wave_timer.replace(false) {
            unsafe { KillTimer(self.window.get(), WAVE_TICK) };
        }
        self.wave_shown.set(false);
        *self.wave.borrow_mut() = Wave::default();
    }
    pub(super) fn wave_tick(&self, w: Raw) {
        unsafe { KillTimer(w, WAVE_TICK) };
        if !self.wave_timer.replace(false) {
            return;
        }
        if self.reference_scene()
            || !self.wave_shown.get()
            || self.no_motion.get()
            || self.system_reduced.get()
            || self.behavior.get().reduced
            || self.living.get().energy
        {
            self.stop_wave();
            return;
        }
        let mut wave = self.wave.borrow_mut();
        if self.suppressed.get() || self.region_failed.get() || !self.playing() {
            *wave = Wave::default();
            drop(wave);
            self.redraw();
            return;
        }
        if wave.meter.is_none() {
            // A missing device is asked for again every few seconds, not on every tick.
            if wave.rest == 0 {
                wave.meter = volume::Meter::open();
                wave.rest = 40;
            } else {
                wave.rest -= 1;
            }
        }
        let peak = wave.meter.as_ref().map(volume::Meter::peak);
        if peak == Some(None) {
            wave.meter = None;
        }
        let next = peak.flatten().unwrap_or(0.);
        let same = unchanged(&wave.values, next);
        wave.values.push_front(next);
        wave.values.truncate(BARS);
        drop(wave);
        if same && self.wave_shown.get() {
            self.arm_wave();
            return;
        }
        self.redraw();
    }
    #[cfg(test)]
    pub(super) fn seed_wave(&self, values: &[f32]) {
        self.wave.borrow_mut().values = values.iter().copied().collect();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_repeated_silence_is_skipped() {
        let quiet = [0., 0.].into();
        assert!(unchanged(&quiet, 0.));
        assert!(!unchanged(&quiet, 0.2));
        assert!(
            !unchanged(&[0., 0.4].into(), 0.),
            "the wave still has to leave"
        );
        assert!(!unchanged(&[0.3, 0.3].into(), 0.3));
    }
}
