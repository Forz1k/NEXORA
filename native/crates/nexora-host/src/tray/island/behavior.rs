//! Optional owner-selected behavior and contour. A separate fixed-name file keeps the
//! five-field appearance format stable for previously installed builds. No paths or text.
use std::time::{Duration, Instant};
/// One monotonic continuous phase. Larger surfaces slow fractional phase rate
/// via the square root of the real perimeter ratio; no reset on morph or page.
#[derive(Clone, Copy, Debug)]
pub(super) struct FlowClock {
    at: Instant,
    phase: f32,
}
impl FlowClock {
    pub fn new(now: Instant) -> Self {
        Self { at: now, phase: 0. }
    }
    #[cfg(all(test, feature = "gsmtc-media"))]
    pub fn diagnostic(self) -> (Instant, f32) {
        (self.at, self.phase)
    }
    pub fn advance(
        &mut self,
        now: Instant,
        speed: u32,
        reverse: bool,
        ratio: f32,
        allowed: bool,
    ) -> f32 {
        let dt = now
            .saturating_duration_since(self.at)
            .as_secs_f32()
            .min(0.2);
        if now >= self.at {
            self.at = now;
        }
        if allowed {
            let direction = if reverse { -1. } else { 1. };
            let rate = speed as f32 / 100. / 4. * ratio.clamp(0.12, 1.).sqrt();
            self.phase = (self.phase + dt * rate * direction).rem_euclid(1.);
        }
        self.phase
    }
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(super) struct Behavior {
    pub auto_leave: bool,
    pub keep_open: bool,
    pub border: u8,
    pub speed: u32,
    pub brightness: u32,
    pub glow: u32,
    pub thickness: u32,
    pub reverse: bool,
    pub compact: bool,
    pub expanded: bool,
    pub reduced: bool,
    pub magnet: u32,
}
impl Default for Behavior {
    fn default() -> Self {
        Self {
            auto_leave: false,
            keep_open: false,
            border: 0,
            speed: 100,
            brightness: 75,
            glow: 40,
            thickness: 1,
            reverse: false,
            compact: true,
            expanded: true,
            reduced: false,
            magnet: 100,
        }
    }
}
/// An owned-window cursor sample only. Retarget from its interpolated value;
/// decorative lighting never changes click coordinates or captures the desktop.
#[derive(Clone, Copy, Debug)]
pub(super) struct CursorGlow {
    from: (f32, f32, f32),
    to: (f32, f32, f32),
    since: Instant,
}
impl CursorGlow {
    pub fn new(now: Instant) -> Self {
        Self {
            from: (0., 0., 0.),
            to: (0., 0., 0.),
            since: now,
        }
    }
    pub fn sample(self, now: Instant) -> ((f32, f32, f32), bool) {
        let span = if self.to.2 == 0. { 0.22 } else { 0.13 };
        let t = (now.saturating_duration_since(self.since).as_secs_f32() / span).clamp(0., 1.);
        let e = t * t * (3. - 2. * t);
        let mix = |a, b| a + (b - a) * e;
        (
            (
                mix(self.from.0, self.to.0),
                mix(self.from.1, self.to.1),
                mix(self.from.2, self.to.2),
            ),
            t < 1. && self.from != self.to,
        )
    }
    pub fn retarget(&mut self, now: Instant, point: Option<(i32, i32)>) -> bool {
        let (from, _) = self.sample(now);
        let to = point.map_or((from.0, from.1, 0.), |(x, y)| (x as f32, y as f32, 1.));
        if self.to == to {
            return false;
        }
        self.from = if from.2 < 0.001 && point.is_some() {
            (to.0, to.1, 0.)
        } else {
            from
        };
        self.to = to;
        self.since = now;
        true
    }
}
#[derive(Clone, Copy, Debug)]
pub(super) struct TabMotion {
    from: f32,
    to: f32,
    at: Instant,
}
impl TabMotion {
    pub fn new(from: f32, to: f32, at: Instant) -> Self {
        Self { from, to, at }
    }
    // For a distant tab keep the selection at its destination and fade its
    // face in; sweeping a filled pill over unrelated labels implies selection.
    pub fn selection(self, now: Instant) -> (f32, u32) {
        if (self.to - self.from).abs() <= 1.001 {
            return (self.sample(now).0, 100);
        }
        let p = (now.saturating_duration_since(self.at).as_secs_f32() / 0.11).clamp(0., 1.);
        (self.to, (100. * p * p * (3. - 2. * p)).round() as u32)
    }
    pub fn sample(self, now: Instant) -> (f32, bool) {
        let p = (now.saturating_duration_since(self.at).as_secs_f32() / 0.17).clamp(0., 1.);
        let t = p * p * (3. - 2. * p);
        (
            self.from + (self.to - self.from) * t,
            p < 1. && self.from != self.to,
        )
    }
}
/// Separate versioned preferences preserve the original behavior wire and rollback.
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(super) struct Living {
    pub preset: u32,
    pub outer: u32,
    pub inner: u32,
    pub ambient: u32,
    pub ambient_speed: u32,
    pub cursor: u32,
    pub micro: bool,
    pub energy: bool,
}
impl Default for Living {
    fn default() -> Self {
        Self::preset(0)
    }
}
impl Living {
    pub fn preset(id: u32) -> Self {
        let (outer, inner, ambient, ambient_speed, cursor, micro, energy) = match id {
            1 => (28, 24, 22, 75, 22, true, false),  // Obsidian
            2 => (86, 68, 72, 105, 48, true, false), // Liquid RGB
            3 => (60, 50, 62, 100, 40, true, false), // Adaptive
            4 => (12, 10, 0, 60, 0, false, true),    // Minimal
            _ => (68, 48, 55, 85, 35, true, false),  // Aurora Signature
        };
        Self {
            preset: id.min(4),
            outer,
            inner,
            ambient,
            ambient_speed,
            cursor,
            micro,
            energy,
        }
    }
    pub fn parse(text: &str) -> Option<Self> {
        let mut t = text.split_ascii_whitespace();
        if t.next()? != "nexora-island-living" || t.next()? != "1" {
            return None;
        }
        let mut v = [0u32; 8];
        for x in &mut v {
            *x = t.next()?.parse().ok()?;
        }
        let [
            preset,
            outer,
            inner,
            ambient,
            ambient_speed,
            cursor,
            micro,
            energy,
        ] = v;
        (t.next().is_none()
            && preset <= 4
            && [outer, inner, ambient, cursor]
                .into_iter()
                .all(|x| x <= 100)
            && (25..=200).contains(&ambient_speed)
            && micro <= 1
            && energy <= 1)
            .then_some(Self {
                preset,
                outer,
                inner,
                ambient,
                ambient_speed,
                cursor,
                micro: micro == 1,
                energy: energy == 1,
            })
    }
    pub fn load() -> Self {
        super::look::profile_text("island-living-glass.txt")
            .and_then(|v| Self::parse(&v))
            .unwrap_or_default()
    }
    /// Ambient is a separate, low-frequency clock; never use capture data for it.
    pub fn ambient_phase(self, elapsed: Duration) -> f32 {
        (elapsed.as_secs_f64() * self.ambient_speed as f64 / 100. / 15.).rem_euclid(1.) as f32
    }
}
impl Behavior {
    pub fn visual(self, progress: f32, living: Living) -> Self {
        let p = progress.clamp(0., 1.);
        let visibility =
            (if self.compact { 1. - p } else { 0. }) + (if self.expanded { p } else { 0. });
        Self {
            brightness: (self.brightness as f32 * visibility).round() as u32,
            glow: (self.glow as f32 + (living.outer as f32 - self.glow as f32) * p).round() as u32,
            ..self
        }
    }
    pub fn parse(text: &str) -> Option<Self> {
        let mut words = text.split_ascii_whitespace();
        if words.next()? != "nexora-island-behavior" || words.next()? != "1" {
            return None;
        }
        let mut p = [0u32; 11];
        for n in &mut p {
            *n = words.next()?.parse().ok()?;
        }
        let [
            auto,
            pin,
            border,
            speed,
            brightness,
            glow,
            thickness,
            reverse,
            compact,
            expanded,
            reduced,
        ] = p;
        let magnet = words.next().map_or(Some(100), |x| x.parse::<u32>().ok())?;
        (magnet <= 100
            && words.next().is_none()
            && [auto, pin, reverse, compact, expanded, reduced]
                .into_iter()
                .all(|v| v <= 1)
            && border <= 14
            && (25..=200).contains(&speed)
            && brightness <= 100
            && glow <= 100
            && (1..=3).contains(&thickness))
        .then_some(Self {
            auto_leave: auto != 0,
            keep_open: pin != 0,
            border: border as u8,
            speed,
            brightness,
            glow,
            thickness,
            reverse: reverse != 0,
            compact: compact != 0,
            expanded: expanded != 0,
            reduced: reduced != 0,
            magnet,
        })
    }
    pub fn load() -> Self {
        super::look::profile_text("island-behavior.txt")
            .and_then(|v| Self::parse(&v))
            .unwrap_or_default()
    }
    pub fn enabled(self, expanded: bool) -> bool {
        self.border != 0
            && self.brightness != 0
            && if expanded {
                self.expanded
            } else {
                self.compact
            }
    }
    #[cfg(test)]
    pub fn phase(self, elapsed: Duration) -> f32 {
        let p = (elapsed.as_secs_f64() * self.speed as f64 / 100. / 4.).rem_euclid(1.) as f32;
        if self.reverse { 1. - p } else { p }
    }
    /// Opaque color with separately bounded opacity, sampled continuously on cyclic palettes.
    #[cfg(test)]
    pub fn color(self, at: f32, phase: f32) -> (u32, u32) {
        self.color_context(at, phase, None)
    }
    /// For explicit Album Colors only: genuine current artwork-derived tint.
    /// No snapshot or media provider is opened by the decorative renderer.
    pub fn color_context(self, at: f32, phase: f32, album: Option<u32>) -> (u32, u32) {
        if self.border == 0 {
            return (0, 0);
        }
        let album_palette = album.map(|t| {
            let tint = t & 0xffffff;
            let mix = |a: u32, b: u32, percent: u32| {
                [16, 8, 0].into_iter().fold(0u32, |out, shift| {
                    let x = (a >> shift) & 255;
                    let y = (b >> shift) & 255;
                    out | (((x * (100 - percent) + y * percent) / 100) << shift)
                })
            };
            [
                mix(tint, 0xffffff, 30),
                mix(tint, 0x6d9af4, 35),
                mix(tint, 0xe6b4ff, 42),
            ]
        });
        let colors: &[u32] = match self.border {
            1 => &[0x9a6cff, 0x469bff, 0x4de7cd],
            2 => &[0xf9a35c, 0xf866af, 0x8660eb],
            3 => &[0x3968da, 0x4fbeff, 0x35ddc8],
            4 => &[0xf954ff, 0x4067ff, 0x35ffc4],
            5 => &[0xfe4c5b, 0xf6b740, 0x77e657, 0x42dada, 0x557bff, 0xd254f0],
            6 => &[0x9b70fb, 0x594bc3, 0x7dc8fa, 0xcdc8ff, 0x8062df],
            7 => &[0xb6a1ff],
            8 => &[0x9180ef, 0x7fdfff, 0xc7efff],
            9 => &[0xa786ff, 0x6ca9f4, 0x86e9dc, 0xd6bdff],
            10 => &[0x6250d9, 0x7ca7fa, 0xe3bfff],
            11 => &[0xff7245, 0xffc761, 0xffedab, 0xf57951],
            12 => &[0x62cbff, 0xd3f8ff, 0x62f1e8, 0x6597fc],
            13 => &[0x9a81f7],
            14 => album_palette
                .as_ref()
                .map_or(&[0x9a6cff, 0x469bff, 0x4de7cd][..], |v| &v[..]),
            _ => &[0xa276ef, 0x6c92ef, 0xbba1fd],
        };
        let phase = phase.rem_euclid(1.);
        let pos = (at + phase).rem_euclid(1.) * colors.len() as f32;
        let i = pos.floor() as usize % colors.len();
        let a = colors[i];
        let b = colors[(i + 1) % colors.len()];
        let f = pos - pos.floor();
        let rgb = [16, 8, 0].into_iter().fold(0u32, |acc, s| {
            let x = ((a >> s) & 255) as f32;
            let y = ((b >> s) & 255) as f32;
            acc | (((x + (y - x) * f).round() as u32) << s)
        });
        let relative = (at - phase).rem_euclid(1.);
        let mix_color = |x: u32, y: u32, k: f32| {
            [16, 8, 0].into_iter().fold(0u32, |out, shift| {
                let a = ((x >> shift) & 255) as f32;
                let b = ((y >> shift) & 255) as f32;
                out | (((a + (b - a) * k).round() as u32) << shift)
            })
        };
        // Signature is a broad violet ribbon; Breathing is a spatially
        // uniform slow pulse. A comet has a short bright head with a long
        // fading wake, while the double comet presents two contrasting heads.
        // All derive from the existing contour clock and the same origin.
        let head = if self.border == 8 || self.border == 9 {
            let d = (relative * if self.border == 9 { 2. } else { 1. }).rem_euclid(1.);
            let (tail, lead) = if self.border == 9 {
                (0.44, 0.10)
            } else {
                (0.48, 0.045)
            };
            Some(if d < tail {
                let v = 1. - d / tail;
                if self.border == 9 {
                    v * v.sqrt()
                } else {
                    v * v
                }
            } else if d > 1. - lead {
                ((d - (1. - lead)) / lead).powi(2)
            } else {
                0.
            })
        } else {
            None
        };
        let rgb = if let Some(head) = head {
            let (base, peak) = if self.border == 8 {
                (0x4b77ad, 0xb1f5ff)
            } else {
                (
                    0x7964c8,
                    mix_color(
                        0xffc7fb,
                        0x77f2d7,
                        0.5 + 0.5 * (relative * std::f32::consts::TAU).cos(),
                    ),
                )
            };
            mix_color(base, peak, 0.16 + 0.84 * head)
        } else {
            rgb
        };
        let level = match self.border {
            6 => {
                let v = 0.5 + 0.5 * ((at - phase) * std::f32::consts::TAU).cos();
                0.32 + 0.68 * v.sqrt()
            }
            7 => {
                let v = 0.5 - 0.5 * (phase * std::f32::consts::TAU).cos();
                0.14 + 0.86 * v * (0.5 + 0.5 * v)
            }
            10 => {
                0.36 + 0.64
                    * ((2. * at - phase) * std::f32::consts::TAU)
                        .sin()
                        .mul_add(0.5, 0.5)
                        .powf(1.25)
            }
            8 => 0.10 + 0.90 * head.unwrap_or(0.),
            9 => 0.14 + 0.86 * head.unwrap_or(0.),
            _ => 1.,
        };
        (
            rgb,
            (self.brightness as f32 * 255. / 100. * level).round() as u32,
        )
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn tab_motion_rapid_retarget_keeps_current_position_and_exact_end() {
        let start = Instant::now();
        let first = TabMotion::new(0., 4., start);
        let at = start + std::time::Duration::from_millis(85);
        let (position, moving) = first.sample(at);
        assert!(moving && (position - 2.).abs() < 0.001);
        let second = TabMotion::new(position, 1., at);
        assert_eq!(second.sample(at), (position, true));
        let (middle, moving) = second.sample(at + std::time::Duration::from_millis(85));
        assert!(moving && (middle - 1.5).abs() < 0.001);
        assert_eq!(
            second.sample(at + std::time::Duration::from_millis(170)),
            (1., false)
        );
    }
    #[test]
    fn living_defaults_migrate_and_visibility_interpolates() {
        let l = Living::default();
        assert_eq!(
            Living::parse("nexora-island-living 1 0 68 48 55 85 35 1 0"),
            Some(l)
        );
        assert!(Living::parse("nexora-island-living 1 0 101 48 55 85 35 1 0").is_none());
        assert!(Living::parse("nexora-island-living 1 0 68 48 55 0 35 1 0").is_none());
        assert!((l.ambient_phase(Duration::from_secs(15)) - 0.85).abs() < 0.0001);
        let now = Instant::now();
        let mut c = FlowClock::new(now);
        let a = c.advance(now + Duration::from_millis(100), 100, false, 1., true);
        let b = c.advance(now + Duration::from_millis(200), 100, false, 0.25, true);
        assert!((a - 0.025).abs() < 0.0001 && (b - a - 0.0125).abs() < 0.0001);
        assert_eq!(
            c.advance(now + Duration::from_secs(2), 100, false, 0.25, false),
            b
        );
        let rev = c.advance(now + Duration::from_millis(2100), 100, true, 0.25, true);
        assert!((rev - a).abs() < 0.0001);
        let b = Behavior {
            border: 8,
            compact: true,
            expanded: false,
            ..Behavior::default()
        };
        assert_eq!(b.visual(0., l).brightness, b.brightness);
        assert_eq!(b.visual(0.5, l).brightness, 38);
        assert_eq!(b.visual(1., l).brightness, 0);
        assert_eq!(b.visual(1., l).glow, l.outer);
        let both = Behavior {
            expanded: true,
            ..b
        };
        assert_eq!(both.visual(0.4, l).brightness, both.brightness);
    }
    #[test]
    fn monotonic_flow_does_not_reset_across_morph_resize_reverse_or_wrap() {
        let now = Instant::now();
        let mut clock = FlowClock::new(now);
        let mut prev = 0.;
        let mut time = now;
        for i in 0..720 {
            let p = (i % 200) as f32 / 100.;
            let progress = if p <= 1. { p } else { 2. - p };
            let ratio = (1. / (1. + 3. * progress)).max(0.12);
            let reverse = (i / 107) % 2 != 0;
            let allowed = i % 61 >= 5;
            time += Duration::from_millis(17);
            let value = clock.advance(time, 100, reverse, ratio, allowed);
            let expected = (prev
                + if allowed {
                    0.017 / 4. * ratio.sqrt() * if reverse { -1. } else { 1. }
                } else {
                    0.
                })
            .rem_euclid(1.);
            assert!((value - expected).abs() < 0.0001);
            assert!((0.0..1.0).contains(&value));
            prev = value;
        }
        let paused = clock.advance(time + Duration::from_secs(30), 100, false, 1., false);
        assert_eq!(paused, prev);
    }
    #[test]
    fn named_lighting_signatures_remain_distinct_and_honest() {
        let style = |mode| Behavior {
            border: mode,
            brightness: 100,
            ..Default::default()
        };
        for t in [0., 0.25, 0.5, 0.75] {
            assert_eq!(style(0).color(0.4, t), (0, 0));
            assert_eq!(style(13).color(0.4, t), style(13).color(0., 0.));
            assert_eq!(style(7).color(0.8, t), style(7).color(0., t));
            let comet = style(8);
            let double = style(9);
            assert!(comet.color(t, t).1 > comet.color((t + 0.5) % 1., t).1);
            assert!(
                double
                    .color(t, t)
                    .1
                    .abs_diff(double.color((t + 0.5) % 1., t).1)
                    <= 1
            );
            assert_ne!(double.color(t, t).0, double.color((t + 0.5) % 1., t).0);
            assert_ne!(comet.color(t, t).0, comet.color((t + 0.5) % 1., t).0);
        }
        assert_ne!(style(6).color(0., 0.5), style(7).color(0., 0.5));
        assert_ne!(
            style(14).color_context(0., 0., Some(0xcf5c82)),
            style(14).color_context(0., 0., None)
        );
    }
    #[test]
    fn premium_profiles_distinguish_ribbon_pulse_and_comets() {
        let mode = |border| Behavior {
            border,
            brightness: 100,
            ..Default::default()
        };
        // At a shared phase, Signature retains a broad uninterrupted ribbon,
        // Breathing is spatially flat, and the comets have one/two bright heads.
        for t in [0., 0.1, 0.25, 0.5, 0.75, 0.9] {
            let signature = mode(6);
            let breathing = mode(7);
            let comet = mode(8);
            let double = mode(9);
            let at = |offset: f32| (t + offset).rem_euclid(1.);
            assert!(signature.color(at(0.25), t).1 > 145);
            assert!(signature.color(at(0.5), t).1 < 100);
            assert_eq!(breathing.color(at(0.), t), breathing.color(at(0.25), t));
            assert!(comet.color(at(0.), t).1 > 240 && comet.color(at(0.5), t).1 < 40);
            assert!(double.color(at(0.5), t).1 > 240 && double.color(at(0.25), t).1 < 45);
            assert_ne!(double.color(at(0.), t).0, double.color(at(0.5), t).0);
        }
        assert!(mode(7).color(0., 0.5).1 > 240 && mode(7).color(0., 0.).1 < 40);
        // Brightness=0 remains fully dark; no palette overrides user limits.
        for border in 6..=9 {
            let b = Behavior {
                brightness: 0,
                ..mode(border)
            };
            assert_eq!(b.color(0.35, 0.22).1, 0);
        }
    }
    #[test]
    fn every_existing_contour_uses_a_bounded_cyclic_palette() {
        for mode in 0..=14 {
            let b = Behavior {
                border: mode,
                brightness: 38,
                ..Behavior::default()
            };
            assert_eq!(b.enabled(false), mode != 0);
            for t in [0., 0.13, 0.51, 0.98] {
                let first = b.color(0., t);
                let last = b.color(1., t);
                assert!(
                    [0, 8, 16]
                        .into_iter()
                        .all(
                            |shift| ((first.0 >> shift) & 255).abs_diff((last.0 >> shift) & 255)
                                <= 1
                        )
                        && first.1.abs_diff(last.1) <= 1,
                    "cyclic seam mode {mode}"
                );
                for i in 0..=100 {
                    let (rgb, alpha) = b.color(i as f32 / 100., t);
                    assert!(
                        rgb <= 0xffffff && alpha <= 97,
                        "bounded palette mode {mode}"
                    );
                }
            }
        }
        let album = Behavior {
            border: 14,
            ..Behavior::default()
        };
        assert_ne!(
            album.color_context(0.2, 0.3, Some(0xfa4735)),
            album.color_context(0.2, 0.3, None)
        );
        assert_eq!(
            Behavior { border: 1, ..album }.color_context(0.2, 0.3, Some(0xfa4735)),
            Behavior { border: 1, ..album }.color_context(0.2, 0.3, None)
        );
        let static_mode = Behavior {
            border: 13,
            ..Behavior::default()
        };
        assert_eq!(static_mode.color(0., 0.), static_mode.color(0.5, 0.7));
    }
    #[test]
    fn strict_bounded_config_and_cyclic_color() {
        let d = Behavior::default();
        assert!(!d.enabled(false) && !d.auto_leave);
        let b = Behavior::parse("nexora-island-behavior 1 1 0 5 100 90 40 2 0 1 1 0").unwrap();
        assert!(b.enabled(false) && b.enabled(true));
        assert_eq!(b.color(0., 0.31), b.color(1., 0.31));
        assert_ne!(b.color(0., 0.), b.color(0., 0.25));
        assert_eq!(b.phase(Duration::from_secs(4)), 0.);
        let comet = Behavior { border: 8, ..b };
        let (_, head) = comet.color(0., 0.);
        let (_, seam) = comet.color(0.99999, 0.);
        assert!((head as i32 - seam as i32).abs() <= 1);
        for text in [
            "nexora-island-behavior 1 0 0 15 100 90 40 2 0 1 1 0",
            "nexora-island-behavior 1 0 0 5 0 90 40 2 0 1 1 0",
            "nexora-island-behavior 1 0 0 5 100 90 40 2 0 1 1 0 junk",
            "nexora-island-behavior 1 0 0 5 100 90 40 2 0 1 2 0",
        ] {
            assert!(Behavior::parse(text).is_none());
        }
    }
}
