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
impl Data {
    /// Newest first. An empty history draws quiet dots, never an invented wave.
    pub(super) fn wave_values(&self) -> Vec<f32> {
        self.wave.borrow().values.iter().copied().collect()
    }
    /// Called from a paint that shows a playing track; one more reading follows.
    pub(super) fn arm_wave(&self) {
        if !self.reference_scene() && !self.no_motion.get() && !self.system_reduced.get() {
            unsafe { SetTimer(self.window.get(), WAVE_TICK, 90, null_mut()) };
        }
    }
    pub(super) fn wave_tick(&self, w: Raw) {
        unsafe { KillTimer(w, WAVE_TICK) };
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
        wave.values.push_front(peak.flatten().unwrap_or(0.));
        wave.values.truncate(BARS);
        drop(wave);
        self.redraw();
    }
    #[cfg(test)]
    pub(super) fn seed_wave(&self, values: &[f32]) {
        self.wave.borrow_mut().values = values.iter().copied().collect();
    }
}
