//! An optional, bounded bitmap sidecar; Snapshot stays small and Copy. Only the authenticated
//! op3 route accepts it. The renderer never receives a filename, title, HICON, HWND or PID.
use super::gaming_snapshot::{Snapshot, read_one};
use std::io::{self, Read};
use std::sync::{Arc, Weak};
pub(crate) const TTL: u64 = 2000;
const SIDE: usize = 20;
const N: usize = SIDE * SIDE;
pub(crate) struct Tile {
    pub(crate) tick: u64,
    pub(super) pbgra: [u32; N],
}
impl Drop for Tile {
    fn drop(&mut self) {
        for p in &mut self.pbgra {
            unsafe { std::ptr::write_volatile(p, 0) }
        }
    }
}
#[derive(Default)]
pub(crate) struct SourceOrder {
    tick: u64,
    // A repeat may reuse, never extend, the exact bitmap. The reader does not own it after expiry.
    live: Weak<Tile>,
}
impl Tile {
    pub(crate) fn remaining(&self, now: u64) -> Option<u64> {
        let age = now.checked_sub(self.tick)?;
        (age < TTL).then(|| TTL - age)
    }
}
#[derive(Default, Clone)]
pub(crate) struct Packet {
    pub(crate) sample: Option<Snapshot>,
    pub(crate) tile: Option<Arc<Tile>>,
}
fn invalid() -> io::Error {
    io::ErrorKind::InvalidData.into()
}
pub(crate) fn read<R: Read>(
    r: &mut R,
    capable: bool,
    prior: u64,
    order: &mut SourceOrder,
    clock: impl FnOnce() -> u64,
) -> io::Result<(u64, Packet)> {
    let mut h = [0; 8];
    r.read_exact(&mut h)?;
    if h[4] != 10 {
        let (seq, sample) = read_one(&mut (&h[..]).chain(r), prior, clock)?;
        order.live = Weak::new();
        return Ok((seq, Packet { sample, tile: None }));
    }
    if !capable || h != *b"NXG1\x0a\x01\x00\x00" {
        return Err(invalid());
    }
    let mut m = [0u8; 16];
    r.read_exact(&mut m)?;
    let len = usize::from(u16::from_le_bytes([m[0], m[1]]));
    if !(32..=748).contains(&len) || m[2..4] != 1600u16.to_le_bytes() || m[4..8] != [0; 4] {
        return Err(invalid());
    }
    let tick = u64::from_le_bytes(m[8..].try_into().unwrap());
    let mut inner = [0; 748];
    let mut bytes = [0; N * 4];
    r.read_exact(&mut inner[..len])?;
    if !(1..=9).contains(&inner[4]) {
        return Err(invalid());
    }
    r.read_exact(&mut bytes)?;
    let now = clock(); // timestamp after the last byte
    if tick == 0 || tick < order.tick || tick > now {
        return Err(invalid());
    }
    let mut payload = &inner[..len];
    let (seq, sample) = read_one(&mut payload, prior, || now)?;
    // Even when projection has expired a revoke/hide/finish is not an allowed
    // carrier. V9 validates that its nested record is an active V1/2/3/6/8.
    let active_carrier = match inner[4] {
        4 => inner[5] == 2, // start cue only
        7 => false,         // hide
        _ => inner[5] == 1, // active, not a clear
    };
    if !payload.is_empty()
        || !active_carrier
        || sample
            .and_then(|s| s.project(now))
            .is_some_and(|(v, _)| v.hide_owned || v.cue.is_some_and(|c| c.phase != 2))
    {
        return Err(invalid());
    }
    let mut pbgra = [0; N];
    let mut ink = false;
    for (p, b) in pbgra.iter_mut().zip(bytes.as_chunks::<4>().0) {
        if b[..3].iter().any(|c| *c > b[3]) {
            return Err(invalid());
        }
        ink |= b[3] != 0;
        *p = u32::from_le_bytes(*b);
    }
    if !ink {
        return Err(invalid());
    }
    let repeat = if tick == order.tick {
        let old = order.live.upgrade().ok_or_else(invalid)?;
        if old.pbgra != pbgra {
            return Err(invalid());
        }
        Some(old)
    } else {
        None
    };
    // A correctly authenticated, shaped and ordered message may legitimately
    // arrive late. Withdraw only that optional leaf; never refresh stale pixels
    // or tear down independently valid numerical telemetry merely due to delay.
    // Advance the proof floor even when the previous Arc is held by the UI.
    if now - tick >= TTL || sample.is_none() {
        order.tick = tick;
        order.live = Weak::new();
        return Ok((seq, Packet { sample, tile: None }));
    }
    let tile = repeat.unwrap_or_else(|| {
        let t = Arc::new(Tile { tick, pbgra });
        order.tick = tick;
        order.live = Arc::downgrade(&t);
        t
    });
    Ok((
        seq,
        Packet {
            sample,
            tile: Some(tile),
        },
    ))
}

// Only input desktop identity, never screen pixels, titles or window enumeration. Fail closed if
// Windows denies access (for example during UAC), or the interactive desktop is not Default.
#[cfg(windows)]
pub(super) fn available_desktop() -> bool {
    use std::ffi::c_void;
    type H = *mut c_void;
    #[link(name = "user32")]
    unsafe extern "system" {
        fn OpenInputDesktop(flags: u32, inherit: i32, access: u32) -> H;
        fn GetUserObjectInformationW(
            h: H,
            index: i32,
            info: *mut c_void,
            bytes: u32,
            needed: *mut u32,
        ) -> i32;
        fn CloseDesktop(h: H) -> i32;
    }
    let h = unsafe { OpenInputDesktop(0, 0, 1) }; // DESKTOP_READOBJECTS
    if h.is_null() {
        return false;
    }
    let mut name = [0u16; 32];
    let mut needed = 0;
    let ok = unsafe { GetUserObjectInformationW(h, 2, name.as_mut_ptr().cast(), 64, &mut needed) };
    unsafe { CloseDesktop(h) };
    ok != 0 && needed == 16 && name[..8] == [68, 101, 102, 97, 117, 108, 116, 0]
}
#[cfg(test)]
mod tests {
    use super::*;
    fn packet(tick: u64) -> Vec<u8> {
        let mut b = vec![0; 24 + 32 + 1600];
        b[..8].copy_from_slice(b"NXG1\x0a\x01\x00\x00");
        b[8..10].copy_from_slice(&32u16.to_le_bytes());
        b[10..12].copy_from_slice(&1600u16.to_le_bytes());
        b[16..24].copy_from_slice(&tick.to_le_bytes());
        b[24..32].copy_from_slice(b"NXG1\x01\x01\x00\x00");
        b[32] = 2;
        b[40..48].copy_from_slice(&3000u64.to_le_bytes());
        b[52..54].fill(255);
        b[56..60].copy_from_slice(&[42, 0, 60, 92]);
        b
    }
    #[test]
    fn bounded_format_and_source_clock() {
        let src = packet(2400);
        let mut last = SourceOrder::default();
        let s = read(&mut &src[..], true, 1, &mut last, || 3000).unwrap().1;
        let i = s.tile.unwrap();
        assert_eq!(i.remaining(4399), Some(1));
        assert_eq!(i.remaining(4400), None);
        assert_eq!(i.remaining(2300), None);
        assert!(read(&mut &src[..], true, 2, &mut last, || 3001).is_err()); // replayed inner sequence
        let mut next = src.clone();
        next[32] = 3;
        let repeat = read(&mut &next[..], true, 2, &mut last, || 4399)
            .unwrap()
            .1
            .tile
            .unwrap();
        assert!(Arc::ptr_eq(&i, &repeat));
        assert_eq!(repeat.remaining(4399), Some(1));
        let expired = read(&mut &next[..], true, 2, &mut last, || 4400).unwrap().1;
        assert!(expired.tile.is_none() && expired.sample.is_some());
        let mut tamper = next.clone();
        tamper[56] = 10;
        assert!(read(&mut &tamper[..], true, 2, &mut last, || 3001).is_err());
        assert!(
            read(&mut &src[..], false, 0, &mut SourceOrder::default(), || {
                3000
            })
            .is_err()
        );
        assert!(read(&mut &src[..], true, 2, &mut SourceOrder::default(), || 3000).is_err());
        for tick in [0, 3100] {
            assert!(
                read(
                    &mut &packet(tick)[..],
                    true,
                    0,
                    &mut SourceOrder::default(),
                    || 3000
                )
                .is_err()
            )
        }
        for (off, v) in [
            (0, 0),
            (5, 0),
            (7, 1),
            (8, 31),
            (10, 22),
            (12, 1),
            (28, 10),
            (29, 0),
            (56, 93),
            (59, 0),
        ] {
            let mut bad = src.clone();
            bad[off] = v;
            assert!(
                read(&mut &bad[..], true, 0, &mut SourceOrder::default(), || 3000).is_err(),
                "{off}"
            );
        }
        let mut empty = src.clone();
        empty[56..].fill(0);
        assert!(
            read(
                &mut &empty[..],
                true,
                0,
                &mut SourceOrder::default(),
                || 3000
            )
            .is_err()
        );
        assert!(
            read(
                &mut &src[..src.len() - 1],
                true,
                0,
                &mut SourceOrder::default(),
                || 3000
            )
            .is_err()
        );
        let plain = read(&mut &src[24..56], true, 0, &mut last, || 3000)
            .unwrap()
            .1;
        assert!(plain.tile.is_none() && plain.sample.is_some());
        assert!(
            read(&mut &next[..], true, 2, &mut last, || 3002).is_err(),
            "re-arm old stamp after plain"
        );
    }
    #[test]
    fn late_valid_icon_preserves_its_inner_stream_but_never_rearms_its_pixels() {
        let mut order = SourceOrder::default();
        let stale = packet(2000);
        let (seq, p) = read(&mut &stale[..], true, 0, &mut order, || 4000).unwrap();
        assert_eq!(seq, 2);
        assert!(p.sample.is_some() && p.tile.is_none());
        let mut duplicate = stale.clone();
        duplicate[32] = 3;
        assert!(read(&mut &duplicate[..], true, 2, &mut order, || 4001).is_err());
        assert!(read(&mut &duplicate[..], true, 2, &mut order, || 3999).is_err()); // no resurrection
        let mut fresh = packet(4002);
        fresh[32] = 3;
        assert!(
            read(&mut &fresh[..], true, 2, &mut order, || 4003)
                .unwrap()
                .1
                .tile
                .is_some()
        );
        assert!(read(&mut &stale[..], true, 3, &mut order, || 4004).is_err()); // replay
        for now in [4000, 9010] {
            for (off, bad) in [(0, 0), (12, 1), (29, 0), (56, 255), (59, 0)] {
                let mut x = stale.clone();
                x[off] = bad;
                assert!(read(&mut &x[..], true, 0, &mut SourceOrder::default(), || now).is_err());
            }
        }
        // A structurally valid but prohibited end-cue must fail even when
        // read_one can no longer project its elapsed context.
        let mut end = vec![0u8; 24 + 64 + 1600];
        end[..24].copy_from_slice(&stale[..24]);
        end[8..10].copy_from_slice(&64u16.to_le_bytes());
        let cue = &mut end[24..88];
        cue[..8].copy_from_slice(b"NXG1\x04\x03\x01\x02");
        cue[8..16].copy_from_slice(&4u64.to_le_bytes());
        cue[16..24].copy_from_slice(&3000u64.to_le_bytes());
        cue[32..40].copy_from_slice(&3000u64.to_le_bytes());
        cue[40..42].copy_from_slice(&5000u16.to_le_bytes());
        cue[52..62].fill(255);
        end[88..].copy_from_slice(&stale[56..]);
        assert!(read_one(&mut &end[24..88], 0, || 4000).unwrap().1.is_some());
        assert!(read_one(&mut &end[24..88], 0, || 9010).unwrap().1.is_none());
        for now in [4000, 9010] {
            assert!(read(&mut &end[..], true, 0, &mut SourceOrder::default(), || now).is_err());
            // A hide packet is a 24-byte V7 record and cannot be a wrapped V10 inner.
            let mut hidden = stale.clone();
            hidden[28] = 7;
            hidden[29] = 2;
            assert!(
                read(
                    &mut &hidden[..],
                    true,
                    0,
                    &mut SourceOrder::default(),
                    || now
                )
                .is_err()
            );
        }
        let mut obsolete = SourceOrder::default();
        let (seq, p) = read(&mut &stale[..], true, 0, &mut obsolete, || 9100).unwrap();
        assert_eq!(seq, 2);
        assert!(p.sample.is_none() && p.tile.is_none()); // whole inner source expired, valid stream
        let mut newer = packet(9200);
        newer[32] = 3;
        newer[40..48].copy_from_slice(&9200u64.to_le_bytes());
        assert!(
            read(&mut &newer[..], true, 2, &mut obsolete, || 9201)
                .unwrap()
                .1
                .tile
                .is_some()
        );
    }
}
