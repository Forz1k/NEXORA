// Source-stamped, bounded projection; never contains a PID, HWND, game title, path or command.
use super::gaming_chart::{self, Chart};
use super::gaming_notice::{self, Cue};
use std::io::{self, Read};
const MISSING: u16 = u16::MAX;
const SESSION_LIMIT: u32 = 31_536_000;
pub(crate) const CONTEXT_TTL: u64 = 6000;
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Alert {
    pub kind: u8,
    pub baseline10: u16,
    pub observed10: u16,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Pressure {
    pub kind: u8,
    pub used: u64,
    pub total: u64,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Board {
    pub temp: Option<u8>,
    pub busy: Option<u8>,
    pub vram: Option<(u64, u64)>,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct View {
    pub board: Option<Board>,
    pub pressure: Option<Pressure>,
    pub hide_owned: bool,
    pub priority: u16,
    pub seconds: u32,
    pub fps10: Option<u16>,
    pub mean100: Option<u32>,
    pub alert: Option<Alert>,
    pub chart: Option<Chart>,
    pub cue: Option<Cue>,
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Snapshot {
    board: Option<(u64, Board)>,
    pressure: Option<(u64, Pressure)>,
    hide_owned: bool,
    priority: u16,
    context: u64,
    seconds: u32,
    meter: Option<(u64, u64, u16, Option<u32>)>,
    alert: Option<(u64, Alert)>,
    chart: Option<Chart>,
    cue: Option<Cue>,
}
pub(in crate::tray) const RECHECK: u32 = 0x8000 + 0x3b1;
#[cfg(windows)]
#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetTickCount64() -> u64;
    fn GetCurrentThreadId() -> u32;
}
#[cfg(windows)]
#[link(name = "user32")]
unsafe extern "system" {
    fn PostThreadMessageW(thread: u32, message: u32, w: usize, l: isize) -> i32;
}
#[cfg(windows)]
pub(super) fn now() -> u64 {
    unsafe { GetTickCount64() }
}
#[cfg(windows)]
pub(super) fn recheck() {
    unsafe { PostThreadMessageW(GetCurrentThreadId(), RECHECK, 0, 0) };
}
impl Snapshot {
    pub(super) fn has_cue(self) -> bool {
        self.cue.is_some()
    }
    pub(crate) fn project(self, now: u64) -> Option<(View, u64)> {
        if now < self.context || now - self.context >= CONTEXT_TTL {
            return None;
        }
        let mut view = View {
            board: None,
            pressure: None,
            hide_owned: self.hide_owned,
            priority: self.priority,
            seconds: self.seconds,
            fps10: None,
            mean100: None,
            alert: None,
            chart: None,
            cue: None,
        };
        let mut left = CONTEXT_TTL - (now - self.context);
        if let Some(c) = self.cue {
            let ceiling = if c.phase == 2 { 3000 } else { 60000 };
            if now < c.event || now - c.event >= ceiling {
                return None;
            }
            view.cue = Some(c);
            left = left.min(ceiling - (now - c.event));
        }
        if let Some((tick, ttl, fps, mean)) = self.meter
            && now >= tick
            && now - tick < ttl
        {
            left = left.min(ttl - (now - tick));
            view.fps10 = Some(fps);
            view.mean100 = mean;
            view.chart = self.chart;
        }
        if let Some((tick, a)) = self.alert
            && now >= tick
            && now - tick < 4000
        {
            // A notice alone proves one event, not ongoing source availability. A newer measured
            // bin can extend source liveness, never the independent original 4s advisory deadline.
            let proof = tick.max(self.meter.map_or(0, |m| m.0));
            if now >= proof && now - proof < 2000 {
                left = left.min(4000 - (now - tick)).min(2000 - (now - proof));
                view.alert = Some(a);
            }
        }
        if let Some((tick, p)) = self.pressure
            && now >= tick
            && now - tick < 4000
        {
            left = left.min(4000 - (now - tick));
            view.pressure = Some(p);
        }
        if let Some((tick, b)) = self.board
            && now >= tick
            && now - tick < 5000
        {
            view.board = Some(b);
            left = left.min(5000 - (now - tick));
        }
        Some((view, left))
    }
}
pub(crate) fn read_one<R: Read>(
    r: &mut R,
    prior: u64,
    clock: impl FnOnce() -> u64,
) -> io::Result<(u64, Option<Snapshot>)> {
    let mut h = [0; 8];
    r.read_exact(&mut h)?;
    if h[4] != 9 {
        return read_earlier(r, h, prior, clock);
    }
    if &h[..4] != b"NXG1" || h[5..] != [1, 0, 0] {
        return Err(io::ErrorKind::InvalidData.into());
    }
    let mut t = [0u8; 32];
    r.read_exact(&mut t)?;
    let len = u16::from_le_bytes(t[0..2].try_into().unwrap()) as usize;
    let order = u16::from_le_bytes(t[2..4].try_into().unwrap());
    let slots = [order & 7, (order >> 3) & 7, (order >> 6) & 7];
    if order > 511
        || !slots.iter().any(|v| *v >= 5)
        || t[14..16] != [0; 2]
        || !matches!(len, 32 | 56 | 680 | 60 | 84 | 708)
    {
        return Err(io::ErrorKind::InvalidData.into());
    }
    let mut empty = false;
    let mut bits = 0u8;
    let mut legacy = 0u16;
    let mut index = 0;
    for id in slots {
        if id == 0 {
            empty = true;
            continue;
        }
        if empty || bits & (1 << id) != 0 {
            return Err(io::ErrorKind::InvalidData.into());
        }
        bits |= 1 << id;
        if id <= 4 {
            legacy |= id << (index * 3);
            index += 1;
        }
    }
    let mut bytes = [0u8; gaming_chart::BYTES + 28];
    r.read_exact(&mut bytes[..len])?;
    if &bytes[..4] != b"NXG1" || bytes[5] != 1 || !matches!(bytes[4], 1 | 2 | 3 | 6 | 8) {
        return Err(io::ErrorKind::InvalidData.into());
    }
    let mut inner = &bytes[8..len];
    let vendor_tick = u64::from_le_bytes(t[4..12].try_into().unwrap());
    let now = clock();
    let used = u64::from_le_bytes(t[16..24].try_into().unwrap());
    let total = u64::from_le_bytes(t[24..32].try_into().unwrap());
    let temp = (t[12] != 255).then_some(t[12]);
    let busy = (t[13] != 255).then_some(t[13]);
    if now < vendor_tick
        || temp.is_some_and(|x| x > 130 || bits & (1 << 5) == 0)
        || busy.is_some_and(|x| x > 100 || bits & (1 << 6) == 0)
        || total > (1 << 48)
        || used > total
        || (total > 0 && bits & (1 << 7) == 0)
        || (vendor_tick == 0) != (temp.is_none() && busy.is_none() && total == 0)
        || (bytes[4] == 1 && bytes[28..30] != MISSING.to_le_bytes())
    {
        return Err(io::ErrorKind::InvalidData.into());
    }
    let (seq, mut sample) =
        read_earlier(&mut inner, bytes[..8].try_into().unwrap(), prior, || now)?;
    if !inner.is_empty() {
        return Err(io::ErrorKind::InvalidData.into());
    }
    if let Some(ref mut s) = sample {
        if s.priority != 0 && s.priority != legacy {
            return Err(io::ErrorKind::InvalidData.into());
        }
        s.priority = order;
        s.board = (vendor_tick != 0).then_some((
            vendor_tick,
            Board {
                temp,
                busy,
                vram: (total > 0).then_some((used, total)),
            },
        ));
    }
    Ok((seq, sample))
}
fn read_earlier<R: Read>(
    r: &mut R,
    header: [u8; 8],
    prior: u64,
    clock: impl FnOnce() -> u64,
) -> io::Result<(u64, Option<Snapshot>)> {
    let mut b = [0; gaming_chart::BYTES + 28];
    b[..8].copy_from_slice(&header);
    if &b[..4] != b"NXG1" || !matches!(b[4], 1..=8) {
        return Err(io::ErrorKind::InvalidData.into());
    }
    if b[4] == 8 {
        let kind = b[6];
        let inner = b[7];
        let n = match inner {
            1 => 32,
            2 => 56,
            3 | 6 => gaming_chart::BYTES,
            _ => return Err(io::ErrorKind::InvalidData.into()),
        };
        if b[5] != 1 || !(1..=4).contains(&kind) {
            return Err(io::ErrorKind::InvalidData.into());
        }
        r.read_exact(&mut b[8..n + 28])?;
        let t = &b[n..n + 28];
        let priority = u16::from_le_bytes(t[2..4].try_into().unwrap());
        let tick = u64::from_le_bytes(t[4..12].try_into().unwrap());
        let now = clock();
        let used = u64::from_le_bytes(t[12..20].try_into().unwrap());
        let total = u64::from_le_bytes(t[20..28].try_into().unwrap());
        if (priority != 0 && !valid_compact(priority))
            || t[1] != 0
            || tick == 0
            || tick > now
            || total == 0
            || total > (1 << 48)
            || used > total
            || (if matches!(kind, 1 | 3) {
                used * 100 < total * 95
            } else {
                used * 100 > total * 88
            })
            || (inner == 1 && b[28..30] != MISSING.to_le_bytes())
        {
            return Err(io::ErrorKind::InvalidData.into());
        }
        let frame_alert = t[0];
        b[4] = inner;
        b[6] = frame_alert;
        b[7] = 0;
        let (seq, mut sample) = decode(&b[..n], prior, now).ok_or(io::ErrorKind::InvalidData)?;
        if let Some(ref mut s) = sample {
            s.priority = priority;
            s.pressure = Some((tick, Pressure { kind, used, total }));
        }
        return Ok((seq, sample));
    }
    if b[4] == 7 {
        if b[5..8] != [2, 0, 0] {
            return Err(io::ErrorKind::InvalidData.into());
        }
        r.read_exact(&mut b[8..24])?;
        let seq = u64::from_le_bytes(b[8..16].try_into().unwrap());
        let tick = u64::from_le_bytes(b[16..24].try_into().unwrap());
        let now = clock();
        if seq <= prior || tick == 0 || tick > now {
            return Err(io::ErrorKind::InvalidData.into());
        }
        let current = now - tick < CONTEXT_TTL;
        return Ok((
            seq,
            current.then_some(Snapshot {
                board: None,
                pressure: None,
                hide_owned: true,
                priority: 0,
                context: tick,
                seconds: 0,
                meter: None,
                alert: None,
                chart: None,
                cue: None,
            }),
        ));
    }
    if b[4] == 5 {
        let inner = b[7];
        let n = match inner {
            1 => 32,
            2 => 56,
            3 | 6 => gaming_chart::BYTES,
            _ => return Err(io::ErrorKind::InvalidData.into()),
        };
        r.read_exact(&mut b[8..n + 2])?;
        let p = u16::from_le_bytes([b[n], b[n + 1]]);
        if !valid_compact(p) || b[5] != 1 || (inner == 1 && b[28..30] != MISSING.to_le_bytes()) {
            return Err(io::ErrorKind::InvalidData.into());
        }
        b[4] = inner;
        b[7] = 0;
        let (seq, mut sample) =
            decode(&b[..n], prior, clock()).ok_or(io::ErrorKind::InvalidData)?;
        if let Some(ref mut s) = sample {
            s.priority = p;
        }
        return Ok((seq, sample));
    }
    let len = match b[4] {
        1 => 32,
        2 => 56,
        4 => 64,
        _ => gaming_chart::BYTES,
    };
    r.read_exact(&mut b[8..len])?;
    decode(&b[..len], prior, clock()).ok_or(io::ErrorKind::InvalidData.into())
}
pub(super) fn valid_compact(p: u16) -> bool {
    if !(1..=511).contains(&p) {
        return false;
    }
    let (mut used, mut empty) = (0u8, false);
    for i in [0, 3, 6] {
        let d = (p >> i) & 7;
        if d == 0 {
            empty = true;
            continue;
        }
        if d > 4 || empty || used & (1 << d) != 0 {
            return false;
        }
        used |= 1 << d;
    }
    true
}
pub(super) fn compatible(fps: u16, mean: u32) -> bool {
    let f = u64::from(fps) * 2;
    let ms = u64::from(mean) * 2;
    (1..=65534).contains(&fps)
        && (1..=125000).contains(&mean)
        && (f - 1) * (ms - 1) <= 4_000_000
        && (f + 1) * (ms + 1) > 4_000_000
}
fn decode(b: &[u8], prior: u64, now: u64) -> Option<(u64, Option<Snapshot>)> {
    let seq = u64::from_le_bytes(b[8..16].try_into().ok()?);
    let context = u64::from_le_bytes(b[16..24].try_into().ok()?);
    let seconds = u32::from_le_bytes(b[24..28].try_into().ok()?);
    let fps = u16::from_le_bytes(b[28..30].try_into().ok()?);
    if seq <= prior || context > now || seconds > SESSION_LIMIT {
        return None;
    }
    let mut s = Snapshot {
        board: None,
        pressure: None,
        hide_owned: false,
        priority: 0,
        context,
        seconds,
        meter: None,
        alert: None,
        chart: None,
        cue: None,
    };
    if b[4] == 4 {
        s.cue = Some(gaming_notice::parse(b, context, seconds)?);
        return Some((seq, s.project(now).map(|_| s)));
    }
    if b[7] != 0 || b[30..32] != [0; 2] {
        return None;
    }
    if b[4] == 1 {
        if b[6] != 0 {
            return None;
        }
        match b[5] {
            0 if seconds == 0 && fps == MISSING => return Some((seq, None)),
            1 => {
                if fps != MISSING {
                    s.meter = Some((context, CONTEXT_TTL, fps, None));
                }
            }
            _ => return None,
        }
    } else {
        if b[5] != 1 {
            return None;
        }
        let mt = u64::from_le_bytes(b[32..40].try_into().ok()?);
        let at = u64::from_le_bytes(b[40..48].try_into().ok()?);
        let base = u16::from_le_bytes(b[48..50].try_into().ok()?);
        let seen = u16::from_le_bytes(b[50..52].try_into().ok()?);
        let mean = u32::from_le_bytes(b[52..56].try_into().ok()?);
        match (mt, fps, mean) {
            (0, MISSING, u32::MAX) => {}
            (1.., 1..=65534, 1..=125_000) if mt <= now => {
                if !compatible(fps, mean) {
                    return None;
                }
                s.meter = Some((mt, 2000, fps, Some(mean)));
            }
            _ => return None,
        }
        match (at, b[6], base, seen) {
            (0, 0, MISSING, MISSING) => {}
            (1.., 1..=3, 1..=65534, 1..=65534) if at <= now => {
                s.alert = Some((
                    at,
                    Alert {
                        kind: b[6],
                        baseline10: base,
                        observed10: seen,
                    },
                ))
            }
            _ => return None,
        }
        if matches!(b[4], 3 | 6) {
            s.chart = Some(gaming_chart::decode(b, s.meter)?);
        }
        if s.meter.is_none() && s.alert.is_none() {
            return None;
        }
    }
    Some((seq, s.project(now).map(|_| s)))
}
#[cfg(test)]
mod tests {
    use super::*;
    fn packet(version: u8, sequence: u64) -> Vec<u8> {
        let mut b = vec![0; if version == 2 { 56 } else { 32 }];
        b[..4].copy_from_slice(b"NXG1");
        b[4] = version;
        b[5] = 1;
        b[8..16].copy_from_slice(&sequence.to_le_bytes());
        b[16..24].copy_from_slice(&1000u64.to_le_bytes());
        b[24] = 12;
        b[28..30].copy_from_slice(&MISSING.to_le_bytes());
        if version == 2 {
            b[6] = 1;
            b[28..30].copy_from_slice(&500u16.to_le_bytes());
            b[32..40].copy_from_slice(&1200u64.to_le_bytes());
            b[40..48].copy_from_slice(&1250u64.to_le_bytes());
            b[48..50].copy_from_slice(&100u16.to_le_bytes());
            b[50..52].copy_from_slice(&200u16.to_le_bytes());
            b[52..56].copy_from_slice(&2000u32.to_le_bytes());
        }
        b
    }
    fn parse(b: &[u8], prior: u64, now: u64) -> io::Result<(u64, Option<Snapshot>)> {
        read_one(&mut &b[..], prior, || now)
    }
    #[test]
    fn fixed_boundary_monotonic_and_independent_source_expiry() {
        let a = packet(2, 1);
        let mut clear = packet(1, 2);
        clear[5] = 0;
        clear[24] = 0;
        let batch = [&a[..], &clear, &packet(2, 3)].concat();
        let mut input = &batch[..];
        let (seq, s) = read_one(&mut input, 0, || 1800).unwrap();
        let s = s.unwrap();
        let (v, left) = s.project(1800).unwrap();
        assert_eq!(
            (v.seconds, v.fps10, v.mean100, v.alert.unwrap().kind, left),
            (12, Some(500), Some(2000), 1, 1400)
        );
        let (v, left) = s.project(3200).unwrap();
        assert!(v.fps10.is_none() && v.mean100.is_none() && v.alert.is_some());
        assert_eq!(left, 50);
        let (v, left) = s.project(3250).unwrap();
        assert!(v.alert.is_none());
        assert_eq!(left, 3750);
        let (v, left) = s.project(5250).unwrap();
        assert!(v.fps10.is_none() && v.alert.is_none());
        assert_eq!(left, 1750);
        assert!(s.project(7000).is_none());
        let (seq, s) = read_one(&mut input, seq, || 1801).unwrap();
        assert!(s.is_none());
        assert_eq!(read_one(&mut input, seq, || 1802).unwrap().0, 3);
        assert!(input.is_empty());
    }
    #[test]
    fn malformed_or_truncated_never_resync() {
        let a = packet(2, 5);
        for n in 0..56 {
            assert!(parse(&a[..n], 4, 1800).is_err());
        }
        assert!(parse(&a, 5, 1800).is_err());
        assert!(parse(&a, 4, 1100).is_err());
        for (off, x) in [(0, 0), (4, 3), (5, 0), (6, 4), (7, 1), (30, 1), (31, 1)] {
            let mut b = a.clone();
            b[off] = x;
            assert!(parse(&b, 4, 1800).is_err());
        }
        let mut b = a.clone();
        b[32..40].fill(0);
        assert!(parse(&b, 4, 1800).is_err());
        let mut b = a.clone();
        b[40..48].fill(0);
        assert!(parse(&b, 4, 1800).is_err());
        let mut b = a.clone();
        b[48..50].fill(255);
        assert!(parse(&b, 4, 1800).is_err());
        let mut b = a.clone();
        b[52..56].copy_from_slice(&4500u32.to_le_bytes());
        assert!(parse(&b, 4, 1800).is_err());
        let mut b = a.clone();
        b[52..56].fill(255);
        assert!(parse(&b, 4, 1800).is_err());
        let mut c = packet(1, 6);
        c[7] = 3;
        assert!(parse(&c, 5, 1800).is_err());
        c[7] = 0;
        c[5] = 0;
        assert!(parse(&c, 5, 1800).is_err());
        assert_eq!(parse(&a, 4, 9000).unwrap().1, None);
    }
}
#[cfg(test)]
mod priority_tests {
    use super::*;
    #[test]
    fn packed_orders_do_not_grant_values_or_extend_source_time() {
        for n in 1u16..512 {
            let a = [n & 7, (n >> 3) & 7, (n >> 6) & 7];
            let count = a.iter().filter(|v| **v != 0).count();
            let canonical = count > 0
                && a[..count].iter().all(|v| (1..=4).contains(v))
                && a[count..].iter().all(|v| *v == 0)
                && (0..count).all(|i| a[..i].iter().all(|v| *v != a[i]));
            assert_eq!(valid_compact(n), canonical);
        }
        let mut b = [0u8; 34];
        b[..4].copy_from_slice(b"NXG1");
        b[4] = 5;
        b[5] = 1;
        b[7] = 1;
        b[8] = 1;
        b[16..24].copy_from_slice(&2000u64.to_le_bytes());
        b[24] = 9;
        b[28..30].copy_from_slice(&MISSING.to_le_bytes());
        b[32..34].copy_from_slice(&209u16.to_le_bytes()); // FPS, frame time, duration.
        let s = read_one(&mut &b[..], 0, || 2300).unwrap().1.unwrap();
        let v = s.project(7999).unwrap().0;
        assert_eq!(
            (v.priority, v.fps10, v.mean100, v.seconds),
            (209, None, None, 9)
        );
        assert!(s.project(8000).is_none());
        for (i, x) in [(5, 0), (7, 4), (28, 1), (32, 0), (33, 9)] {
            let mut bad = b;
            bad[i] = x;
            assert!(read_one(&mut &bad[..], 0, || 2300).is_err());
        }
        for n in 0..b.len() {
            assert!(read_one(&mut &b[..n], 0, || 2300).is_err());
        }
    }
}

#[cfg(test)]
mod visibility_packet_tests {
    use super::*;
    #[test]
    fn no_identity_or_metrics_and_original_hide_deadline() {
        let mut b = [0u8; 24];
        b[..4].copy_from_slice(b"NXG1");
        b[4] = 7;
        b[5] = 2;
        b[8] = 4;
        b[16..24].copy_from_slice(&1000u64.to_le_bytes());
        let (_, s) = read_one(&mut &b[..], 3, || 1500).unwrap();
        let s = s.unwrap();
        let (v, left) = s.project(6999).unwrap();
        assert!(
            v.hide_owned
                && v.cue.is_none()
                && v.chart.is_none()
                && v.fps10.is_none()
                && v.mean100.is_none()
                && v.alert.is_none()
        );
        assert_eq!(left, 1);
        assert!(s.project(7000).is_none());
        assert!(read_one(&mut &b[..], 3, || 7000).unwrap().1.is_none());
        assert!(read_one(&mut &b[..], 4, || 1500).is_err());
        assert!(read_one(&mut &b[..], 3, || 999).is_err());
        assert!(read_one(&mut &b[..23], 3, || 1500).is_err());
        b[6] = 1;
        assert!(read_one(&mut &b[..], 3, || 1500).is_err());
    }
}

#[cfg(test)]
mod pressure_tests {
    use super::*;
    fn plain() -> [u8; 56] {
        let mut b = [0; 56];
        b[..4].copy_from_slice(b"NXG1");
        b[4] = 2;
        b[5] = 1;
        b[6] = 1;
        b[8] = 3;
        b[16..24].copy_from_slice(&2000u64.to_le_bytes());
        b[24] = 12;
        b[28..30].copy_from_slice(&500u16.to_le_bytes());
        b[32..40].copy_from_slice(&2000u64.to_le_bytes());
        b[40..48].copy_from_slice(&2100u64.to_le_bytes());
        b[48] = 100;
        b[50] = 210;
        b[52..56].copy_from_slice(&2000u32.to_le_bytes());
        b
    }
    fn sensor() -> Vec<u8> {
        let mut b = plain().to_vec();
        b[4] = 8;
        b[6] = 1;
        b[7] = 2;
        b.extend_from_slice(&[1, 0, 209, 0]);
        for x in [2200u64, 96, 100] {
            b.extend_from_slice(&x.to_le_bytes());
        }
        b
    }
    #[test]
    fn hardware_and_frames_expire_independently_without_replacing_source() {
        let b = sensor();
        let (_, s) = read_one(&mut &b[..], 2, || 2200).unwrap();
        let s = s.unwrap();
        let (v, _) = s.project(2250).unwrap();
        assert_eq!(
            (
                v.priority,
                v.fps10,
                v.alert.unwrap().kind,
                v.pressure.unwrap().used
            ),
            (209, Some(500), 1, 96)
        );
        let v = s.project(5000).unwrap().0;
        assert!(v.alert.is_none() && v.fps10.is_none() && v.pressure.is_some());
        assert!(s.project(6200).unwrap().0.pressure.is_none());
        assert!(s.project(8000).is_none());
        for n in 0..b.len() {
            assert!(read_one(&mut &b[..n], 2, || 2200).is_err());
        }
        for (idx, val) in [
            (4, 9),
            (5, 0),
            (6, 2),
            (7, 8),
            (56, 7),
            (57, 1),
            (59, 8),
            (68, 101),
            (76, 0),
        ] {
            let mut bad = b.clone();
            bad[idx] = val;
            assert!(read_one(&mut &bad[..], 2, || 2200).is_err());
        }
    }
}

#[cfg(test)]
mod board_tests {
    use super::*;
    fn packet(high: bool) -> Vec<u8> {
        let mut b = vec![0u8; if high { 100 } else { 72 }];
        b[..4].copy_from_slice(b"NXG1");
        b[4] = 9;
        b[5] = 1;
        b[8] = if high { 60 } else { 32 };
        b[10..12].copy_from_slice(&501u16.to_le_bytes()); // temperature, busy, board VRAM
        b[12..20].copy_from_slice(&2000u64.to_le_bytes());
        b[20] = 58;
        b[21] = 0;
        b[32..40].copy_from_slice(&(3u64 << 30).to_le_bytes());
        let q = &mut b[40..];
        q[..4].copy_from_slice(b"NXG1");
        q[4] = if high { 8 } else { 1 };
        q[5] = 1;
        q[8] = 2;
        q[16..24].copy_from_slice(&2500u64.to_le_bytes());
        q[24] = 30;
        q[28..30].copy_from_slice(&MISSING.to_le_bytes());
        if high {
            q[6] = 3;
            q[7] = 1;
            q[36..44].copy_from_slice(&2600u64.to_le_bytes());
            q[44] = 96;
            q[52] = 100;
        }
        b
    }
    #[test]
    fn real_zero_unknown_and_three_timestamps_do_not_extend_each_other() {
        let mut b = packet(true);
        let s = read_one(&mut &b[..], 1, || 3000).unwrap().1.unwrap();
        let v = s.project(3000).unwrap().0;
        assert_eq!(
            (
                v.priority,
                v.board.unwrap().temp,
                v.board.unwrap().busy,
                v.board.unwrap().vram,
                v.pressure.unwrap().kind
            ),
            (501, Some(58), Some(0), Some((0, 3u64 << 30)), 3)
        );
        assert!(
            s.project(6600).unwrap().0.pressure.is_none()
                && s.project(6999).unwrap().0.board.is_some()
        );
        assert!(s.project(7000).unwrap().0.board.is_none() && s.project(8499).is_some());
        assert!(s.project(8500).is_none());
        b[12..20].fill(0);
        b[20] = 255;
        b[21] = 255;
        b[24..40].fill(0);
        let empty = read_one(&mut &b[..], 1, || 3000)
            .unwrap()
            .1
            .unwrap()
            .project(3000)
            .unwrap()
            .0;
        assert!(empty.board.is_none() && empty.pressure.is_some());
        let b = packet(false);
        for n in 0..b.len() {
            assert!(read_one(&mut &b[..n], 1, || 3000).is_err());
        }
        for (i, x) in [
            (5, 0),
            (6, 2),
            (8, 60),
            (10, 0),
            (11, 4),
            (20, 131),
            (21, 101),
            (22, 1),
            (39, 255),
            (44, 9),
            (45, 0),
        ] {
            let mut bad = b.clone();
            bad[i] = x;
            assert!(
                read_one(&mut &bad[..], 1, || 3000).is_err(),
                "unexpected valid {i}/{x}"
            );
        }
        let mut mismatched = b;
        mismatched[10..12].copy_from_slice(&5u16.to_le_bytes());
        assert!(read_one(&mut &mismatched[..], 1, || 3000).is_err());
    }
}
