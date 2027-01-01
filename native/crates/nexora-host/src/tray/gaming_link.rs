// One-way authenticated parent/child route. One latest sample, one pending wake, independent source TTLs.
use super::super::{
    DispatchMessageW, GetMessageW, KillTimer, Msg, SetTimer, TranslateMessage,
    island::{
        Island,
        gaming_snapshot::{Snapshot, read_one},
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
    latest: Option<Snapshot>,
    posted: bool,
}
impl Slot {
    fn publish(&mut self, s: Option<Snapshot>) -> bool {
        self.latest = s;
        !std::mem::replace(&mut self.posted, true)
    }
    fn read(&mut self, wake: bool) -> Option<Snapshot> {
        if wake {
            self.posted = false
        }
        self.latest
    }
}
pub(super) fn run(island: &Island) -> u8 {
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
            let write = |sample| {
                let post = pending.lock().is_ok_and(|mut slot| slot.publish(sample));
                !post || unsafe { PostThreadMessageW(thread, WAKE, 0, 0) } != 0
            };
            while let Ok((seq, sample)) =
                read_one(&mut input, prior, || unsafe { GetTickCount64() })
            {
                prior = seq;
                if !write(sample) {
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
            let mut sample = state.lock().ok().and_then(|mut slot| slot.read(wake));
            let mut view = sample.and_then(|s| island.projected_game(s, now));
            if timer != 0 {
                unsafe { KillTimer(null_mut(), timer) };
                timer = 0;
            }
            if let Some((_, left)) = view {
                timer = unsafe { SetTimer(null_mut(), 0, left as u32, null_mut()) };
            }
            if timer == 0 {
                sample = None;
                view = None
            }
            let visible = view.map(|v| v.0);
            // Refresh exact source timestamps even when the numeric readout is unchanged.
            let changed = visible != applied;
            island.set_live_gaming(sample, changed);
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
        assert!(s.read(false).is_none());
        assert!(!s.publish(None));
        assert!(s.read(true).is_none());
        assert!(s.publish(None));
    }
}
