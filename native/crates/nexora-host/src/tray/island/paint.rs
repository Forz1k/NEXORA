//! Double-buffered GDI render; no desktop capture, transparency or render loop.
//! WM_PRINTCLIENT paints only our own scene, also used by synthetic hosted QA.
use super::scene::{self, Icon, Page};
use super::{
    CreateRoundRectRgn, Data, DeleteObject, Focus, GetClientRect, GetSysColor, Raw, Rect,
    high_contrast, wide,
};
#[cfg(feature = "gsmtc-media")]
use crate::island_model::media::Mode;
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
    fn FillRgn(dc: Raw, region: Raw, brush: Raw) -> i32;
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
// Own both handles only until FillRgn returns; never select them into the target DC.
// Failure leaves a flat readable fallback. Unlike SetWindowRgn, FillRgn does not own its region.
fn rounded(dc: Raw, r: Rect, diameter: i32, color: u32) {
    if r.r <= r.l || r.b <= r.t {
        return;
    }
    let diameter = diameter.clamp(1, (r.r - r.l).min(r.b - r.t));
    let region = unsafe { CreateRoundRectRgn(r.l, r.t, r.r + 1, r.b + 1, diameter, diameter) };
    let brush = unsafe { CreateSolidBrush(color) };
    let drawn = !region.is_null() && !brush.is_null() && unsafe { FillRgn(dc, region, brush) } != 0;
    if !region.is_null() {
        unsafe { DeleteObject(region) };
    }
    if !brush.is_null() {
        unsafe { DeleteObject(brush) };
    }
    if !drawn {
        fill(dc, r, color);
    }
}
fn inset(r: Rect, size: i32) -> Rect {
    Rect {
        l: r.l + size,
        t: r.t + size,
        r: r.r - size,
        b: r.b - size,
    }
}
fn label(dc: Raw, s: &str, r: Rect, size: i32, weight: i32, color: u32) {
    draw_label(dc, s, r, size, weight, color, false)
}
fn label_center(dc: Raw, s: &str, r: Rect, size: i32, weight: i32, color: u32) {
    draw_label(dc, s, r, size, weight, color, true)
}
fn draw_label(dc: Raw, s: &str, mut r: Rect, size: i32, weight: i32, color: u32, center: bool) {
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
        DrawTextW(
            dc,
            wide(s).as_ptr(),
            -1,
            &mut r,
            0x24 | 0x8000 | 0x800 | u32::from(center),
        )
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
        let mut r = Rect::default();
        let ok = unsafe { GetClientRect(w, &mut r) } != 0 && d.can_paint_controls(w, r);
        d.drawn
            .set(ok.then(|| (d.page.get(), d.logical(r.r), d.logical(r.b))));
        d.aurora_presented
            .set(ok && d.page.get() == Page::Home && d.aurora_route.is_some());
        #[cfg(feature = "gsmtc-media")]
        d.media_presented.set(
            if ok && d.page.get() == Page::Music && d.media_enabled.get() {
                d.media_view.borrow().generation
            } else {
                0
            },
        );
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
    draw_scene(surface, r, d);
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

#[link(name = "gdi32")]
unsafe extern "system" {
    fn CreatePen(style: i32, width: i32, color: u32) -> Raw;
    fn Polyline(dc: Raw, p: *const super::Point, n: i32) -> i32;
}
fn stroke_icon(dc: Raw, icon: Icon, x: i32, y: i32, size: i32, color: u32) {
    // Segoe symbols differ on Server and client Windows. These paths draw the same simple
    // line icons in both, independent of symbol fonts or off-screen Desktop content.
    let segments: &[&[(i32, i32)]] = match icon {
        Icon::Home => &[
            &[(2, 11), (12, 3), (22, 11)],
            &[
                (5, 10),
                (5, 21),
                (10, 21),
                (10, 15),
                (14, 15),
                (14, 21),
                (19, 21),
                (19, 10),
            ],
        ],
        Icon::Clock => &[
            &[
                (12, 2),
                (17, 3),
                (21, 7),
                (22, 12),
                (21, 17),
                (17, 21),
                (12, 22),
                (7, 21),
                (3, 17),
                (2, 12),
                (3, 7),
                (7, 3),
                (12, 2),
            ],
            &[(12, 6), (12, 12), (16, 15)],
        ],
        Icon::Power => &[
            &[(3, 6), (18, 6), (18, 18), (3, 18), (3, 6)],
            &[(20, 10), (20, 14)],
            &[(7, 9), (7, 15)],
            &[(11, 9), (11, 15)],
        ],
        Icon::Sound => &[
            &[
                (2, 10),
                (6, 10),
                (12, 5),
                (12, 19),
                (6, 14),
                (2, 14),
                (2, 10),
            ],
            &[(15, 9), (17, 12), (15, 15)],
            &[(18, 6), (21, 9), (22, 12), (21, 15), (18, 18)],
        ],
        Icon::Options => &[
            &[(2, 7), (10, 7)],
            &[(14, 7), (22, 7)],
            &[(11, 4), (14, 4), (14, 10), (11, 10), (11, 4)],
            &[(2, 17), (6, 17)],
            &[(9, 17), (22, 17)],
            &[(6, 14), (9, 14), (9, 20), (6, 20), (6, 14)],
        ],
        Icon::Aurora => &[&[
            (12, 2),
            (15, 9),
            (22, 12),
            (15, 15),
            (12, 22),
            (9, 15),
            (2, 12),
            (9, 9),
            (12, 2),
        ]],
        Icon::Back => &[&[(15, 4), (7, 12), (15, 20)]],
        #[cfg(feature = "gsmtc-media")]
        Icon::Music => &[
            &[(7, 17), (7, 6), (20, 3), (20, 15)],
            &[(7, 9), (20, 6)],
            &[
                (7, 16),
                (4, 16),
                (2, 18),
                (3, 20),
                (6, 20),
                (7, 18),
                (7, 16),
            ],
            &[
                (20, 14),
                (17, 14),
                (15, 16),
                (16, 18),
                (19, 18),
                (20, 16),
                (20, 14),
            ],
        ],
    };
    let pen = unsafe { CreatePen(0, (size / 11).max(1), color) };
    if pen.is_null() {
        return;
    }
    let old = unsafe { SelectObject(dc, pen) };
    if !old.is_null() && old as isize != -1 {
        let mut buf: [super::Point; 16] = std::array::from_fn(|_| super::Point::default());
        for path in segments {
            for (o, &(px, py)) in buf.iter_mut().zip(path.iter()) {
                o.x = x + px * size / 24;
                o.y = y + py * size / 24;
            }
            unsafe { Polyline(dc, buf.as_ptr(), path.len() as i32) };
        }
        unsafe { SelectObject(dc, old) };
    }
    unsafe { DeleteObject(pen) };
}
fn draw_scene(dc: Raw, area: Rect, d: &Data) {
    let dpi = d.dpi() as i32;
    let dp = |v: i32| (v * dpi + 48) / 96;
    let w = d.logical(area.r);
    let h = d.original_y(d.logical(area.b));
    let rect = |l, t, r, b| Rect {
        l: dp(l),
        t: dp(d.fit_y(t)),
        r: dp(r),
        b: dp(d.fit_y(b)),
    };
    let hc = high_contrast();
    let theme = |v, system| {
        if hc {
            unsafe { GetSysColor(system) }
        } else {
            rgb(v)
        }
    };
    let ground = theme(0x090b12, 5);
    let panel = theme(0x141824, 5);
    let card = theme(0x1a2030, 5);
    let tile = theme(0x222737, 5);
    let edge = theme(0x343c50, 8);
    let outer = theme(0x4d4768, 8);
    let ink = theme(0xf3f5ff, 8);
    let low = theme(0xa6aec2, 8);
    let accent = theme(0xb9a7ff, 8);
    let active = theme(0x332c4b, 5);
    let box_ = |r: Rect, radius, color, line| {
        rounded(dc, r, dp(radius * 2), line);
        rounded(dc, inset(r, dp(1).max(1)), dp(radius * 2 - 2), color);
    };
    let txt = |s: &str, l, t, r, b, sz, bold, c| {
        if r > l && b > t {
            label(dc, s, rect(l, t, r, b), dp(sz), bold, c)
        }
    };
    let icon = |i, x, y, s, c| stroke_icon(dc, i, dp(x), dp(d.fit_y(y)), dp(s), c);
    fill(dc, area, ground);
    let pill = scene::pill(w);
    box_(
        rect(pill.l, 0, pill.r, 40),
        20,
        theme(0x0b0d16, 5),
        theme(0x60547d, 8),
    );
    icon(Icon::Clock, pill.l + 13, 12, 16, theme(0xc7b7ff, 8));
    let time = d.clock();
    let f = d.focus.get();
    let mut header = super::clock_caption(time);
    if f != Focus::Idle {
        header = match f {
            Focus::Running(_) | Focus::Paused(_) => {
                let sec = f.remaining(Instant::now()).unwrap_or_default();
                format!(
                    "{} · {:02}:{:02}",
                    if matches!(f, Focus::Paused(_)) {
                        "Пауза"
                    } else {
                        "Таймер"
                    },
                    sec / 60,
                    sec % 60
                )
            }
            Focus::Done => "Время вышло".into(),
            Focus::Idle => unreachable!(),
        };
    }
    txt(&header, pill.l + 38, 0, pill.r - 24, 40, 13, 600, ink);
    txt("›", pill.r - 20, 0, pill.r - 7, 40, 17, 500, low);
    if h <= scene::PANEL_Y + 3 || w < 340 {
        return;
    }
    box_(rect(0, scene::PANEL_Y, w, h), 20, panel, outer);
    let page = d.page.get();
    if h < 98 {
        return;
    }
    let s = scene::split(w);
    if !matches!(page, Page::Timer | Page::Volume) {
        fill(dc, rect(18, 109, w - 18, 110), edge);
    }
    match page {
        Page::Home => {
            txt(
                match time[4] {
                    0..=4 => "Доброй ночи",
                    5..=11 => "Доброе утро",
                    12..=17 => "Добрый день",
                    _ => "Добрый вечер",
                },
                18,
                117,
                w - 166,
                154,
                23,
                650,
                ink,
            );
            txt(
                "Локальные инструменты",
                w - 161,
                122,
                w - 16,
                150,
                12,
                400,
                low,
            );
            if scene::narrow(w) {
                box_(rect(16, 163, w - 16, 445), 12, card, edge);
                txt("Быстрое управление", 28, 174, w - 30, 203, 15, 600, ink);
            } else {
                box_(rect(16, 163, s, 432), 12, card, edge);
                txt("Быстрое управление", 28, 174, s - 10, 203, 15, 600, ink);
                box_(rect(s + 9, 163, w - 16, 333), 12, card, edge);
                #[cfg(feature = "gsmtc-media")]
                {
                    let v = d.media_view.borrow();
                    txt("Сейчас играет", s + 23, 174, w - 25, 202, 15, 600, ink);
                    box_(rect(s + 24, 214, s + 78, 268), 8, theme(0x433752, 5), outer);
                    icon(Icon::Music, s + 35, 225, 31, ink);
                    let cap = if !d.media_enabled.get() {
                        "Медиа не подключены"
                    } else if !v.title.is_empty() {
                        &v.title
                    } else if !v.state.is_empty() {
                        v.state
                    } else {
                        "Нет активной сессии"
                    };
                    txt(cap, s + 91, 211, w - 25, 243, 15, 600, ink);
                    txt(&v.artist, s + 91, 244, w - 25, 271, 12, 400, low);
                }
                #[cfg(not(feature = "gsmtc-media"))]
                {
                    txt("Фокус", s + 23, 174, w - 25, 202, 15, 600, ink);
                    icon(Icon::Clock, s + 24, 216, 25, accent);
                    txt(
                        if f == Focus::Idle {
                            "Таймер не запущен"
                        } else {
                            &header
                        },
                        s + 58,
                        212,
                        w - 25,
                        248,
                        14,
                        450,
                        low,
                    );
                }
                box_(rect(s + 9, 341, w - 16, 453), 12, card, edge);
                txt("Питание", s + 23, 350, w - 26, 379, 15, 600, ink);
                icon(Icon::Power, s + 24, 393, 25, accent);
                txt(&d.power.borrow(), s + 59, 385, w - 27, 431, 17, 600, ink);
            }
            box_(rect(16, 462, w - 16, 590), 12, card, edge);
            txt("Инструменты", 28, 471, w - 28, 499, 15, 600, ink);
        }
        Page::Volume => {
            icon(Icon::Sound, 18, 92, 24, ink);
            let read = d.volume_read.get();
            txt(
                if w < 430 {
                    "ЗВУК"
                } else {
                    "ГРОМКОСТЬ · СНИМОК"
                },
                54,
                65,
                w - 218,
                87,
                10,
                600,
                low,
            );
            txt(
                &read
                    .map(|s| s.label().replace("Громкость Windows: ", ""))
                    .unwrap_or("Недоступно".into()),
                54,
                86,
                w - 219,
                109,
                16,
                600,
                ink,
            );
            if let Some(state) = read {
                let len = (w - 278).clamp(10, 129);
                let right = 54 + len;
                rounded(dc, rect(54, 116, right, 122), dp(6), edge);
                let x = 54 + (state.display_percent() as i32 * len) / 100;
                if x > 54 {
                    rounded(dc, rect(54, 116, x, 122), dp(6), accent)
                }
                rounded(dc, rect(x - 5, 113, x + 6, 125), dp(12), accent);
            }
        }
        Page::Timer => {
            icon(Icon::Clock, 16, 78, 28, ink);
            let sec = f
                .remaining(Instant::now())
                .unwrap_or(if matches!(f, Focus::Idle) { 300 } else { 0 });
            let cap = match f {
                Focus::Idle => "ТАЙМЕР",
                Focus::Running(_) => "ДО КОНЦА",
                Focus::Paused(_) => "НА ПАУЗЕ",
                Focus::Done => "ЗАВЕРШЁН",
            };
            let end = (w - 225).max(104) - 3;
            txt(cap, 53, 64, end, 87, 10, 600, low);
            txt(
                &format!("{:02}:{:02}", sec / 60, sec % 60),
                53,
                84,
                end,
                118,
                22,
                650,
                ink,
            );
        }
        Page::Power => {
            box_(rect(16, 121, w - 16, 245), 12, card, edge);
            txt("Питание компьютера", 30, 131, w - 22, 159, 16, 600, ink);
            icon(Icon::Power, 30, 169, 22, accent);
            txt(&d.power.borrow(), 63, 160, w - 30, 195, 18, 600, ink);
        }
        #[cfg(feature = "gsmtc-media")]
        Page::Music => {
            let v = d.media_view.borrow();
            box_(rect(17, 119, 122, 211), 10, theme(0x433752, 5), outer);
            icon(Icon::Music, 47, 145, 43, ink);
            txt(
                if d.media_enabled.get() {
                    v.state
                } else {
                    "МЕДИА WINDOWS"
                },
                138,
                119,
                w - 20,
                144,
                12,
                600,
                low,
            );
            let title = if !d.media_enabled.get() {
                "Медиа не подключены"
            } else if !v.title.is_empty() {
                &v.title
            } else {
                "Нет доступного трека"
            };
            txt(title, 138, 143, w - 20, 181, 24, 650, ink);
            txt(&v.artist, 138, 182, w - 20, 209, 14, 400, low);
            if d.media_enabled.get() {
                box_(rect(16, 270, w - 16, 337), 12, card, edge);
                txt(
                    if v.source.is_empty() {
                        "Источник Windows"
                    } else {
                        &v.source
                    },
                    28,
                    273,
                    w - 195,
                    300,
                    13,
                    600,
                    ink,
                );
                let detail = if !v.result.is_empty() {
                    v.result
                } else {
                    match v.mode {
                        Mode::Fixed => "Выбран вручную",
                        Mode::ChooseAgain => "Выбери плеер",
                        Mode::FollowWindows => "Текущая сессия Windows",
                    }
                };
                txt(detail, 28, 300, w - 190, 325, 12, 400, low);
            }
        }
    }
    for b in scene::buttons(d, w) {
        let r = b.area;
        if !b.fits(w, h) {
            continue;
        }
        let tab = r.t == 65;
        let strong = b.primary && !tab;
        let face = if strong {
            theme(0x9d87ff, 13)
        } else if b.primary {
            active
        } else if tab {
            panel
        } else {
            tile
        };
        let fore = if strong {
            theme(0x130e29, 14)
        } else if b.primary {
            accent
        } else {
            ink
        };
        if !tab || b.primary {
            box_(
                rect(r.l, r.t, r.r, r.b),
                if tab { 7 } else { 8 },
                face,
                if tab && b.primary {
                    theme(0x67568c, 8)
                } else if b.primary {
                    accent
                } else {
                    edge
                },
            );
        }
        let wide = r.r - r.l;
        if tab {
            let c = if b.primary { ink } else { low };
            if let Some(ic) = b.icon {
                if w < 550 {
                    icon(ic, (r.l + r.r) / 2 - 7, r.t + 3, 14, c);
                    label_center(
                        dc,
                        &b.text,
                        rect(r.l + 1, r.t + 17, r.r - 1, r.b),
                        dp(10),
                        500,
                        c,
                    );
                } else {
                    let block = (b.text.chars().count() as i32 * 7 + 25).min(wide - 4);
                    let x = (r.l + r.r - block) / 2;
                    icon(ic, x, (r.t + r.b) / 2 - 8, 16, c);
                    txt(&b.text, x + 22, r.t, r.r - 2, r.b, 12, 500, c);
                }
            }
            continue;
        }

        let stack = page == Page::Home && ((r.t >= 211 && r.t <= 323) || r.t == 509);
        let iy = if stack {
            r.t + if r.b - r.t < 60 { 5 } else { 13 }
        } else {
            (r.t + r.b) / 2 - 8
        };
        let ix = if stack || b.text.is_empty() {
            (r.l + r.r) / 2 - 8
        } else {
            r.l + 10
        };
        if let Some(ic) = b.icon {
            icon(ic, ix, iy, 16, fore);
        }
        let l = if (b.icon.is_some() && !stack) || b.text.is_empty() {
            r.l + 33
        } else {
            r.l + 8
        };
        if stack {
            let data = rect(
                r.l + 3,
                r.t + if r.b - r.t < 60 { 22 } else { 32 },
                r.r - 3,
                r.b - 3,
            );
            label_center(dc, &b.text, data, dp(12), 500, fore);
        } else if wide > 24 && !b.text.is_empty() {
            if b.icon.is_none() {
                label_center(dc, &b.text, rect(l, r.t, r.r - 7, r.b), dp(13), 600, fore);
            } else {
                txt(&b.text, l, r.t, r.r - 4, r.b, 13, 500, fore);
            }
        }
    }
}
