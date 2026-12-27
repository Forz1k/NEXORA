//! Double-buffered GDI render; no desktop capture, transparency or render loop.
//! WM_PRINTCLIENT paints only our own scene, also used by synthetic hosted QA.
use super::{
    Data, DeleteObject, Focus, GetClientRect, GetSysColor, Raw, Rect, high_contrast, wide,
};
#[cfg(feature = "gsmtc-media")]
use crate::island_model::media::{Action, Mode};
use std::mem::zeroed;
use std::ptr::null_mut;
use std::time::Instant;

#[repr(C)]
struct Paint {
    dc: Raw,
    erase: i32,
    area: Rect,
    restore: i32,
    update: i32,
    reserved: [u8; 32],
}
#[link(name = "user32")]
unsafe extern "system" {
    fn BeginPaint(w: Raw, p: *mut Paint) -> Raw;
    fn EndPaint(w: Raw, p: *const Paint) -> i32;
    fn FillRect(dc: Raw, r: *const Rect, brush: Raw) -> i32;
    fn DrawTextW(dc: Raw, text: *const u16, len: i32, r: *mut Rect, flags: u32) -> i32;
}
#[link(name = "gdi32")]
unsafe extern "system" {
    fn CreateCompatibleDC(dc: Raw) -> Raw;
    fn CreateCompatibleBitmap(dc: Raw, w: i32, h: i32) -> Raw;
    fn SelectObject(dc: Raw, o: Raw) -> Raw;
    fn DeleteDC(dc: Raw) -> i32;
    fn BitBlt(
        dst: Raw,
        x: i32,
        y: i32,
        w: i32,
        h: i32,
        src: Raw,
        sx: i32,
        sy: i32,
        rop: u32,
    ) -> i32;
    fn CreateSolidBrush(color: u32) -> Raw;
    fn CreateFontW(
        height: i32,
        width: i32,
        escapement: i32,
        orientation: i32,
        weight: i32,
        italic: u32,
        underline: u32,
        strike: u32,
        charset: u32,
        out: u32,
        clip: u32,
        quality: u32,
        pitch: u32,
        name: *const u16,
    ) -> Raw;
    fn SetTextColor(dc: Raw, c: u32) -> u32;
    fn SetBkMode(dc: Raw, mode: i32) -> i32;
}
fn rgb(h: u32) -> u32 {
    ((h >> 16) & 255) | (h & 0xff00) | ((h & 255) << 16)
}
fn fill(dc: Raw, r: Rect, c: u32) {
    let brush = unsafe { CreateSolidBrush(c) };
    if !brush.is_null() {
        unsafe {
            FillRect(dc, &r, brush);
            DeleteObject(brush)
        };
    }
}
fn label(dc: Raw, s: &str, mut r: Rect, size: i32, weight: i32, color: u32) {
    let font = unsafe {
        CreateFontW(
            -size,
            0,
            0,
            0,
            weight,
            0,
            0,
            0,
            1,
            0,
            0,
            5,
            0,
            wide("Segoe UI").as_ptr(),
        )
    };
    let old = if font.is_null() {
        null_mut()
    } else {
        unsafe { SelectObject(dc, font) }
    };
    unsafe {
        SetBkMode(dc, 1);
        SetTextColor(dc, color);
        DrawTextW(dc, wide(s).as_ptr(), -1, &mut r, 0x24 | 0x8000 | 0x800)
    }; // vertically centered single line, end ellipsis, literal ampersands
    if !font.is_null() {
        unsafe {
            if !old.is_null() {
                SelectObject(dc, old);
            }
            DeleteObject(font)
        };
    }
}
pub(super) fn paint_window(w: Raw, d: &Data) {
    let mut p: Paint = unsafe { zeroed() };
    let dc = unsafe { BeginPaint(w, &mut p) };
    if !dc.is_null() {
        render(dc, w, d);
        // Only a genuinely visible, fully painted action is clickable.
        let mut area = Rect::default();
        d.aurora_presented.set(
            d.aurora_route.is_some()
                && !d.suppressed.get()
                && !d.passthrough.get()
                && d.curve.get().to == 1.
                && unsafe { GetClientRect(w, &mut area) } != 0
                && area.r >= d.dip(317)
                && area.b >= d.dip(164),
        );
        #[cfg(feature = "gsmtc-media")]
        {
            let mut r = Rect::default();
            if d.media_enabled.get()
                && !d.suppressed.get()
                && !d.passthrough.get()
                && unsafe { GetClientRect(w, &mut r) } != 0
                && r.r >= d.dip(315)
                && r.b >= d.dip(234 + d.aurora_extra())
            {
                d.media_presented.set(d.media_view.borrow().generation);
            } else {
                d.media_presented.set(0);
            }
        }
        unsafe { EndPaint(w, &p) };
    }
}
pub(super) fn render(dc: Raw, w: Raw, d: &Data) {
    let mut r = Rect::default();
    if unsafe { GetClientRect(w, &mut r) } == 0 || r.r <= 0 || r.b <= 0 {
        return;
    }
    let mem = unsafe { CreateCompatibleDC(dc) };
    let bm = if !mem.is_null() {
        unsafe { CreateCompatibleBitmap(dc, r.r, r.b) }
    } else {
        null_mut()
    };
    let old = if !bm.is_null() {
        unsafe { SelectObject(mem, bm) }
    } else {
        null_mut()
    };
    let buffered = !old.is_null() && old as isize != -1;
    let surface = if buffered { mem } else { dc };
    let hc = high_contrast();
    let (bg, ink, low, accent, rule) = if hc {
        unsafe {
            (
                GetSysColor(5),
                GetSysColor(8),
                GetSysColor(8),
                GetSysColor(13),
                GetSysColor(8),
            )
        }
    } else {
        (
            rgb(0x121521),
            rgb(0xf3f5ff),
            rgb(0xadbad1),
            rgb(0xad98ff),
            rgb(0x36324b),
        )
    };
    fill(surface, r, bg);
    let dp = |v: i32| d.dip(v);
    let rr = |l, t, right, bottom| Rect {
        l: dp(l),
        t: dp(t),
        r: dp(right).min(r.r),
        b: dp(bottom).min(r.b),
    };
    // Three separate uprights form a small registered NEXORA signal, not a fake audio waveform.
    for (l, t, b) in [(16, 18, 23), (21, 13, 27), (26, 16, 24)] {
        fill(surface, rr(l, t, l + 3, b), accent);
    }
    let focus = d.focus.get();
    let head = match focus {
        Focus::Running(_) | Focus::Paused(_) => {
            let seconds = focus.remaining(Instant::now()).unwrap_or_default();
            let caption = if matches!(focus, Focus::Paused(_)) {
                "Пауза"
            } else {
                "Таймер"
            };
            format!("{caption}  {:02}:{:02}", seconds / 60, seconds % 60)
        }
        Focus::Done => "Время вышло".to_string(),
        Focus::Idle => "NEXORA Island".to_string(),
    };
    label(surface, &head, rr(40, 0, 303, 40), dp(15), 600, ink);
    if r.b > dp(62) {
        fill(surface, rr(16, 43, 316, 44), rule);
        label(surface, "СИСТЕМА", rr(18, 50, 304, 68), dp(10), 600, low);
        label(
            surface,
            &d.power.borrow(),
            rr(18, 68, 310, 92),
            dp(17),
            600,
            ink,
        );
    }
    if r.b > dp(100) {
        fill(
            surface,
            rr(15, 98, 317, 126),
            if hc { bg } else { rgb(0x28253c) },
        );
        let action = match focus {
            Focus::Idle => "Старт · 5 минут",
            Focus::Running(_) => "Приостановить",
            Focus::Paused(_) => "Продолжить",
            Focus::Done => "Скрыть результат",
        };
        let cancel = focus.allows(super::FocusCommand::Cancel);
        let edge = if cancel {
            super::CANCEL_X
        } else {
            super::OPTIONS_X
        };
        label(
            surface,
            action,
            rr(25, 97, edge - 4, 127),
            dp(13),
            600,
            if hc { ink } else { accent },
        );
        if cancel {
            fill(
                surface,
                rr(super::CANCEL_X - 1, 102, super::CANCEL_X, 122),
                rule,
            );
            label(
                surface,
                "Отмена",
                rr(super::CANCEL_X + 10, 97, super::OPTIONS_X - 4, 127),
                dp(13),
                600,
                ink,
            );
        }
        fill(
            surface,
            rr(super::OPTIONS_X - 1, 102, super::OPTIONS_X, 122),
            rule,
        );
        label(
            surface,
            "Таймер ▾",
            rr(super::OPTIONS_X + 8, 97, 315, 127),
            dp(13),
            600,
            ink,
        );
    }
    if d.aurora_route.is_some() && r.r >= dp(317) && r.b >= dp(164) {
        fill(
            surface,
            rr(15, 134, 317, 164),
            if hc { bg } else { rgb(0x28253c) },
        );
        label(
            surface,
            d.aurora_result.get().label(),
            rr(25, 134, 306, 164),
            dp(13),
            600,
            if hc { ink } else { accent },
        );
    }
    #[cfg(feature = "gsmtc-media")]
    if d.media_enabled.get() && r.b > dp(140 + d.aurora_extra()) {
        let shift = d.aurora_extra();
        let media_rr = |l, t, right, bottom| rr(l, t + shift, right, bottom + shift);
        let view = d.media_view.borrow();
        fill(surface, media_rr(16, 137, 316, 138), rule);
        let state = if view.state.is_empty() {
            "МЕДИА".to_owned()
        } else if view.source.is_empty() {
            view.state.to_owned()
        } else {
            format!("{} · {}", view.state, view.source)
        };
        let picker = view.generation != 0 && r.r >= dp(315) && r.b >= dp(234 + shift);
        label(
            surface,
            &state,
            media_rr(18, 141, if picker { 238 } else { 314 }, 159),
            dp(10),
            600,
            low,
        );
        if picker {
            fill(
                surface,
                media_rr(242, 140, 314, 159),
                if hc { bg } else { rgb(0x28253c) },
            );
            label(
                surface,
                "Плееры",
                media_rr(250, 140, 312, 159),
                dp(10),
                600,
                if hc { ink } else { accent },
            );
        }
        label(
            surface,
            &view.title,
            media_rr(18, 159, 314, 182),
            dp(15),
            600,
            ink,
        );
        label(
            surface,
            &view.artist,
            media_rr(18, 182, 314, 203),
            dp(12),
            400,
            low,
        );
        if r.b >= dp(234 + shift) && r.r >= dp(315) {
            for action in view.actions() {
                let x = match action {
                    Action::Previous => 18,
                    Action::Play | Action::Pause => 120,
                    Action::Next => 222,
                };
                fill(
                    surface,
                    media_rr(x, 207, x + 90, 233),
                    if hc { bg } else { rgb(0x28253c) },
                );
                label(
                    surface,
                    action.label(),
                    media_rr(x + 9, 206, x + 88, 234),
                    dp(12),
                    600,
                    if hc { ink } else { accent },
                );
            }
            label(
                surface,
                if view.result.is_empty() {
                    match view.mode {
                        Mode::FollowWindows => "Авто · текущая Windows",
                        Mode::Fixed => "Выбрана вручную",
                        Mode::ChooseAgain => "Требуется выбор плеера",
                    }
                } else {
                    view.result
                },
                media_rr(18, 235, 314, 252),
                dp(10),
                400,
                low,
            );
        }
    }
    if buffered {
        unsafe {
            BitBlt(dc, 0, 0, r.r, r.b, mem, 0, 0, 0x00CC0020);
            SelectObject(mem, old)
        };
    }
    if !bm.is_null() {
        unsafe { DeleteObject(bm) };
    }
    if !mem.is_null() {
        unsafe { DeleteDC(mem) };
    }
}
