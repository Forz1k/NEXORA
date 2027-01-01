//! One Windows session-notification registration per Island HWND. Clipboard and
//! capture metadata own separate logical leases; stopping either cannot unregister the other.
use super::Raw;
use std::cell::Cell;
#[link(name = "wtsapi32")]
unsafe extern "system" {
    fn WTSRegisterSessionNotification(w: Raw, flags: u32) -> i32;
    fn WTSUnRegisterSessionNotification(w: Raw) -> i32;
}
thread_local! {static LIVE:Cell<(usize,u8)>=const{Cell::new((0,0))};}
pub(super) fn acquire(w: Raw) -> bool {
    if w.is_null() {
        return false;
    }
    let id = w as usize;
    LIVE.with(|s| match s.get() {
        (h, n) if h == id && n == 1 => {
            s.set((h, 2));
            true
        }
        (_, 0) if unsafe { WTSRegisterSessionNotification(w, 0) } != 0 => {
            s.set((id, 1));
            true
        }
        _ => false,
    })
}
pub(super) fn release(w: Raw) {
    LIVE.with(|s| match s.get() {
        (h, 2) if h == w as usize => s.set((h, 1)),
        (h, 1) if h == w as usize => {
            unsafe { WTSUnRegisterSessionNotification(w) };
            s.set((0, 0));
        }
        _ => {}
    })
}
