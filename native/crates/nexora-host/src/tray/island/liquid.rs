//! Logical geometry for one presented frame. Cursor distances always use the resting row.
use super::{
    Data, GetCursorPos, GetWindowRect, KillTimer, Point, Rect, SetTimer, layer::Shape, scene,
};
use std::{ptr::null_mut, time::Instant};
pub(super) const FIELD_TICK: usize = 0x4919;
#[link(name = "user32")]
unsafe extern "system" {
    fn GetAsyncKeyState(key: i32) -> i16;
}

#[derive(Default, Copy, Clone, Debug)]
struct Spring {
    x: f32,
    v: f32,
}
impl Spring {
    // Closed form critical damping. Retargeting changes neither x nor v.
    fn step(&mut self, to: f32, rate: f32, dt: f32) {
        let dx = self.x - to;
        let impulse = (self.v + rate * dx) * dt;
        let k = (-rate * dt).exp();
        self.x = to + (dx + impulse) * k;
        self.v = (self.v - rate * impulse) * k;
        if (self.x - to).abs() < 0.002 && self.v.abs() < 0.05 {
            self.x = to;
            self.v = 0.;
        }
    }
}
#[derive(Default, Copy, Clone)]
struct Field {
    x: Spring,
    y: Spring,
    power: Spring,
    press: Spring,
    light: Spring,
}
#[derive(Default, Copy, Clone)]
pub(super) struct Magnet {
    fields: [Field; 3],
    last: Option<Instant>,
    pub pressed: Option<usize>,
    pub blocked: bool,
    pub active: bool,
    pub interval: u32,
    sample_lost: bool,
}
pub(super) fn parts(layout: scene::CompactLayout) -> [Option<Rect>; 3] {
    [layout.media, Some(layout.core), layout.activity]
}
fn proximity(r: Rect, x: f32, y: f32) -> f32 {
    let radius = (r.b - r.t).min(r.r - r.l) as f32 * 0.5;
    let dx = (x - x.clamp(r.l as f32 + radius, r.r as f32 - radius)).abs();
    let gap = (dx.hypot(y - r.t as f32 - radius) - radius).max(0.);
    let t = (1. - gap / 78.).clamp(0., 1.);
    t * t * (3. - 2. * t)
}
impl Magnet {
    pub fn update(
        &mut self,
        now: Instant,
        row: scene::CompactLayout,
        point: Option<(f32, f32)>,
        strength: f32,
    ) -> bool {
        let dt = self.last.replace(now).map_or(0.016, |last| {
            now.saturating_duration_since(last).as_secs_f32().min(0.032)
        });
        self.active = false;
        let mut changed = false;
        for (i, slot) in parts(row).into_iter().enumerate() {
            let f = &mut self.fields[i];
            let mut targets = [0.; 5];
            if let (Some(r), Some((x, y))) = (slot, point) {
                let d = proximity(r, x, y);
                let force = d * strength;
                let u = ((2. * x - (r.l + r.r) as f32) / (r.r - r.l) as f32).clamp(-1., 1.);
                targets = [
                    9. * u * force,
                    ((y - 18.) / 32.).clamp(-1., 1.) * 3.5 * force,
                    force,
                    if self.pressed == Some(i) { 1. } else { 0. },
                    u * force,
                ];
            }
            let rate = if targets[2] > 0. { 36. } else { 26. };
            for (j, (s, to)) in [&mut f.x, &mut f.y, &mut f.power, &mut f.press, &mut f.light]
                .into_iter()
                .zip(targets)
                .enumerate()
            {
                let old = s.x;
                s.step(to, if j == 3 { 55. } else { rate }, dt);
                changed |= old != s.x;
                self.active |= s.x != to || s.v != 0.;
            }
        }
        changed
    }
    fn missing_sample(&mut self, now: Instant, row: scene::CompactLayout) -> (bool, u32) {
        self.pressed = None;
        self.blocked = true;
        self.sample_lost = true;
        let changed = self.update(now, row, None, 0.);
        (changed, if self.active { 32 } else { 160 })
    }
    fn resume_sample(&mut self, down: bool) {
        if self.sample_lost && !down {
            self.blocked = false;
            self.sample_lost = false;
        }
    }
    pub fn focus(&self, i: usize) -> (f32, f32) {
        let f = self.fields[i];
        (0.5 + 0.43 * f.light.x, f.power.x)
    }
    pub fn row(&self, layout: scene::CompactLayout, width: i32) -> scene::CompactLayout {
        let mut slots = parts(layout);
        for (i, slot) in slots.iter_mut().enumerate() {
            let Some(r) = slot else { continue };
            let f = self.fields[i];
            let stretch =
                ((r.r - r.l) as f32 * (0.028 * f.power.x - 0.018 * f.press.x)).round() as i32;
            if r.r - r.l < 44 {
                continue;
            }
            let dx = f.x.x.round() as i32;
            let dy = f.y.x.round() as i32;
            r.l = (r.l + dx - stretch).max(0);
            r.r = (r.r + dx + stretch).min(width);
            r.t = (dy - 0.max((f.power.x - f.press.x).round() as i32)).max(0);
            r.b += dy + (2.8 * f.power.x - 1.8 * f.press.x).round() as i32;
        }
        let core = slots[1].unwrap();
        if let Some(m) = &mut slots[0] {
            let shift = (m.r + 4 - core.l).max(0);
            m.r -= shift;
            m.l = (m.l - shift).max(0);
        }
        if let Some(a) = &mut slots[2] {
            let shift = (core.r + 4 - a.l).max(0);
            a.l += shift;
            a.r = (a.r + shift).min(width);
        }
        scene::CompactLayout {
            media: slots[0],
            core,
            activity: slots[2],
        }
    }
}
#[derive(Clone, Copy)]
pub(super) struct FrameGeometry {
    pub row: scene::CompactLayout,
    pub source: usize,
    pub panel: Rect,
    pub target: Rect,
    pub progress: f32,
    pub morph: bool,
    basis: Option<(Rect, f32, bool)>,
}
impl FrameGeometry {
    pub fn new(
        row: scene::CompactLayout,
        source: usize,
        target: Rect,
        progress: f32,
        morph: bool,
    ) -> Self {
        let source = if parts(row)[source].is_some() {
            source
        } else {
            1
        };
        let start = parts(row)[source].unwrap();
        let p = progress.clamp(0., 1.);
        let lerp = |a: i32, b: i32| a + ((b - a) as f32 * p).round() as i32;
        let panel = scene::rect(
            lerp(start.l, target.l),
            lerp(start.t, target.t),
            lerp(start.r, target.r),
            lerp(start.b, target.b),
        );
        Self {
            row,
            source,
            panel,
            target,
            progress: p,
            morph,
            basis: None,
        }
    }
    pub fn carry(&mut self, old: Self, opening: bool) {
        // A resized destination is a different layout, not a moving source in
        // the same layout. Re-evaluate the ordinary interpolation at the same
        // phase. Carrying the old panel at an unchanged phase would leave its
        // old size until another animation tick (or even the exact endpoint),
        // while the page buffer has already adopted the new size.
        if self.target.r - self.target.l != old.target.r - old.target.l
            || self.target.b - self.target.t != old.target.b - old.target.t
        {
            return;
        }
        // Keep geometry only if a playing source vanishes mid-flight. The painter
        // always consults current metadata and never resurrects a previous title.
        let lost = opening && old.source == 0 && self.row.media.is_none();
        if opening && old.source == 0 && self.row.media.is_none() && old.row.media.is_some() {
            self.row.media = old.row.media;
            self.source = 0;
        }
        let source = parts(self.row)[self.source].unwrap();
        let dx = (self.target.l + self.target.r - old.target.l - old.target.r) / 2;
        let changed = self.target != old.target
            || self.source != old.source
            || (lost && old.basis.is_none())
            || parts(old.row)[old.source] != Some(source);
        self.basis = if changed || old.basis.is_some_and(|(_, _, dir)| dir != opening) {
            let mut panel = old.panel;
            panel.l += dx;
            panel.r += dx;
            Some((panel, old.progress, opening))
        } else {
            old.basis
        };
        if let Some((r, p, _)) = self.basis {
            let end = if opening { self.target } else { source };
            let q = if opening {
                (self.progress - p) / (1. - p).max(0.0001)
            } else {
                (p - self.progress) / p.max(0.0001)
            };
            let mix = |a, b| a + ((b - a) as f32 * q.clamp(0., 1.)).round() as i32;
            self.panel = scene::rect(
                mix(r.l, end.l),
                mix(r.t, end.t),
                mix(r.r, end.r),
                mix(r.b, end.b),
            );
        }
    }
    pub fn compact(self) -> bool {
        !self.morph && self.progress == 0.
    }
    // Retire a neighbour before the expanding rim touches it. Fading a whole
    // black glass capsule through white-grey on a light desktop looks like a ghost.
    pub fn sibling_visible(self, i: usize) -> bool {
        if i == self.source || self.progress >= 0.20 {
            return false;
        }
        let Some(r) = parts(self.row)[i] else {
            return false;
        };
        r.r + 3 <= self.panel.l || self.panel.r + 3 <= r.l
    }
    pub fn siblings(self) -> f32 {
        if (0..3).any(|i| self.sibling_visible(i)) {
            1. - self.progress * 0.8
        } else {
            0.
        }
    }
    pub fn page_origin(self) -> i32 {
        (self.panel.r - (self.target.r - self.target.l)).clamp(0, 2 * self.target.l.max(0) + 1)
    }
    /// Keep a row's caption clear of the *current* shared glyph instead of
    /// assuming that it has already landed in the final icon column.
    #[cfg(any(feature = "gsmtc-media", test))]
    pub fn caption_after(self, rest: i32, x: i32, size: i32, padding: i32) -> i32 {
        rest.max(x - self.page_origin() + size + padding)
    }
    pub fn timer_icon(self, d: &Data) -> (i32, i32, i32) {
        let start = self.row.activity.unwrap_or(self.row.core);
        let size = 16 + (12. * self.progress).round() as i32;
        let origin =
            if (d.privacy_fixture() != 0 || d.has_privacy_pill()) && start.r - start.l >= 175 {
                start.r - 44
            } else {
                start.l + 11
            };
        let (x, y) = self.shared_icon(
            origin,
            (start.t + start.b) / 2 - 8,
            18,
            d.fit_y(79),
            size,
            d.fit_y(67),
        );
        (x, y, size)
    }
    /// Travel in the upper lane until the destination row has vertical room,
    /// then settle into it. The row can lead with this icon while its left edge
    /// is still moving; the caller reserves the caption space independently.
    pub fn shared_icon(
        self,
        from_x: i32,
        from_y: i32,
        end_x: i32,
        end_y: i32,
        size: i32,
        row_top: i32,
    ) -> (i32, i32) {
        let p = self.progress;
        let dest = self.page_origin() + end_x;
        let guard = 9;
        let left = self.panel.l + guard;
        let right = (self.panel.r - size - guard).max(left);
        let x = (from_x as f32 + (dest - from_x) as f32 * (1. - (1. - p).powi(3))).round() as i32;
        let x = x.clamp(left, right);
        let clearance = (end_y + size + 5 - row_top).max(1);
        let room = ((self.panel.b - row_top) as f32 / clearance as f32).clamp(0., 1.);
        let landing = room * room * (3. - 2. * room);
        let upper = (row_top - size - 8).min(end_y);
        let y = from_y as f32
            + (upper as f32 + (end_y - upper) as f32 * landing - from_y as f32)
                * (1. - (1. - p).powi(2));
        (
            x,
            (y.round() as i32).clamp(
                self.panel.t + 2,
                (self.panel.b - size - 3).max(self.panel.t + 2),
            ),
        )
    }
}
impl Data {
    pub(super) fn shape(&self, r: Rect, progress: f32) -> Shape {
        // A single shape has one workspace DPI. Keep the same integer rounding as dip(),
        // then release the sampled value; next shape re-reads HWND DPI and current look scale.
        let dpi = self.dpi() as i32;
        let dp = |v| (v * dpi + 48) / 96;
        let area = scene::rect(dp(r.l), dp(r.t), dp(r.r), dp(r.b));
        let radius = ((area.b - area.t).min(area.r - area.l) as f32 * 0.5).min(dp(20) as f32);
        Shape {
            area,
            radius: if progress == 0. {
                (area.b - area.t).min(area.r - area.l) as f32 * 0.5
            } else {
                radius
            },
        }
    }
    pub(super) fn capsule_at(&self, x: i32, y: i32) -> Option<usize> {
        let frame = self.frame.get()?;
        if frame.morph && self.shape(frame.panel, frame.progress).cover(x, y) > 0 {
            return Some(frame.source);
        }
        if !frame.compact() && (!frame.morph || frame.siblings() == 0.) {
            return None;
        }
        parts(frame.row).into_iter().enumerate().position(|(i, r)| {
            (!frame.morph || frame.sibling_visible(i))
                && r.is_some_and(|r| self.shape(r, 0.).cover(x, y) > 0)
        })
    }
    pub(super) fn field_allowed(&self) -> bool {
        !self.suppressed.get()
            && !self.region_failed.get()
            && !self.passthrough.get()
            && !self.flat.get()
            && !self.no_motion.get()
            && !self.system_reduced.get()
            && !self.behavior.get().reduced
            && self.behavior.get().magnet > 0
            && !super::high_contrast()
    }
    pub(super) fn sync_field(&self, interval: u32) {
        let mut m = self.magnet.get();
        if interval != m.interval {
            let w = self.window.get();
            m.interval = if interval == 0 {
                unsafe { KillTimer(w, FIELD_TICK) };
                0
            } else if unsafe { SetTimer(w, FIELD_TICK, interval, null_mut()) } != 0 {
                interval
            } else {
                0
            };
            self.magnet.set(m);
        }
    }
    pub(super) fn field_tick(&self) {
        if !self.field_allowed()
            || self.curve.get().to != 0.
            || self.curve.get().animating(Instant::now())
        {
            self.sync_field(0);
            return;
        }
        let mut pt = Point::default();
        let mut bounds = Rect::default();
        if unsafe { GetCursorPos(&mut pt) } == 0
            || unsafe { GetWindowRect(self.window.get(), &mut bounds) } == 0
        {
            self.dwell.set(None);
            self.cancel_compact_press();
            let mut m = self.magnet.get();
            let (changed, interval) = m.missing_sample(
                Instant::now(),
                self.rest_layout(self.logical(self.size.get().0)),
            );
            self.magnet.set(m);
            self.sync_field(interval);
            if changed {
                self.paint_layout(true);
            }
            return;
        }
        let (x, y) = (pt.x - bounds.l, pt.y - bounds.t);
        let mut m = self.magnet.get();
        let down = unsafe { GetAsyncKeyState(1) } < 0;
        m.resume_sample(down);
        if !down {
            m.pressed = None;
        }
        if down && m.pressed.is_none() {
            m.blocked = true;
        }
        let row = self.rest_layout(self.logical(bounds.r - bounds.l));
        let scale = 96. / self.dpi() as f32;
        let point = (x as f32 * scale, y as f32 * scale);
        let near = parts(row)
            .into_iter()
            .flatten()
            .any(|r| proximity(r, point.0, point.1) > 0.);
        if !down && !near {
            m.blocked = false;
        }
        let changed = m.update(
            Instant::now(),
            row,
            (!m.blocked).then_some(point),
            self.behavior.get().magnet as f32 / 100.,
        );
        self.magnet.set(m);
        self.sync_field(if m.active {
            15
        } else if near {
            30
        } else {
            50
        });
        if changed {
            self.paint_layout(true);
        }
        if let Some((i, at)) = self.dwell.get()
            && at.elapsed().as_millis() >= 155
        {
            self.dwell.set(None);
            if self.capsule_at(x, y) == Some(i) && !down {
                self.preview(x, y);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;

    #[test]
    fn attracts_before_hit_tracks_across_and_settles_at_rest() {
        let row = scene::compact_layout(604, false, false);
        let mut m = Magnet::default();
        let mut now = Instant::now();
        for (x, side) in [(415., 1), (180., -1)] {
            for _ in 0..14 {
                now += Duration::from_millis(16);
                m.update(now, row, Some((x, 28.)), 1.);
            }
            let r = m.row(row, 604).core;
            assert!((r.r + r.l - 604) * side > 5);
            assert!((189..=200).contains(&(r.r - r.l)));
            assert_eq!(
                super::Shape {
                    area: r,
                    radius: 18.
                }
                .cover(x as i32, 28),
                0
            );
        }
        for _ in 0..80 {
            now += Duration::from_millis(16);
            m.update(now, row, None, 1.);
        }
        assert_eq!(m.row(row, 604).core, row.core);
        assert!(!m.active);
    }

    #[test]
    fn missing_input_releases_attraction_disarms_press_and_slows_polling() {
        let row = scene::compact_layout(604, false, false);
        let mut m = Magnet::default();
        let mut now = Instant::now();
        for _ in 0..18 {
            now += Duration::from_millis(16);
            m.update(now, row, Some((399., 23.)), 1.);
        }
        assert_ne!(m.row(row, 604).core, row.core);
        m.pressed = Some(1);
        let mut interval = 0;
        for _ in 0..100 {
            now += Duration::from_millis(32);
            interval = m.missing_sample(now, row).1;
        }
        assert_eq!(interval, 160);
        assert_eq!(m.row(row, 604).core, row.core);
        assert!(m.blocked && m.pressed.is_none());
        m.resume_sample(true);
        assert!(m.blocked);
        m.resume_sample(false);
        assert!(!m.blocked && !m.sample_lost);
    }

    #[test]
    fn no_feedback_or_collisions_on_fast_sweeps() {
        for width in [1, 16, 120, 300, 420, 604, 640] {
            let row = scene::compact_layout_sized(width, 200, 200);
            let mut m = Magnet::default();
            let mut now = Instant::now();
            for x in (-50..width + 50).step_by(3) {
                now += Duration::from_millis(12);
                m.update(now, row, Some((x as f32, 18.)), 1.);
                let moved = m.row(row, width);
                for r in moved.rects() {
                    assert!(r.l >= 0 && r.r <= width && r.r > r.l);
                }
                if let Some(a) = moved.activity {
                    assert!(a.l >= moved.core.r + 4);
                }
                if let Some(a) = moved.media {
                    assert!(a.r <= moved.core.l - 4);
                }
            }
        }
    }

    #[test]
    fn losing_source_keeps_screen_position_and_converges() {
        let row = scene::compact_layout(640, true, true);
        let missing = scene::compact_layout(640, false, true);
        let end = scene::rect(0, 0, 640, 450);
        for t in [0.1, 0.25, 0.4] {
            let old = FrameGeometry::new(row, 0, end, t, true);
            let mut next = FrameGeometry::new(missing, 0, end, t, true);
            next.carry(old, true);
            assert_eq!(next.panel, old.panel);
            let mut last = FrameGeometry::new(missing, 0, end, 1., true);
            last.carry(next, true);
            assert_eq!(last.panel, end);
        }
    }

    #[test]
    fn destination_resize_rebases_without_retaining_a_wrong_size_panel() {
        // The real renderer selects the maximum of the compact window and
        // destination widths. At an unchanged late phase a 640 -> 340 resize
        // must never preserve the old 630-DIP panel with a 340-DIP page.
        let compact = 604;
        let cases = [
            (640, 552, 0.98),
            (340, 552, 0.98),
            (340, 468, 0.98),
            (340, 388, 0.98),
            (340, 348, 0.98),
            (408, 552, 0.9),
            (640, 552, 0.98),
        ];
        for source in 0..3 {
            for opening in [true, false] {
                let mut previous: Option<FrameGeometry> = None;
                for (width, height, progress) in cases {
                    let viewport = compact.max(width);
                    let row = scene::compact_layout(viewport, true, true);
                    let left = (viewport - width) / 2;
                    let fresh = FrameGeometry::new(
                        row,
                        source,
                        scene::rect(left, 0, left + width, height),
                        progress,
                        true,
                    );
                    let mut next = fresh;
                    if let Some(old) = previous {
                        next.carry(old, opening);
                        assert_eq!(
                            next.panel, fresh.panel,
                            "old destination carried across resize"
                        );
                        assert!(next.basis.is_none());
                    }
                    assert!(
                        next.panel.l >= 0 && next.panel.r <= viewport && next.panel.b <= height
                    );
                    previous = Some(next);
                }
            }
        }
    }

    #[test]
    fn neighbours_retire_before_collision_without_bleaching_into_wallpaper() {
        let row = scene::compact_layout(640, true, true);
        let target = scene::rect(0, 0, 640, 450);
        for origin in 0..3 {
            for i in 0..=100 {
                let g = FrameGeometry::new(row, origin, target, i as f32 / 100., true);
                for (j, r) in parts(row).into_iter().enumerate() {
                    if g.sibling_visible(j) {
                        let r = r.unwrap();
                        assert!(r.r + 3 <= g.panel.l || g.panel.r + 3 <= r.l);
                        assert!(g.siblings() >= 0.84);
                    }
                }
            }
        }
        let end = FrameGeometry::new(row, 2, scene::rect(55, 0, 585, 287), 1., true);
        assert_eq!(end.shared_icon(460, 10, 31, 181, 16, 170), (86, 181));
        assert_eq!(end.shared_icon(460, 10, 18, 79, 28, 67), (73, 79));
        assert_eq!(end.caption_after(57, 73, 28, 8), 57);
        let flight = FrameGeometry::new(row, 2, scene::rect(55, 0, 585, 287), 0.85, true);
        let (x, _) = flight.shared_icon(460, 10, 18, 79, 26, 67);
        assert!(flight.caption_after(57, x, 26, 8) + flight.page_origin() >= x + 26 + 8);
    }
    #[test]
    fn every_capsule_morphs_from_its_own_deformation() {
        let row = scene::compact_layout(640, true, true);
        let end = scene::rect(0, 0, 640, 552);
        for (i, slot) in parts(row).into_iter().enumerate() {
            assert_eq!(
                FrameGeometry::new(row, i, end, 0., true).panel,
                slot.unwrap()
            );
            let mut previous = slot.unwrap();
            for step in 1..=100 {
                let g = FrameGeometry::new(row, i, end, step as f32 / 100., true);
                assert!(
                    g.panel.l <= previous.l && g.panel.r >= previous.r && g.panel.b >= previous.b
                );
                previous = g.panel;
            }
            assert_eq!(previous, end);
        }
    }
}

/// Only retain geometry, never the previous track, privacy status or clipboard text.
#[derive(Default, Clone, Copy)]
pub(super) struct SideMotion {
    start: Option<Instant>,
    from: i32,
    goal: i32,
    width: i32,
    pub alpha: u32,
}
impl SideMotion {
    pub fn update(&mut self, now: Instant, goal: i32, animate: bool) -> bool {
        if self.goal != goal {
            self.start = Some(now);
            self.goal = goal;
            self.from = self.width;
        }
        let t = self.start.filter(|_| animate).map_or(1., |at| {
            (now.saturating_duration_since(at).as_secs_f32() / 0.265).min(1.)
        });
        let k = t * t * (3. - 2. * t);
        self.alpha = if goal == 0 {
            ((1. - k) * 255.) as u32
        } else if self.from == 0 {
            (k * 255.) as u32
        } else {
            255
        };
        let start = if self.from == 0 {
            goal * 3 / 4
        } else {
            self.from
        };
        let end = if goal == 0 { self.from * 3 / 4 } else { goal };
        self.width = if t == 1. {
            goal
        } else {
            start + ((end - start) as f32 * k).round() as i32
        };
        if t == 1. {
            self.start = None;
        }
        self.start.is_some()
    }
    pub fn moving(&self) -> bool {
        self.start.is_some()
    }
    pub fn visible_width(self) -> i32 {
        if self.alpha < 5 { 0 } else { self.width }
    }
}
