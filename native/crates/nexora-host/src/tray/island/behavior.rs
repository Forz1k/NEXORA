//! Optional owner-selected behavior and contour. A separate fixed-name file keeps the
//! five-field appearance format stable for previously installed builds. No paths or text.
use std::time::Duration;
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
    pub magnet:u32,
}
impl Default for Behavior {
    fn default() -> Self {
        Self { auto_leave: false, keep_open: false, border: 0, speed: 100, brightness: 75,
            glow: 40, thickness: 1, reverse: false, compact: true, expanded: true, reduced: false, magnet:100 }
    }
}
impl Behavior {
    pub fn parse(text: &str) -> Option<Self> {
        let mut words = text.split_ascii_whitespace();
        if words.next()? != "nexora-island-behavior" || words.next()? != "1" { return None; }
        let mut p = [0u32; 11];
        for n in &mut p { *n = words.next()?.parse().ok()?; }
        let [auto, pin, border, speed, brightness, glow, thickness, reverse, compact, expanded, reduced] = p;
        let magnet=words.next().map_or(Some(100),|x|x.parse::<u32>().ok())?;
        (magnet<=100 && words.next().is_none() && [auto,pin,reverse,compact,expanded,reduced].into_iter().all(|v|v <= 1)
            && border <= 13 && (25..=200).contains(&speed) && brightness <= 100 && glow <= 100
            && (1..=3).contains(&thickness)).then_some(Self {
            auto_leave: auto != 0, keep_open: pin != 0, border: border as u8, speed, brightness, glow,
            thickness, reverse: reverse != 0, compact: compact != 0, expanded: expanded != 0, reduced: reduced != 0, magnet
        })
    }
    pub fn load() -> Self {
        super::look::profile_text("island-behavior.txt").and_then(|v| Self::parse(&v)).unwrap_or_default()
    }
    pub fn enabled(self, expanded: bool) -> bool {
        self.border != 0 && self.brightness != 0 && if expanded { self.expanded } else { self.compact }
    }
    pub fn phase(self, elapsed: Duration) -> f32 {
        let p = (elapsed.as_secs_f64() * self.speed as f64 / 100. / 4.).rem_euclid(1.) as f32;
        if self.reverse { 1. - p } else { p }
    }
    /// Opaque color with separately bounded opacity, sampled continuously on cyclic palettes.
    pub fn color(self, at: f32, phase: f32) -> (u32, u32) {
        let colors: &[u32] = match self.border {
            1 => &[0x9a6cff,0x469bff,0x4de7cd],
            2 => &[0xf9a35c,0xf866af,0x8660eb],
            3 => &[0x3968da,0x4fbeff,0x35ddc8],
            4 => &[0xf954ff,0x4067ff,0x35ffc4],
            5 => &[0xfe4c5b,0xf6b740,0x77e657,0x42dada,0x557bff,0xd254f0],
            11 => &[0xff7245,0xffc761,0xffedab,0xf57951],
            12 => &[0x62cbff,0xd3f8ff,0x62f1e8,0x6597fc],
            13 => &[0x9a81f7],
            _ => &[0xa276ef,0x6c92ef,0xbba1fd],
        };
        let phase = phase.rem_euclid(1.);
        let pos = (at + phase).rem_euclid(1.) * colors.len() as f32;
        let i = pos.floor() as usize % colors.len();
        let a = colors[i]; let b = colors[(i + 1) % colors.len()];
        let f = pos - pos.floor();
        let rgb = [16,8,0].into_iter().fold(0u32, |acc,s|{
            let x=((a>>s)&255) as f32; let y=((b>>s)&255) as f32;
            acc | (((x + (y-x)*f).round() as u32)<<s)
        });
        let level = match self.border {
            7 => 0.35 + 0.65 * (0.5 - 0.5 * (phase * std::f32::consts::TAU).cos()),
            10 => 0.65+0.35*((2.*at-phase)*std::f32::consts::TAU).sin(),
            8 | 9 => {
                let d = ((at - phase)*if self.border==9{2.}else{1.}).rem_euclid(1.);
                // Long trailing tail, short rounded leading edge, continuous across wrap.
                let head = if d < 0.26 { (1. - d / 0.26).powi(2) } else if d > 0.94 { ((d - 0.94) / 0.06).powi(2) } else { 0. };
                0.20 + 0.80 * head
            }
            _ => 1.,
        };
        (rgb, (self.brightness as f32 * 255. / 100. * level).round() as u32)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn every_existing_contour_uses_a_bounded_cyclic_palette() {
        for mode in 0..=13 {
            let b=Behavior{border:mode,brightness:38,..Behavior::default()};
            assert_eq!(b.enabled(false),mode!=0);
            for t in [0.,0.13,0.51,0.98] {
                let first=b.color(0.,t);let last=b.color(1.,t);
                assert!([0,8,16].into_iter().all(|shift| ((first.0>>shift)&255).abs_diff((last.0>>shift)&255)<=1) && first.1.abs_diff(last.1)<=1,"cyclic seam mode {mode}");
                for i in 0..=100 {
                    let (rgb,alpha)=b.color(i as f32/100.,t);
                    assert!(rgb<=0xffffff&&alpha<=97,"bounded palette mode {mode}");
                }
            }
        }
        let static_mode=Behavior{border:13,..Behavior::default()};
        assert_eq!(static_mode.color(0.,0.),static_mode.color(0.5,0.7));
    }
    #[test]
    fn strict_bounded_config_and_cyclic_color() {
        let d = Behavior::default();
        assert!(!d.enabled(false) && !d.auto_leave);
        let b = Behavior::parse("nexora-island-behavior 1 1 0 5 100 90 40 2 0 1 1 0").unwrap();
        assert!(b.enabled(false) && b.enabled(true));
        assert_eq!(b.color(0.,0.31), b.color(1.,0.31));
        assert_ne!(b.color(0.,0.), b.color(0.,0.25));
        assert_eq!(b.phase(Duration::from_secs(4)),0.);
        let comet = Behavior { border: 8, ..b };
        let (_, head) = comet.color(0.,0.);
        let (_, seam) = comet.color(0.99999,0.);
        assert!((head as i32 - seam as i32).abs() <= 1);
        for text in ["nexora-island-behavior 1 0 0 14 100 90 40 2 0 1 1 0",
            "nexora-island-behavior 1 0 0 5 0 90 40 2 0 1 1 0",
            "nexora-island-behavior 1 0 0 5 100 90 40 2 0 1 1 0 junk",
            "nexora-island-behavior 1 0 0 5 100 90 40 2 0 1 2 0"] {
            assert!(Behavior::parse(text).is_none());
        }
    }
}
