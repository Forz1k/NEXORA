// Fixed local catalogue; no text from a game, URI, process identity or executable/asset path.
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(crate) struct Cue {
    pub seconds: u32,
    pub phase: u8,
    pub catalogue: u8,
    pub mode: u8,
    pub focus: u32,
    pub event: u64,
    pub soft: u16,
    pub windows: u8,
    pub frames: u32,
    pub coverage: u32,
    pub mean: Option<u16>,
    pub peak: Option<u16>,
    pub low: Option<u16>,
    pub tail: Option<u16>,
    pub dips: Option<u16>,
}
impl Cue {
    pub(super) fn game(self) -> &'static str {
        if self.catalogue == 1 {
            "VALORANT"
        } else {
            "Игровая сессия"
        }
    }
}
pub(super) fn parse(b: &[u8], heartbeat: u64, seconds: u32) -> Option<Cue> {
    if b.len() != 64 || b[43] != 0 || b[62..64] != [0; 2] {
        return None;
    }
    let u16at = |i: usize| u16::from_le_bytes([b[i], b[i + 1]]);
    let u32at = |i: usize| u32::from_le_bytes([b[i], b[i + 1], b[i + 2], b[i + 3]]);
    let field = |i| {
        let v = u16at(i);
        (v != u16::MAX).then_some(v)
    };
    let c = Cue {
        seconds,
        phase: b[5],
        catalogue: b[6],
        mode: b[7],
        focus: u32at(28),
        event: u64::from_le_bytes(b[32..40].try_into().ok()?),
        soft: u16at(40),
        windows: b[42],
        frames: u32at(44),
        coverage: u32at(48),
        mean: field(52),
        peak: field(54),
        low: field(56),
        tail: field(58),
        dips: field(60),
    };
    if c.event == 0
        || heartbeat < c.event
        || heartbeat - c.event >= 60_000
        || c.catalogue > 1
        || c.focus > seconds
        || c.windows > 4
    {
        return None;
    }
    match c.phase {
        2 if c.mode <= 1 && c.soft == 3000 && c.windows == 0 => {}
        3 if matches!(c.mode, 0 | 2) && matches!(c.soft, 5000 | 10000 | 20000) => {}
        _ => return None,
    }
    let count = u32::from(c.windows);
    if count == 0 {
        if c.frames != 0
            || c.coverage != 0
            || [c.mean, c.peak, c.low, c.tail, c.dips]
                .iter()
                .any(Option::is_some)
        {
            return None;
        }
    } else {
        let avg = u64::from(c.mean?) * 2;
        let ms = u64::from(c.coverage) * 2;
        let want = 40_000 * u64::from(c.frames);
        if !(2 * count..=65536 * count).contains(&c.frames)
            || !(1000 * count..=60_000 * count).contains(&c.coverage)
            || avg == 0
            || (avg - 1) * (ms - 1) > want
            || (avg + 1) * (ms + 1) < want
            || c.dips? > 20 * u16::from(c.windows)
            || [c.peak, c.low, c.tail].contains(&Some(0))
            || c.low.is_some_and(|l| {
                count != 1 || c.frames < 300 || l > c.mean.unwrap_or(0).saturating_add(1)
            })
            || c.tail.is_some_and(|t| {
                count != 1 || c.frames < 5000 || c.low.is_none_or(|l| t > l.saturating_add(1))
            })
        {
            return None;
        }
    }
    Some(c)
}
// Local display budget is consumed only while not interacting. Heartbeats never re-arm a dismissed
// or expired event. Losing the channel retires its key. An absolute 60s cap remains while hovered.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub(super) struct Gate {
    key: u64,
    frozen: Option<Cue>,
    last: u64,
    left: u64,
    hold: bool,
    retired: bool,
}
impl Gate {
    pub(super) fn view(&mut self, c: Cue, now: u64) -> Option<u64> {
        if now < c.event || now - c.event >= 60_000 || c.event < self.key {
            return None;
        }
        // Redacting or granting the fixed local catalogue label does not change the event. All
        // other fields, including its initial session span, are immutable across heartbeats.
        let frozen = Some(Cue { catalogue: 0, ..c });
        if c.event > self.key {
            *self = Self {
                key: c.event,
                frozen,
                last: now,
                left: u64::from(c.soft).saturating_sub(now - c.event),
                ..Default::default()
            };
        }
        if self.frozen != frozen {
            self.retire();
            return None;
        }
        if self.retired || now < self.last {
            return None;
        }
        if !self.hold {
            self.left = self.left.saturating_sub(now - self.last);
        }
        self.last = now;
        if self.left == 0 {
            self.retire();
            return None;
        }
        Some((60_000 - (now - c.event)).min(if self.hold { 60_000 } else { self.left }))
    }
    pub(super) fn interaction(&mut self, c: Cue, now: u64, on: bool) -> bool {
        if c.phase != 3 || self.view(c, now).is_none() || self.hold == on {
            return false;
        }
        self.hold = on;
        true
    }
    pub(super) fn retire(&mut self) {
        self.retired = true;
        self.hold = false;
    }
}
#[cfg(test)]
mod tests {
    use super::super::gaming_snapshot::read_one;
    use super::*;
    fn packet(seq: u64, phase: u8) -> [u8; 64] {
        let mut b = [0; 64];
        b[..4].copy_from_slice(b"NXG1");
        b[4] = 4;
        b[5] = phase;
        b[6] = 1;
        b[7] = if phase == 2 { 1 } else { 2 };
        b[8..16].copy_from_slice(&seq.to_le_bytes());
        b[16..24].copy_from_slice(&2200u64.to_le_bytes());
        b[24..28].copy_from_slice(&50u32.to_le_bytes());
        b[28..32].copy_from_slice(&38u32.to_le_bytes());
        b[32..40].copy_from_slice(&2000u64.to_le_bytes());
        b[40..42].copy_from_slice(&(if phase == 2 { 3000u16 } else { 5000 }).to_le_bytes());
        b[52..62].fill(255);
        b
    }
    #[test]
    fn exact_version_and_missing_v_measured() {
        let a = packet(7, 2);
        let z = packet(8, 3);
        let data = [&a[..], &z[..]].concat();
        let mut src = &data[..];
        for (prior, phase, left) in [(6, 2, 2800), (7, 3, 6000)] {
            let (_, s) = read_one(&mut src, prior, || 2200).unwrap();
            let (v, l) = s.unwrap().project(2200).unwrap();
            assert_eq!(l, left);
            let c = v.cue.unwrap();
            assert_eq!(c.phase, phase);
            assert_eq!((v.meter_absent(), c.mean, c.dips), (true, None, None));
        }
        assert!(src.is_empty());
        for len in 0..64 {
            assert!(read_one(&mut &a[..len], 6, || 2000).is_err());
        }
        assert!(read_one(&mut &a[..], 7, || 2200).is_err());
        assert!(read_one(&mut &a[..], 6, || 2199).is_err());
        let parse1 = |b: &[u8]| read_one(&mut &b[..], 0, || 2200).is_ok();
        for (i, v) in [
            (5, 4),
            (6, 2),
            (7, 1),
            (35, 0xff),
            (41, 255),
            (42, 3),
            (43, 1),
            (48, 1),
            (60, 0),
            (62, 1),
        ] {
            let mut k = z;
            k[i] = v;
            assert!(!parse1(&k), "invalid byte {i}");
        }
        let mut m = z;
        m[42] = 1;
        m[44..48].copy_from_slice(&3000u32.to_le_bytes());
        m[48..52].copy_from_slice(&30000u32.to_le_bytes());
        for (i, num) in [(52, 1000u16), (54, 1120), (56, 800), (60, 0)] {
            m[i..i + 2].copy_from_slice(&num.to_le_bytes());
        }
        assert!(parse1(&m));
        for (i, num) in [(52, 1002u16), (56, 1003), (58, 500), (60, 21)] {
            let mut b = m;
            b[i..i + 2].copy_from_slice(&num.to_le_bytes());
            assert!(!parse1(&b));
        }
        let mut k = m;
        k[42] = 2;
        assert!(!parse1(&k));
        k[56..58].fill(255);
        assert!(parse1(&k));
        assert!(read_one(&mut &z[..], 0, || 8200).unwrap().1.is_none());
        let mut e = z;
        e[16..24].copy_from_slice(&62000u64.to_le_bytes());
        assert!(read_one(&mut &e[..], 0, || 62000).is_err());
    }
    impl super::super::gaming_snapshot::View {
        fn meter_absent(&self) -> bool {
            self.fps10.is_none() && self.chart.is_none() && self.alert.is_none()
        }
    }
    #[test]
    fn user_interaction_pauses_soft_not_ttl_or_hard_age() {
        let z = packet(4, 3);
        let c = parse(&z, 2200, 50).unwrap();
        let mut g = Gate::default();
        assert_eq!(g.view(c, 2200), Some(4800));
        assert!(g.interaction(c, 5000, true));
        assert!(!g.interaction(c, 6000, true));
        assert_eq!(g.view(c, 9000), Some(53000));
        assert!(g.interaction(c, 9000, false));
        assert_eq!(g.view(c, 10000), Some(1000));
        assert_eq!(g.view(c, 11000), None);
        assert_eq!(g.view(c, 12000), None);
        let d = Cue { event: 15000, ..c };
        assert_eq!(g.view(d, 15000), Some(5000));
        g.retire();
        assert_eq!(g.view(d, 15001), None);
        let n = Cue { event: 16000, ..c };
        assert_eq!(g.view(n, 16000), Some(5000));
        assert!(g.interaction(n, 17000, true));
        assert_eq!(g.view(n, 75999), Some(1));
        assert_eq!(g.view(n, 76000), None);
        let n = Cue { event: 80000, ..c };
        assert!(g.view(n, 80001).is_some());
        assert!(g.view(Cue { catalogue: 0, ..n }, 80002).is_some());
        assert!(g.view(Cue { seconds: 59, ..n }, 80003).is_none());
        assert!(g.view(n, 80004).is_none());
        let start = parse(&packet(3, 2), 2200, 50).unwrap();
        let mut x = Gate::default();
        assert!(!x.interaction(start, 3000, true));
        assert!(x.view(start, 5000).is_none());
    }
}
