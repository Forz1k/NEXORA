// One-way authenticated parent/child route. One latest sample, one pending wake, independent source TTLs.
use super::super::{
    DispatchMessageW, GetMessageW, KillTimer, Msg, SetTimer, TranslateMessage,
    island::{
        Island,
        gaming_icon::{self, Packet},
    },
};
use std::io;
use std::ptr::null_mut;
use std::sync::{Arc, Mutex};
const WAKE: u32 = 0x8000 + 0x3b0;
#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetTickCount64() -> u64;
    fn GetCurrentThreadId() -> u32;
}
#[link(name = "user32")]
unsafe extern "system" {
    fn PostThreadMessageW(thread: u32, message: u32, w: usize, l: isize) -> i32;
}
#[derive(Default)]
struct Slot {
    latest: Option<Packet>,
    posted: bool,
}
impl Slot {
    fn publish(&mut self, s: Option<Packet>) -> bool {
        self.latest = s;
        !std::mem::replace(&mut self.posted, true)
    }
    fn read(&mut self, wake: bool, now: u64) -> Option<Packet> {
        if wake {
            self.posted = false
        }
        if let Some(p) = self.latest.as_mut()
            && p.tile.as_ref().is_some_and(|t| t.remaining(now).is_none())
        {
            p.tile = None;
        }
        self.latest.clone()
    }
}
pub(super) fn run(island: &Island, icons: bool) -> u8 {
    if icons {
        island.enable_game_icon_session();
    }
    #[cfg(nexora_gaming_pair_probe)]
    if island.qualify_owned_gaming_paint().is_err() {
        return 2;
    }
    let thread = unsafe { GetCurrentThreadId() };
    let state: Arc<Mutex<Slot>> = Arc::default();
    let pending = state.clone();
    if std::thread::Builder::new()
        .name("island-gaming-read".into())
        .spawn(move || {
            let mut input = io::stdin().lock();
            let mut prior = 0;
            let mut last_icon = gaming_icon::SourceOrder::default();
            let write = |sample| {
                let post = pending.lock().is_ok_and(|mut slot| slot.publish(sample));
                !post || unsafe { PostThreadMessageW(thread, WAKE, 0, 0) } != 0
            };
            while let Ok((seq, sample)) =
                gaming_icon::read(&mut input, icons, prior, &mut last_icon, || unsafe {
                    GetTickCount64()
                })
            {
                prior = seq;
                if !write(Some(sample)) {
                    break;
                }
            }
            write(None); // terminal revoke overwrites any previously queued value (malformed, truncation or EOF)
        })
        .is_err()
    {
        return 2;
    }
    let mut timer = 0;
    let mut applied = None;
    let mut applied_icon = false;
    let mut msg: Msg = unsafe { std::mem::zeroed() };
    loop {
        let r = unsafe { GetMessageW(&mut msg, null_mut(), 0, 0) };
        if r <= 0 {
            if timer != 0 {
                unsafe { KillTimer(null_mut(), timer) };
            }
            return if r == 0 { 0 } else { 2 };
        }
        let wake = msg.window.is_null() && msg.msg == WAKE;
        if wake
            || msg.window.is_null() && msg.msg == super::super::island::gaming_snapshot::RECHECK
            || timer != 0 && msg.window.is_null() && msg.msg == 0x113 && msg.w == timer
        {
            let now = unsafe { GetTickCount64() };
            let packet = state
                .lock()
                .ok()
                .and_then(|mut slot| slot.read(wake, now))
                .unwrap_or_default();
            let mut sample = packet.sample;
            let mut tile = packet.tile.filter(|i| island.icon_allowed(i.tick));
            let mut view = sample.and_then(|s| island.projected_game(s, now));
            if timer != 0 {
                unsafe { KillTimer(null_mut(), timer) };
                timer = 0;
            }
            if let Some((v, left)) = view {
                if v.hide_owned || v.cue.is_some_and(|c| c.phase != 2) {
                    tile = None;
                }
                let left = tile
                    .as_ref()
                    .and_then(|i| i.remaining(now))
                    .map_or(left, |t| left.min(t).min(250));
                timer = unsafe { SetTimer(null_mut(), 0, left as u32, null_mut()) };
            }
            if timer == 0 {
                sample = None;
                tile = None;
                view = None
            }
            let visible = view.map(|v| v.0);
            // Refresh exact source timestamps even when the numeric readout is unchanged.
            let has_icon = tile.is_some();
            let changed = visible != applied || has_icon != applied_icon;
            island.apply_game_packet(sample, tile, changed);
            applied_icon = has_icon;
            #[cfg(nexora_gaming_pair_probe)]
            if changed && island.qualify_owned_gaming_paint().is_err() {
                return 2;
            }
            applied = visible;
            continue;
        }
        unsafe {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn no_wake_flood_and_clear_beats_pending() {
        let mut s = Slot::default();
        assert!(s.publish(None));
        for _ in 0..1000 {
            assert!(!s.publish(None));
        }
        assert!(s.read(false, 1).is_none());
        assert!(!s.publish(None));
        assert!(s.read(true, 1).is_none());
        assert!(s.publish(None));
    }
}
