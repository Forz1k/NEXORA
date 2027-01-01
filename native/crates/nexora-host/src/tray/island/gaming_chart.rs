// Fixed-width, numeric display-only chart; no executable, pathname, external URL or process ID.
use super::gaming_snapshot::compatible;
pub(super) const BYTES: usize = 80 + 60 * 10;
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub(crate) struct Bin {
    pub end_age: u16,
    pub span: u16,
    pub fps10: u16,
    pub mean100: u32,
    pub joined: bool,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Chart {
    pub bins: [Bin; 60],
    pub count: u8,
    pub frames: u32,
    pub coverage: u32,
    pub avg: u16,
    pub low: Option<u16>,
    pub low01: Option<u16>,
}
pub(super) fn decode(b: &[u8], meter: Option<(u64, u64, u16, Option<u32>)>) -> Option<Chart> {
    let (_, _, fps, mean) = meter?;
    let n = *b.get(56)?;
    if !(1..=60).contains(&n) || b.len() != BYTES || b[57..60] != [0; 3] || b[74..80] != [0; 6] {
        return None;
    }
    let u16at = |i: usize| u16::from_le_bytes([b[i], b[i + 1]]);
    let u32at = |i: usize| u32::from_le_bytes([b[i], b[i + 1], b[i + 2], b[i + 3]]);
    let level = |n| (n != u16::MAX).then_some(n);
    let mut c = Chart {
        bins: [Bin::default(); 60],
        count: n,
        frames: u32at(60),
        coverage: u32at(64),
        avg: u16at(68),
        low: level(u16at(70)),
        low01: level(u16at(72)),
    };
    let (a, t, expected) = (
        u64::from(c.avg) * 2,
        u64::from(c.coverage) * 2,
        u64::from(c.frames) * 40_000,
    );
    if !(1..=1_000_000).contains(&c.frames)
        || c.frames < u32::from(n)
        || u64::from(c.coverage) + 1 < 1000 * u64::from(n)
        || !(949..=if b[4] == 6 { 600000 } else { 31000 }).contains(&c.coverage)
        || c.avg == 0
        || c.avg == u16::MAX
        || (a - 1) * (t - 1) > expected
        || (a + 1) * (t + 1) < expected
        || c.low == Some(0)
        || c.low01 == Some(0)
        || c.frames < 300 && c.low.is_some()
        || c.frames < 5000 && c.low01.is_some()
        || c.low.is_some_and(|v| v > c.avg.saturating_add(1))
        || c.low01
            .is_some_and(|v| c.low.is_none_or(|l| v > l.saturating_add(1)))
    {
        return None;
    }
    let mut previous = 60_001u32;
    for (i, p) in c.bins[..usize::from(n)].iter_mut().enumerate() {
        let off = 80 + 10 * i;
        *p = Bin {
            end_age: u16at(off),
            span: u16at(off + 2) & 0x7fff,
            joined: u16at(off + 2) & 0x8000 != 0,
            fps10: u16at(off + 4),
            mean100: u32at(off + 6),
        };
        let start = u32::from(p.end_age) + u32::from(p.span);
        if !(949..=1251).contains(&p.span)
            || start > 60_000
            || start > previous
            || p.joined && (i == 0 || start != previous)
            || !compatible(p.fps10, p.mean100)
        {
            return None;
        }
        previous = u32::from(p.end_age);
    }
    let last = c.bins[usize::from(n) - 1];
    if last.end_age != 0
        || last.fps10 != fps
        || Some(last.mean100) != mean
        || b[80 + 10 * usize::from(n)..].iter().any(|&v| v != 0)
    {
        return None;
    }
    Some(c)
}

#[cfg(test)]
mod tests {
    use super::super::gaming_snapshot::read_one;
    use super::*;
    fn packet() -> Vec<u8> {
        let mut b = vec![0; BYTES];
        b[..4].copy_from_slice(b"NXG1");
        b[4] = 3;
        b[5] = 1;
        b[8] = 9;
        b[16..24].copy_from_slice(&10000u64.to_le_bytes());
        b[28..30].copy_from_slice(&500u16.to_le_bytes());
        b[32..40].copy_from_slice(&11000u64.to_le_bytes());
        b[48..52].fill(255);
        b[52..56].copy_from_slice(&2000u32.to_le_bytes());
        b[56] = 3;
        b[60..64].copy_from_slice(&150u32.to_le_bytes());
        b[64..68].copy_from_slice(&3000u32.to_le_bytes());
        b[68..70].copy_from_slice(&500u16.to_le_bytes());
        b[70..74].fill(255);
        for (i, (age, span)) in [(5000u16, 1000u16), (1000, 1000), (0, 0x8000 | 1000)]
            .into_iter()
            .enumerate()
        {
            let o = 80 + 10 * i;
            b[o..o + 2].copy_from_slice(&age.to_le_bytes());
            b[o + 2..o + 4].copy_from_slice(&span.to_le_bytes());
            b[o + 4..o + 6].copy_from_slice(&500u16.to_le_bytes());
            b[o + 6..o + 10].copy_from_slice(&2000u32.to_le_bytes());
        }
        b
    }
    #[test]
    fn exact_source_age_independent_whole_chart_and_old_formats() {
        let b = packet();
        let (_, s) = read_one(&mut &b[..], 8, || 12000).unwrap();
        let s = s.unwrap();
        let (v, left) = s.project(12000).unwrap();
        let c = v.chart.unwrap();
        assert_eq!(
            (left, c.count, c.coverage, c.frames, c.avg),
            (1000, 3, 3000, 150, 500)
        );
        assert!(!c.bins[1].joined && c.bins[2].joined);
        assert!(s.project(13000).unwrap().0.chart.is_none());
        let mut old = b[..56].to_vec();
        old[4] = 2;
        old[8] = 10;
        let mut clear = b[..32].to_vec();
        clear[4] = 1;
        clear[5] = 0;
        clear[6] = 0;
        clear[8] = 11;
        clear[28..30].fill(255);
        let all = [b, old, clear].concat();
        let mut r = &all[..];
        for i in [8, 9, 10] {
            let (q, s) = read_one(&mut r, i, || 12000).unwrap();
            assert_eq!(q, i + 1);
            if i == 9 {
                assert!(s.unwrap().project(12000).unwrap().0.chart.is_none());
            } else if i == 10 {
                assert!(s.is_none());
            }
        }
        assert!(r.is_empty());
    }
    #[test]
    fn separate_long_version_without_loosening_v3() {
        let mut b = packet();
        b[4] = 6;
        b[60..64].copy_from_slice(&29600u32.to_le_bytes());
        b[64..68].copy_from_slice(&592000u32.to_le_bytes());
        assert_eq!(
            read_one(&mut &b[..], 8, || 12000)
                .unwrap()
                .1
                .unwrap()
                .project(12000)
                .unwrap()
                .0
                .chart
                .unwrap()
                .coverage,
            592000
        );
        let mut wrapped = b.clone();
        wrapped[4] = 5;
        wrapped[7] = 6;
        wrapped.extend_from_slice(&17u16.to_le_bytes());
        assert_eq!(
            read_one(&mut &wrapped[..], 8, || 12000)
                .unwrap()
                .1
                .unwrap()
                .project(12000)
                .unwrap()
                .0
                .priority,
            17
        );
        b[4] = 3;
        assert!(read_one(&mut &b[..], 8, || 12000).is_err());
        b[4] = 6;
        for ms in [600001, u32::MAX] {
            b[64..68].copy_from_slice(&ms.to_le_bytes());
            assert!(read_one(&mut &b[..], 8, || 12000).is_err());
        }
    }
    #[test]
    fn reject_stubs_impossible_stats_impossible_connections_truncation_or_replay() {
        let b = packet();
        for n in 0..BYTES {
            assert!(read_one(&mut &b[..n], 8, || 12000).is_err());
        }
        assert!(read_one(&mut &b[..], 9, || 12000).is_err());
        for (i, k) in [
            (56, 0),
            (56, 61),
            (57, 1),
            (60, 1),
            (64, 1),
            (68, 0),
            (70, 2),
            (74, 1),
            (81, 0xff),
            (84, 0),
            (93, 0x83),
            (101, 1),
            (104, 0),
            (110, 8),
            (BYTES - 1, 1),
        ] {
            let mut bad = b.clone();
            bad[i] = k;
            assert!(read_one(&mut &bad[..], 8, || 12000).is_err(), "field {i}");
        }
    }
}
