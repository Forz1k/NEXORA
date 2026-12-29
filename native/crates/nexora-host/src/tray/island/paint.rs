//! Double-buffered GDI render; no desktop capture, transparency or render loop.
//! WM_PRINTCLIENT paints only our own scene, also used by synthetic hosted QA.
use super::glass;
use super::scene::{self, Icon, Page, Target};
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
    if glass::solid(dc, r, diameter as f32 / 2., color) {
        return;
    }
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
    draw_label(dc, s, r, size, weight, color, 0)
}
fn label_center(dc: Raw, s: &str, r: Rect, size: i32, weight: i32, color: u32) {
    draw_label(dc, s, r, size, weight, color, 1)
}
fn label_right(dc: Raw, s: &str, r: Rect, size: i32, weight: i32, color: u32) {
    draw_label(dc, s, r, size, weight, color, 2)
}
fn make_font(size: i32, weight: i32) -> Raw {
    unsafe {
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
    }
}
fn draw_label(dc: Raw, s: &str, mut r: Rect, size: i32, weight: i32, color: u32, align: u32) {
    let font = make_font(size, weight);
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
            0x24 | 0x8000 | 0x800 | align,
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
        // A route must actually be painted in this exact owned client's scene;
        // never dispatch an Aurora button after a hidden/clipped/page change.
        let aurora_painted = ok
            && matches!(d.page.get(), Page::Home | Page::Aurora)
            && scene::buttons(d, d.logical(r.r)).iter().any(|b| {
                b.target == Target::Aurora && b.fits(d.logical(r.r), d.original_y(d.logical(r.b)))
            });
        d.aurora_presented.set(aurora_painted);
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
        Icon::Pc => &[
            &[(3, 4), (21, 4), (21, 17), (3, 17), (3, 4)],
            &[(12, 17), (12, 21)],
            &[(7, 21), (17, 21)],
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
        Icon::Widgets => &[
            &[(3, 3), (10, 3), (10, 10), (3, 10), (3, 3)],
            &[(14, 3), (21, 3), (21, 10), (14, 10), (14, 3)],
            &[(3, 14), (10, 14), (10, 21), (3, 21), (3, 14)],
            &[(14, 14), (21, 14), (21, 21), (14, 21), (14, 14)],
        ],
        Icon::Calendar => &[
            &[(3, 5), (21, 5), (21, 21), (3, 21), (3, 5)],
            &[(3, 10), (21, 10)],
            &[(7, 2), (7, 7)],
            &[(17, 2), (17, 7)],
        ],
        Icon::Note => &[
            &[(5, 3), (15, 3), (20, 8), (20, 21), (5, 21), (5, 3)],
            &[(15, 3), (15, 8), (20, 8)],
            &[(8, 12), (17, 12)],
            &[(8, 16), (15, 16)],
        ],
        Icon::Check => &[&[(4, 12), (9, 17), (20, 6)]],
        Icon::Network => &[
            &[(2, 8), (6, 5), (12, 3), (18, 5), (22, 8)],
            &[(5, 12), (12, 8), (19, 12)],
            &[(9, 16), (12, 14), (15, 16)],
            &[(12, 20), (13, 20)],
        ],
        Icon::Bluetooth => &[&[(6, 7), (18, 17), (12, 22), (12, 2), (18, 7), (6, 17)]],
        Icon::Shield => &[
            &[
                (12, 2),
                (20, 5),
                (20, 11),
                (18, 16),
                (15, 20),
                (12, 22),
                (9, 20),
                (6, 16),
                (4, 11),
                (4, 5),
                (12, 2),
            ],
            &[(8, 12), (11, 15), (16, 9)],
        ],
        Icon::Moon => &[&[
            (20, 14),
            (16, 15),
            (12, 13),
            (9, 9),
            (9, 6),
            (10, 3),
            (6, 5),
            (3, 9),
            (3, 13),
            (5, 18),
            (9, 21),
            (13, 21),
            (17, 19),
            (20, 14),
        ]],
        Icon::Photo => &[
            &[(3, 4), (21, 4), (21, 20), (3, 20), (3, 4)],
            &[(4, 18), (10, 11), (14, 15), (18, 10), (21, 13)],
            &[(7, 8), (8, 8)],
        ],
        Icon::Disk => &[
            &[
                (6, 4),
                (18, 4),
                (22, 16),
                (22, 20),
                (2, 20),
                (2, 16),
                (6, 4),
            ],
            &[(2, 16), (22, 16)],
            &[(17, 18), (19, 18)],
        ],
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
    let smooth: Vec<Vec<glass::PointF>> = segments
        .iter()
        .map(|path| {
            path.iter()
                .map(|&(px, py)| glass::PointF {
                    x: x as f32 + (px * size) as f32 / 24.,
                    y: y as f32 + (py * size) as f32 / 24.,
                })
                .collect()
        })
        .collect();
    if glass::lines(dc, &smooth, (size as f32 / 13.).max(1.2), color) {
        return;
    }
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
    let look = d.look.get();
    let theme = |v, system| {
        if hc {
            unsafe { GetSysColor(system) }
        } else {
            rgb(look.tint(v))
        }
    };
    let ground = theme(0x080712, 5);
    let panel = theme(0x100e21, 5);
    let card = theme(0x1c1935, 5);
    let tile = theme(0x231f40, 5);
    let edge = theme(0x5a5290, 8);
    let outer = theme(0xbf9cff, 8);
    let ink = theme(0xfcfbff, 8);
    let low = theme(0xcdc7e6, 8);
    let accent = theme(0xd6c6ff, 8);
    let active = theme(0x5d409c, 5);
    let box_ = |r: Rect, radius: i32, color, line| {
        let px = dp(1).max(1) as f32;
        if !hc && glass::panel(dc, r, dp(radius) as f32, color, line, px) {
            return;
        }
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
        theme(0x0c0a18, 5),
        theme(0xbf9cff, 8),
    );
    let time = d.clock();
    let f = d.focus.get();
    // The approved mark identifies the resting Island; a running session keeps its clock.
    if hc || f != Focus::Idle || !glass::mark(dc, dp(pill.l + 12), dp(d.fit_y(10)), dp(20)) {
        icon(Icon::Clock, pill.l + 13, 12, 16, theme(0xc7b7ff, 8));
    }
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
    txt(
        &header,
        pill.l + 38,
        0,
        pill.r - 24,
        40,
        13,
        if f == Focus::Idle { 400 } else { 550 },
        ink,
    );
    let open = h > scene::PANEL_Y + 3;
    let (cx, cy) = (pill.r - 19, if open { 22 } else { 18 });
    let bend = if open { -4 } else { 4 };
    let at = |x: i32, y: i32| glass::PointF {
        x: dp(x) as f32,
        y: dp(d.fit_y(y)) as f32,
    };
    let chevron = [vec![at(cx - 4, cy), at(cx, cy + bend), at(cx + 4, cy)]];
    if hc || !glass::lines(dc, &chevron, dp(2) as f32 * 0.8, low) {
        txt("›", pill.r - 20, 0, pill.r - 7, 40, 17, 500, low);
    }
    if h <= scene::PANEL_Y + 3 || w < 340 {
        return;
    }
    box_(rect(0, scene::PANEL_Y, w, h), 20, panel, outer);
    let page = d.page.get();
    if h < 98 {
        return;
    }
    if !matches!(page, Page::Timer | Page::Volume | Page::Power) {
        fill(dc, rect(18, 109, w - 18, 110), edge);
    }
    match page {
        Page::Aurora => {
            let mid = w / 2;
            // Static, bounded GDI art: nested circles approximate the V1
            // violet orb. No activity animation or connection indicator.
            if hc {
                box_(rect(mid - 36, 151, mid + 36, 223), 36, panel, ink);
                icon(Icon::Aurora, mid - 15, 171, 30, ink);
            } else {
                box_(
                    rect(mid - 36, 151, mid + 36, 223),
                    36,
                    rgb(0x392952),
                    rgb(0x756293),
                );
                // Interpolate a fixed palette in 30 small concentric regions;
                // shifted centers create the approved upper-left highlight.
                // All resources are released in this paint, no idle animation.
                let stops = [0x49366e_u32, 0x7754b3, 0xb099ef, 0xe9ddff];
                for i in 0..30_i32 {
                    let t = i * 3 * 256 / 29;
                    let k = (t / 256).min(2) as usize;
                    let part = (t - k as i32 * 256).min(256) as u32;
                    let c = [16, 8, 0].into_iter().fold(0, |acc, shift| {
                        let a = (stops[k] >> shift) & 255;
                        let b = (stops[k + 1] >> shift) & 255;
                        acc | (((a * (256 - part) + b * part) / 256) << shift)
                    });
                    let radius = 34 - i;
                    let cx = mid - i * 9 / 29;
                    let cy = 187 - i * 12 / 29;
                    rounded(
                        dc,
                        rect(cx - radius, cy - radius, cx + radius, cy + radius),
                        dp(radius * 2),
                        rgb(c),
                    );
                }
            }
            label_center(dc, "Аврора", rect(18, 229, w - 18, 255), dp(19), 650, ink);
            label_center(
                dc,
                "Локальный диалог через Studio",
                rect(18, 255, w - 18, 277),
                dp(if w < 550 { 12 } else { 14 }),
                400,
                low,
            );
            let active = d
                .studio_route
                .as_ref()
                .is_some_and(|route| route.strong_count() != 0);
            let status = if !active {
                "Локальный переход недоступен"
            } else {
                match d.aurora_result.get() {
                    super::RouteResult::Ready => "Текст и голос здесь не отправляются",
                    super::RouteResult::Queued => "Запрос открытия в очереди · проверь Studio",
                    super::RouteResult::StudioExists => "Studio уже открыта · Настройки",
                    super::RouteResult::Unavailable => "Локальный переход недоступен",
                    super::RouteResult::Wait => "Повтори чуть позже",
                }
            };
            let span = (w - 36).min(460);
            // A non-editable information strip rather than the prototype's
            // unsupported request input; no keyboard editing or fake send.
            box_(
                rect(mid - span / 2, 288, mid + span / 2, 324),
                8,
                card,
                edge,
            );
            label_center(
                dc,
                status,
                rect(mid - span / 2 + 8, 289, mid + span / 2 - 8, 323),
                dp(if w < 550 { 11 } else { 13 }),
                400,
                low,
            );
        }
        Page::Tools => {
            let active = d
                .notes_fence
                .borrow()
                .as_ref()
                .is_some_and(super::NotesFence::alive);
            let timer = match f {
                Focus::Idle => "Таймер не запущен".into(),
                Focus::Paused(_) => "Таймер на паузе".into(),
                Focus::Done => "Время вышло".into(),
                Focus::Running(_) => {
                    let secs = f.remaining(Instant::now()).unwrap_or_default();
                    format!("Осталось {:02}:{:02}", secs / 60, secs % 60)
                }
            };
            txt(&timer, 18, 199, w - 18, 222, 12, 500, low);
            let status = match d.notes_result.get() {
                super::RouteResult::Queued => "Запрос заметок в очереди · проверь Studio",
                super::RouteResult::Wait => "Повтори чуть позже",
                super::RouteResult::Unavailable | super::RouteResult::StudioExists => {
                    "Заметки недоступны · выбери вкладку снова"
                }
                super::RouteResult::Ready if active && w < 550 => {
                    "Заметки: открыть редактор отдельно"
                }
                super::RouteResult::Ready if active => {
                    "Заметки: только вход в Studio. Редактор и показ текста — отдельно."
                }
                super::RouteResult::Ready => "Заметки: открой Studio через трей NEXORA",
            };
            txt(
                status,
                18,
                223,
                w - 18,
                246,
                if w < 550 { 11 } else { 12 },
                400,
                low,
            );
        }
        Page::Widgets => {
            let small = scene::narrow(w);
            txt(
                "Библиотека · без применения",
                18,
                110,
                w - 18,
                129,
                13,
                500,
                low,
            );
            let clock = format!("{:02}:{:02}", time[4], time[5]);
            let date = format!("{:02}.{:02}", time[3], time[1]);
            // Catalog labels are available feature types, not active desktop widgets.
            // Only already displayed local date/time is dynamic; never read private
            // note/photo/task data or sample system metrics on this page.
            let entries = scene::widget_catalog(&clock, &date);
            for (r, (glyph, value, title)) in scene::widget_cards(w).into_iter().zip(entries) {
                box_(rect(r.l, r.t, r.r, r.b), 10, tile, edge);
                let preview = scene::widget_preview_bounds(r, small);
                box_(
                    rect(preview.l, preview.t, preview.r, preview.b),
                    6,
                    theme(0x151129, 5),
                    ground,
                );
                // Center the icon/value group in the actual preview band. The
                // informational cards may compress on a short work area; size
                // the group to that mapped band before drawing. Never clip a
                // fixed-size icon over the caption, or draw an invisible action.
                if let Some(group) =
                    scene::widget_preview(d.fit_y(preview.t), d.fit_y(preview.b), small)
                {
                    if group.icon_size > 0 {
                        stroke_icon(
                            dc,
                            glyph,
                            dp((r.l + r.r - group.icon_size) / 2),
                            dp(group.icon_top),
                            dp(group.icon_size),
                            accent,
                        );
                    }
                    label_center(
                        dc,
                        value,
                        Rect {
                            l: dp(preview.l + 2),
                            t: dp(group.value_top),
                            r: dp(preview.r - 2),
                            b: dp(group.value_bottom),
                        },
                        dp(group.value_size),
                        600,
                        ink,
                    );
                }
                let label_height = d.fit_y(r.b - 1) - d.fit_y(preview.b);
                txt(
                    scene::widget_caption(title, small),
                    preview.l + 2,
                    preview.b,
                    preview.r - 2,
                    r.b - 1,
                    i32::min(if small { 10 } else { 12 }, (label_height - 1).max(1)),
                    400,
                    low,
                );
            }
            let route = d.studio_route.is_some();
            let status = scene::widget_status(route, d.widgets_result.get(), small);
            // V1 aligns the only genuine editor button at the left. Keep
            // local status separate from both that hit target and all cards.
            let left = if route {
                scene::WIDGET_EDITOR.r + 12
            } else {
                18
            };
            txt(
                status,
                left,
                516,
                w - 18,
                534,
                if small { 11 } else { 12 },
                500,
                low,
            );
            txt(
                scene::widget_footer_caption(small),
                left,
                534,
                w - 18,
                552,
                if small { 11 } else { 12 },
                400,
                low,
            );
        }
        Page::Pc => {
            let view = d.pc_view.borrow();
            let reading = if let super::pc::View::Ready(r) = &*view {
                Some(r)
            } else {
                None
            };
            let n = reading.map(|r| r.numbers).unwrap_or_default();
            let cpu = n
                .cpu
                .map(|v| format!("{:.1}%", v as f64 / 100.))
                .unwrap_or_else(|| "Недоступно".into());
            let gib =
                |bytes: u64| format!("{:.1}", bytes as f64 / 1_073_741_824.).replace('.', ",");
            let ram = n
                .memory
                .map(|m| {
                    format!(
                        "{} / {} ГиБ",
                        gib(m.physical_total_bytes - m.physical_available_bytes),
                        gib(m.physical_total_bytes)
                    )
                })
                .unwrap_or_else(|| "Недоступно".into());
            let used = n.memory.map(|m| {
                (((m.physical_total_bytes - m.physical_available_bytes) as u128 * 10_000)
                    / m.physical_total_bytes as u128) as u32
            });
            let cards = scene::pc_cards(w);
            let values = [
                ("CPU · группа Windows", cpu, n.cpu, 0x82aaff),
                ("GPU · загрузка", "Недоступно".into(), None, 0x65dfd2),
                ("RAM", ram, used, 0x9d87ff),
                ("VRAM", "Недоступно".into(), None, 0xffd287),
            ];
            for (r, (title, value, fraction, color)) in cards.into_iter().zip(values) {
                box_(rect(r.l, r.t, r.r, r.b), 8, tile, edge);
                txt(title, r.l + 10, r.t + 7, r.r - 10, r.t + 25, 11, 400, low);
                txt(
                    &value,
                    r.l + 10,
                    r.t + 26,
                    r.r - 9,
                    r.t + 51,
                    if scene::narrow(w) { 14 } else { 19 },
                    650,
                    ink,
                );
                if let Some(bp) = fraction.filter(|v| *v <= 10_000) {
                    let l = r.l + 10;
                    let right = r.r - 10;
                    let y = r.b - 15;
                    rounded(dc, rect(l, y, right, y + 5), dp(6), edge);
                    let pos = l + ((right - l) as i64 * bp as i64 / 10_000) as i32;
                    if pos > l {
                        rounded(dc, rect(l, y, pos, y + 5), dp(6), theme(color, 8));
                    }
                } else {
                    txt(
                        "Нет измерения",
                        r.l + 10,
                        r.b - 25,
                        r.r - 9,
                        r.b - 7,
                        10,
                        400,
                        low,
                    );
                }
            }
            let narrow = scene::narrow(w);
            let sy = scene::pc_system_top(w);
            let gy = scene::pc_groups_top(w);
            let mid = w / 2;
            box_(rect(16, sy, w - 16, gy - 8), 12, card, edge);
            txt("Система", 28, sy + 6, w - 28, sy + 30, 15, 600, ink);
            let logical = n
                .logical
                .map(|v| v.to_string())
                .unwrap_or_else(|| "Недоступно".into());
            let uptime = n
                .uptime_ms
                .map(|v| format!("{} ч {} мин", v / 3_600_000, (v / 60_000) % 60))
                .unwrap_or_else(|| "Недоступно".into());
            txt(
                if narrow {
                    "CPU · группа"
                } else {
                    "Логические CPU (группа)"
                },
                28,
                sy + 29,
                mid - 8,
                sy + 47,
                12,
                400,
                low,
            );
            txt(&logical, 28, sy + 48, mid - 8, sy + 68, 15, 600, ink);
            txt(
                if narrow {
                    "Время работы"
                } else {
                    "Время работы Windows"
                },
                mid + 8,
                sy + 29,
                w - 28,
                sy + 47,
                12,
                400,
                low,
            );
            txt(&uptime, mid + 8, sy + 48, w - 28, sy + 68, 15, 600, ink);
            txt(
                "Диск · нет достоверного источника",
                28,
                sy + 73,
                w - 28,
                sy + 91,
                11,
                400,
                low,
            );
            box_(rect(16, gy, mid - 4, 491), 12, card, edge);
            box_(rect(mid + 4, gy, w - 16, 491), 12, card, edge);
            txt("Питание", 28, gy + 4, mid - 12, gy + 25, 15, 600, ink);
            let power = reading
                .map(|r| r.power.summary.as_str())
                .unwrap_or("Нет снимка");
            txt(
                power,
                28,
                gy + 26,
                mid - 12,
                gy + if narrow { 46 } else { 54 },
                12,
                400,
                low,
            );
            txt("Звук", mid + 16, gy + 4, w - 28, gy + 25, 15, 600, ink);
            txt(
                "По запросу",
                mid + 16,
                gy + 26,
                w - 28,
                gy + if narrow { 46 } else { 54 },
                12,
                400,
                low,
            );
            let status = match &*view {
                super::pc::View::Idle => "Снимок по запросу",
                super::pc::View::Reading => "Чтение · окно CPU около 1 с",
                super::pc::View::Busy => {
                    if narrow {
                        "Чтение занято"
                    } else {
                        "Предыдущее чтение ещё выполняется"
                    }
                }
                super::pc::View::Unavailable => "Снимок недоступен",
                super::pc::View::Ready(_) => {
                    if narrow {
                        "Разовый снимок"
                    } else {
                        "Снимок · обнови для новых данных"
                    }
                }
            };
            txt(
                status,
                18,
                497,
                if matches!(*view, super::pc::View::Reading) {
                    w - 18
                } else {
                    w - 152
                },
                532,
                12,
                500,
                low,
            );
        }
        Page::Home => {
            let [clock, cpu, ram, strip] = scene::home_cards(w);
            let small = scene::narrow(w);
            let radius = 14;
            for r in [clock, cpu, ram, strip] {
                box_(rect(r.l, r.t, r.r, r.b), radius, card, edge);
            }
            if let Some(now) = d.home_weather() {
                // Reference 03: sky, temperature and city. The clock stays on the pill above.
                let cloudy = now.code > 1;
                let pale = theme(0xd9d3f2, 8);
                let warm = theme(0xffd08a, 8);
                let size = if small { 30 } else { 60 };
                let x = clock.l + if small { 6 } else { 24 };
                let y = clock.t + if small { 28 } else { 24 };
                if cloudy {
                    let part = |l: i32, t: i32, r: i32, b: i32, round: i32| {
                        let at = |v: i32| v * size / 60;
                        let area = rect(x + at(l), y + at(t), x + at(r), y + at(b));
                        if !glass::solid(dc, area, dp(at(round)) as f32, pale) {
                            rounded(dc, area, dp(at(round) * 2), pale);
                        }
                    };
                    part(2, 24, 58, 48, 12);
                    part(14, 8, 44, 38, 15);
                    part(4, 20, 28, 44, 12);
                } else if now.day {
                    let area = rect(
                        x + size / 5,
                        y + size / 10,
                        x + size * 9 / 10,
                        y + size * 8 / 10,
                    );
                    if !glass::solid(dc, area, dp(size * 7 / 20) as f32, warm) {
                        rounded(dc, area, dp(size), warm);
                    }
                } else {
                    icon(Icon::Moon, x + size / 8, y, size * 4 / 5, pale);
                }
                let left = x + size + if small { 2 } else { 14 };
                txt(
                    &now.temperature(),
                    left,
                    clock.t + 12,
                    clock.r - 4,
                    clock.t + 84,
                    if small { 20 } else { 46 },
                    400,
                    ink,
                );
                let edge_ = clock.l + if small { 8 } else { 26 };
                txt(
                    &now.city,
                    edge_,
                    clock.t + 84,
                    clock.r - 8,
                    clock.t + 108,
                    if small { 12 } else { 16 },
                    600,
                    ink,
                );
                txt(
                    &now.detail(),
                    edge_,
                    clock.t + 108,
                    clock.r - 8,
                    clock.t + 130,
                    if small { 10 } else { 13 },
                    500,
                    low,
                );
            } else {
                label_center(
                    dc,
                    &format!("{:02}:{:02}", time[4], time[5]),
                    rect(clock.l + 4, clock.t + 18, clock.r - 4, clock.t + 82),
                    dp(if small { 28 } else { 50 }),
                    400,
                    ink,
                );
                label_center(
                    dc,
                    &super::long_date(time, small),
                    rect(clock.l + 6, clock.t + 88, clock.r - 6, clock.t + 112),
                    dp(if small { 11 } else { 14 }),
                    500,
                    low,
                );
            }
            let load = d.home_load();
            let meter = |r: Rect, name: &str, value: &str, part: Option<u32>, color: u32| {
                let pad = if small { 10 } else { 18 };
                txt(name, r.l + pad, r.t + 14, r.r - pad, r.t + 42, 14, 600, ink);
                label_right(
                    dc,
                    value,
                    rect(r.l + pad + 32, r.t + 14, r.r - pad, r.t + 42),
                    dp(if small { 11 } else { 15 }),
                    600,
                    ink,
                );
                let (l, right, y) = (r.l + pad, r.r - pad, r.t + 57);
                rounded(dc, rect(l, y, right, y + 10), dp(10), edge);
                if let Some(part) = part.filter(|v| *v <= 1000) {
                    let end = l + ((right - l) * part as i32 / 1000).max(10);
                    rounded(dc, rect(l, y, end, y + 10), dp(10), theme(color, 13));
                }
            };
            let percent = load
                .cpu
                .map_or_else(|| "—".to_owned(), |v| format!("{}%", (v + 5) / 10));
            meter(cpu, "CPU", &percent, load.cpu, 0x4be08d);
            let gib = |v: u64| format!("{:.1}", v as f64 / 1_073_741_824.).replace('.', ",");
            let memory = load.memory.map_or_else(
                || "—".to_owned(),
                |(used, total)| format!("{} / {} ГБ", gib(used), gib(total)),
            );
            let used = load
                .memory
                .map(|(used, total)| (used as u128 * 1000 / total.max(1) as u128) as u32);
            meter(ram, "RAM", &memory, used, 0xa67bff);
            #[cfg(feature = "gsmtc-media")]
            let (glyph, line) = {
                let v = d.media_view.borrow();
                let text = if !d.media_enabled.get() {
                    "Медиа не подключены".to_owned()
                } else if !v.title.is_empty() {
                    if v.artist.is_empty() {
                        v.title.clone()
                    } else {
                        format!("{} — {}", v.title, v.artist)
                    }
                } else if !v.state.is_empty() {
                    v.state.to_owned()
                } else {
                    "Нет активной сессии".to_owned()
                };
                (Icon::Music, text)
            };
            #[cfg(not(feature = "gsmtc-media"))]
            let (glyph, line) = (
                Icon::Clock,
                if f == Focus::Idle {
                    "Таймер не запущен".to_owned()
                } else {
                    header.clone()
                },
            );
            icon(glyph, strip.l + 16, strip.t + 14, 18, accent);
            let power = d.power.borrow();
            let cut = if small {
                strip.r - 10
            } else {
                strip.l + (strip.r - strip.l) * 56 / 100
            };
            txt(&line, strip.l + 44, strip.t, cut, strip.b, 13, 600, ink);
            if !small {
                icon(Icon::Power, cut + 12, strip.t + 14, 18, accent);
                txt(
                    &power.summary,
                    cut + 38,
                    strip.t,
                    strip.r - 12,
                    strip.b,
                    13,
                    500,
                    low,
                );
            }
        }
        Page::Volume => {
            icon(Icon::Sound, 18, 68, 24, ink);
            txt("Громкость", w - 145, 61, w - 18, 96, 19, 600, ink);
            let read = d.volume_read.get();
            txt("Выход", 18, 107, w - 212, 128, 14, 600, ink);
            txt(
                if w < 430 {
                    "По умолчанию"
                } else {
                    "Устройство по умолчанию"
                },
                18,
                130,
                w - 212,
                150,
                12,
                400,
                low,
            );
            txt("Снимок", 18, 150, w - 212, 166, 10, 400, low);
            if let Some(state) = read {
                let start = w - 200;
                let len = 129;
                let right = start + len;
                rounded(dc, rect(start, 132, right, 138), dp(6), edge);
                let x = start + (state.display_percent() as i32 * len) / 100;
                if x > start {
                    rounded(dc, rect(start, 132, x, 138), dp(6), accent)
                }
                rounded(dc, rect(x - 5, 129, x + 6, 141), dp(12), accent);
                txt(
                    &state.label().replace("Громкость Windows: ", ""),
                    start,
                    147,
                    w - 18,
                    169,
                    12,
                    500,
                    ink,
                );
            } else {
                txt("Недоступно", w - 170, 124, w - 18, 167, 14, 500, low);
            }
            fill(dc, rect(18, 174, w - 18, 175), edge);
        }
        Page::Timer => {
            icon(Icon::Clock, 16, 78, 28, ink);
            let sec = f
                .remaining(Instant::now())
                .unwrap_or(if matches!(f, Focus::Idle) { 300 } else { 0 });
            let cap = match f {
                Focus::Idle => "ТАЙМЕР",
                Focus::Running(_) if w < 374 => "ИДЁТ",
                Focus::Paused(_) if w < 374 => "ПАУЗА",
                Focus::Done if w < 374 => "ГОТОВО",
                Focus::Running(_) => "ДО КОНЦА",
                Focus::Paused(_) => "НА ПАУЗЕ",
                Focus::Done => "ЗАВЕРШЁН",
            };
            let end = scene::timer_cut(w) - 3;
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
            icon(Icon::Power, 18, 68, 24, ink);
            txt("Питание", w - 145, 61, w - 18, 96, 19, 600, ink);
            let power = d.power.borrow();
            txt("Источник питания", 18, 103, w - 18, 124, 14, 600, ink);
            txt(power.source, 18, 125, w - 18, 149, 14, 400, low);
            fill(dc, rect(18, 154, w - 18, 155), edge);
            txt("Батарея", 18, 159, w - 128, 181, 14, 600, ink);
            txt(power.battery, 18, 180, w - 128, 202, 12, 400, low);
            let charge = power.percent.map(|p| format!("{p}%")).unwrap_or("—".into());
            txt(&charge, w - 106, 162, w - 18, 197, 18, 600, ink);
        }
        #[cfg(feature = "gsmtc-media")]
        Page::Music => {
            let v = d.media_view.borrow();
            let cover = scene::cover_size(w);
            let start = 17 + cover + 16;
            let music_icon = if cover >= 155 { 58 } else { 38 };
            box_(
                rect(17, 119, 17 + cover, 119 + cover),
                10,
                theme(0x4a3a72, 5),
                outer,
            );
            icon(
                Icon::Music,
                17 + (cover - music_icon) / 2,
                119 + (cover - music_icon) / 2,
                music_icon,
                ink,
            );
            txt(
                if d.media_enabled.get() {
                    v.state
                } else {
                    "МЕДИА WINDOWS"
                },
                start,
                119,
                w - 20,
                144,
                12,
                500,
                low,
            );
            let title = if !d.media_enabled.get() {
                "Медиа не подключены"
            } else if !v.title.is_empty() {
                &v.title
            } else {
                "Нет доступного трека"
            };
            txt(
                title,
                start,
                143,
                w - 20,
                181,
                if scene::narrow(w) { 18 } else { 24 },
                650,
                ink,
            );
            txt(&v.artist, start, 182, w - 20, 209, 14, 400, low);
            if d.media_enabled.get() {
                let top = scene::media_bottom(w);
                box_(rect(16, top, w - 16, 337), 12, card, edge);
                txt(
                    if v.source.is_empty() {
                        "Источник Windows"
                    } else {
                        &v.source
                    },
                    28,
                    top + 2,
                    w - 195,
                    top + 26,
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
                txt(detail, 28, top + 26, w - 190, top + 49, 12, 400, low);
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
            theme(0x7a52d4, 13)
        } else if b.primary {
            active
        } else if tab {
            panel
        } else {
            tile
        };
        let fore = if strong {
            theme(0xffffff, 14)
        } else if b.primary {
            accent
        } else {
            ink
        };
        if !tab || b.primary {
            box_(
                rect(r.l, r.t, r.r, r.b),
                if tab {
                    10
                } else if page == Page::Home && r.t == scene::HOME_TILES_Y {
                    15
                } else {
                    10
                },
                face,
                if tab && b.primary {
                    theme(0x8a72c8, 8)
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
                if w < 700 {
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

        let quick = page == Page::Home && r.t == scene::HOME_TILES_Y;
        let stack = quick || (page == Page::Tools && r.t == 118);
        let text_top = if quick && b.text.is_empty() {
            r.b
        } else {
            r.t + if r.b - r.t < 60 { 25 } else { 38 }
        };
        let fore = match b.icon {
            Some(Icon::Network | Icon::Bluetooth) if quick => theme(0x62b0ff, 8),
            Some(Icon::Moon) if quick => theme(0xc99bff, 8),
            _ => fore,
        };
        if let Some(ic) = b.icon {
            if stack {
                // The logical content can compress vertically on shorter work areas.
                // Reserve the actual painted caption band before sizing the graphic.
                let top = d.fit_y(r.t);
                let bottom = d.fit_y(text_top);
                let desired = if r.b - r.t < 60 { 20 } else { 24 };
                let sz = desired.min((bottom - top - 2).max(1));
                stroke_icon(
                    dc,
                    ic,
                    dp((r.l + r.r - sz) / 2),
                    dp((top + bottom - sz) / 2),
                    dp(sz),
                    fore,
                );
            } else {
                let x = if b.text.is_empty() {
                    (r.l + r.r) / 2 - 8
                } else {
                    r.l + 10
                };
                icon(ic, x, (r.t + r.b) / 2 - 8, 16, fore);
            }
        }
        let l = if (b.icon.is_some() && !stack) || b.text.is_empty() {
            r.l + 33
        } else {
            r.l + 8
        };
        if stack {
            let data = rect(r.l + 3, text_top, r.r - 3, r.b - 3);
            label_center(
                dc,
                &b.text,
                data,
                dp(12),
                500,
                if quick { low } else { fore },
            );
        } else if wide > 24 && !b.text.is_empty() {
            if b.icon.is_none() {
                label_center(dc, &b.text, rect(l, r.t, r.r - 7, r.b), dp(13), 600, fore);
            } else {
                txt(&b.text, l, r.t, r.r - 4, r.b, 13, 500, fore);
            }
        }
    }
}

#[cfg(all(test, feature = "gsmtc-media"))]
pub(super) fn assert_widget_text_fit(d: &Data, w: i32) {
    let small = scene::narrow(w);
    let entries = scene::widget_catalog("03:12", "27.12");
    for (r, (_, value, title)) in scene::widget_cards(w).into_iter().zip(entries) {
        let preview = scene::widget_preview_bounds(r, small);
        let top = d.fit_y(preview.t);
        let bottom = d.fit_y(preview.b);
        let group = scene::widget_preview(top, bottom, small).expect("catalog preview fits");
        assert!(
            group.icon_size >= 8
                && group.icon_top >= top
                && group.icon_top + group.icon_size <= group.value_top
                && group.value_size >= 11
                && group.value_top < group.value_bottom
                && group.value_bottom <= bottom
        );
        let label_height = d.fit_y(r.b - 1) - bottom;
        let label_size = i32::min(if small { 10 } else { 12 }, (label_height - 1).max(1));
        assert!(label_size >= 10);
        assert!(
            text_fits_in_band(
                d,
                value,
                group.value_size,
                600,
                preview.l + 2,
                preview.r - 2,
                Some(group.value_bottom - group.value_top)
            ),
            "catalog value width {} text {}",
            w,
            value
        );
        let caption = scene::widget_caption(title, small);
        assert!(
            text_fits_in_band(
                d,
                caption,
                label_size,
                400,
                preview.l + 2,
                preview.r - 2,
                Some(label_height)
            ),
            "catalog caption width {} text {}",
            w,
            caption
        );
    }
    let left = scene::WIDGET_EDITOR.r + 12;
    for state in [
        super::RouteResult::Ready,
        super::RouteResult::Queued,
        super::RouteResult::StudioExists,
        super::RouteResult::Unavailable,
        super::RouteResult::Wait,
    ] {
        let status = scene::widget_status(true, state, small);
        assert!(
            text_fits_in(d, status, if small { 11 } else { 12 }, 500, left, w - 18),
            "catalog route status width {} text {}",
            w,
            status
        );
    }
    assert!(text_fits_in(
        d,
        scene::widget_status(false, super::RouteResult::Ready, small),
        if small { 11 } else { 12 },
        500,
        18,
        w - 18
    ));
    assert!(text_fits_in(
        d,
        scene::widget_footer_caption(small),
        if small { 11 } else { 12 },
        400,
        left,
        w - 18
    ));
}
#[cfg(all(test, feature = "gsmtc-media"))]
pub(super) fn button_text_fits(d: &Data, b: &super::scene::Button) -> bool {
    text_fits_in(d, &b.text, 13, 600, b.area.l + 8, b.area.r - 7)
}
#[cfg(all(test, feature = "gsmtc-media"))]
pub(super) fn tab_text_fits(d: &Data, b: &super::scene::Button, w: i32) -> bool {
    let r = b.area;
    if w < 700 {
        text_fits_in(d, &b.text, 10, 500, r.l + 1, r.r - 1)
    } else {
        let block = (b.text.chars().count() as i32 * 7 + 25).min(r.r - r.l - 4);
        let l = (r.l + r.r - block) / 2 + 22;
        text_fits_in(d, &b.text, 12, 500, l, r.r - 2)
    }
}
#[cfg(all(test, feature = "gsmtc-media"))]
fn text_fits_in(d: &Data, text: &str, points: i32, weight: i32, l: i32, r: i32) -> bool {
    text_fits_in_band(d, text, points, weight, l, r, None)
}
#[cfg(all(test, feature = "gsmtc-media"))]
fn text_fits_in_band(
    d: &Data,
    text: &str,
    points: i32,
    weight: i32,
    l: i32,
    r: i32,
    band: Option<i32>,
) -> bool {
    #[repr(C)]
    struct Extent {
        x: i32,
        y: i32,
    }
    #[link(name = "gdi32")]
    unsafe extern "system" {
        fn GetTextExtentPoint32W(dc: Raw, text: *const u16, n: i32, size: *mut Extent) -> i32;
    }
    let dc = unsafe { CreateCompatibleDC(null_mut()) };
    if dc.is_null() {
        return false;
    }
    let font = make_font(d.dip(points), weight);
    if font.is_null() {
        unsafe { DeleteDC(dc) };
        return false;
    }
    let old = unsafe { SelectObject(dc, font) };
    let mut size = Extent { x: 0, y: 0 };
    let words = wide(text);
    let ok = !old.is_null()
        && old as isize != -1
        && unsafe {
            GetTextExtentPoint32W(dc, words.as_ptr(), (words.len() - 1) as i32, &mut size)
        } != 0
        && size.x <= d.dip(r) - d.dip(l)
        && band.is_none_or(|height| size.y <= d.dip(height));
    if !old.is_null() && old as isize != -1 {
        unsafe { SelectObject(dc, old) };
    }
    unsafe {
        DeleteObject(font);
        DeleteDC(dc)
    };
    ok
}
