//! Read-only design gallery. Every value here is explicitly synthetic. The live wire never invokes this entry point.
use super::super::{behavior::Behavior, typography};
use super::{
    Icon, Raw, Rect, fill, glass, label, label_center, label_right, rgb, scene, stroke_icon,
};
use std::io::{self, Write};
use std::ptr::{null, null_mut};

pub(in crate::tray) const COUNT: u8 = 17;
fn geom(id: u8) -> (i32, i32, f32) {
    let u = if (9..COUNT).contains(&id) {
        (id - 8) as f32 / 9.
    } else if id == 2 {
        1.
    } else {
        0.
    };
    let p = u * u * (3. - 2. * u);
    let (w, h) = match id {
        1 | 3 => (388, 64),
        2 => (556, 306),
        6 => (520, 236),
        9..=16 => (388 + (168. * p) as i32, 64 + (242. * p) as i32),
        _ => (460, 144),
    };
    (w, h, p)
}
const BG: u32 = 0x100f19;
const INK: u32 = 0xf6f3ff;
const SECOND: u32 = 0xc6bfd5;
const DIM: u32 = 0xa7a0bb;
fn text(dc: Raw, s: &str, r: Rect, size: i32, weight: i32, c: u32) {
    label(dc, s, r, size, weight, rgb(c));
}
fn chip(dc: Raw, r: Rect, s: &str, c: u32) {
    glass::wash(dc, r, 8., rgb(0x383242), rgb(0x27232f));
    label_center(dc, s, r, 11, 600, rgb(c));
}
fn mark(dc: Raw, x: i32, y: i32, s: i32, accent: u32) {
    let w = s as f32;
    let p = |a: f32, b: f32| glass::PointF {
        x: x as f32 + w * a,
        y: y as f32 + w * b,
    };
    glass::wash(
        dc,
        scene::rect(x, y, x + s, y + s),
        w * 0.30,
        rgb(0x463c5b),
        rgb(0x272435),
    );
    // Fictional Orbita gallery tile: never presented as an installed game's extracted icon.
    let paths = vec![
        vec![
            p(0.20, 0.64),
            p(0.26, 0.48),
            p(0.44, 0.32),
            p(0.64, 0.24),
            p(0.77, 0.28),
            p(0.80, 0.40),
            p(0.68, 0.59),
            p(0.47, 0.73),
            p(0.30, 0.76),
            p(0.20, 0.64),
        ],
        vec![
            p(0.42, 0.55),
            p(0.53, 0.42),
            p(0.61, 0.52),
            p(0.50, 0.63),
            p(0.42, 0.55),
        ],
    ];
    glass::lines(dc, &paths, 1.7, rgb(accent));
}
fn stat(dc: Raw, x: i32, y: i32, label_: &str, value: &str, unit: &str) {
    text(dc, label_, scene::rect(x, y, x + 109, y + 17), 12, 500, DIM);
    text(
        dc,
        value,
        scene::rect(x, y + 15, x + 63, y + 47),
        23,
        650,
        INK,
    );
    text(
        dc,
        unit,
        scene::rect(x + 61, y + 23, x + 114, y + 44),
        11,
        500,
        SECOND,
    );
}
fn graph(dc: Raw, r: Rect, network: bool) {
    let base = r.b - 8;
    for j in 0..3 {
        let y = r.t + 6 + j * (r.b - r.t - 14) / 2;
        fill(dc, scene::rect(r.l, y, r.r, y + 1), rgb(0x312c3f));
    }
    let mut pts = Vec::with_capacity(60);
    for i in 0..60 {
        let y = if network {
            (i % 8) as f32 * 0.6 + if i == 36 || i == 37 { 23. } else { 0. }
        } else {
            ((i as f32 * 0.29).sin() + 1.) * 3.
                + ((i % 7) as f32 * 0.56)
                + if (24..28).contains(&i) {
                    (i - 23) as f32 * 4.
                } else {
                    0.
                }
        };
        pts.push(glass::PointF {
            x: (r.l + (r.r - r.l - 1) * i / 59) as f32,
            y: base as f32 - y - 4.,
        });
    }
    let mut area = pts.clone();
    area.push(glass::PointF {
        x: (r.r - 1) as f32,
        y: base as f32,
    });
    area.push(glass::PointF {
        x: r.l as f32,
        y: base as f32,
    });
    glass::polygon(dc, &area, rgb(if network { 0x233145 } else { 0x322941 }));
    glass::lines(
        dc,
        &[pts],
        1.9,
        rgb(if network { 0x84baf1 } else { 0xb49af9 }),
    );
}
fn draw(dc: Raw, id: u8) -> bool {
    if id >= COUNT || dc.is_null() {
        return false;
    }
    let (w, h, p) = geom(id);
    let r = scene::rect;
    let accent = match id {
        4 => 0xf2ba78,
        5 => 0x85e2bb,
        8 => 0x83baf1,
        _ => 0xb89af3,
    };
    fill(dc, r(0, 0, w, h), rgb(BG));
    let body = r(7, 6, w - 7, h - 6);
    let radius = if h < 88 { 25. } else { 24. };
    if !glass::panel(dc, body, radius, rgb(0x191824), rgb(0x41404e), 1.) {
        return false;
    }
    glass::ambient(dc, r(14, 8, w * 2 / 3, (h - 10).min(76)), rgb(accent), 40);
    glass::reflection(dc, body, 1., 0.28 + p * 0.28, rgb(0xb9a7ce));
    let behavior = Behavior {
        border: 6,
        brightness: 65,
        glow: 45,
        thickness: 1,
        ..Behavior::default()
    };
    glass::contour(dc, body, radius, 1., behavior, 0.17 + p * 0.38, p, 19, None);
    if id == 1 || id == 3 || (id >= 9 && h < 104) {
        mark(dc, 23, (h - 32) / 2, 32, accent);
        let mid = h / 2;
        text(
            dc,
            if id == 3 { "Alt + Tab" } else { "Орбита" },
            r(65, mid - 17, 132, mid + 1),
            14,
            650,
            INK,
        );
        text(dc, "ДЕМО", r(65, mid + 1, 125, mid + 18), 10, 650, 0xc0aee1);
        if id == 3 {
            text(
                dc,
                "Игра в фоне",
                r(145, mid - 18, w - 20, mid + 2),
                15,
                600,
                SECOND,
            );
            text(
                dc,
                "Сессия продолжается",
                r(145, mid, w - 20, mid + 19),
                11,
                500,
                DIM,
            );
        } else {
            // Fixed independent numeric lanes even during morph; no fabricated live RTT.
            for (i, (value, unit)) in [
                ("184", "Present FPS"),
                ("32", "Пинг · мс"),
                ("64", "GPU · °C"),
            ]
            .into_iter()
            .enumerate()
            {
                let col = (w - 164) / 3;
                let x = 145 + i as i32 * col;
                label_center(
                    dc,
                    value,
                    r(x, mid - 19, x + col - 1, mid + 4),
                    18,
                    650,
                    rgb(INK),
                );
                label_center(
                    dc,
                    unit,
                    r(x, mid + 3, x + col - 1, mid + 18),
                    10,
                    500,
                    rgb(SECOND),
                );
                if i > 0 {
                    fill(dc, r(x, mid - 1, x + 1, mid + 2), rgb(DIM));
                }
            }
        }
        return true;
    }
    mark(dc, 25, 22, 38, accent);
    text(
        dc,
        "ДЕМО  /  ИГРОВОЙ ОСТРОВ",
        r(76, 19, w - 112, 36),
        10,
        650,
        accent,
    );
    text(dc, "Орбита: Арена", r(75, 35, w - 111, 62), 20, 650, INK);
    chip(
        dc,
        r(w - 106, 26, w - 24, 51),
        if id == 6 {
            "ИТОГ"
        } else if id == 0 {
            "СТАРТ"
        } else {
            "СЕССИЯ"
        },
        accent,
    );
    if id == 2 || id >= 9 {
        if h < 148 {
            return true;
        }
        for (i, (a, b, c)) in [
            ("Present FPS", "184", "FPS"),
            ("1% Low", "121", "FPS"),
            ("Задержка игры", "32", "мс"),
            ("Темп. GPU", "64", "°C"),
        ]
        .iter()
        .enumerate()
        {
            let col = (w - 55) / 4;
            let x = 26 + col * i as i32;
            stat(dc, x, 74, a, b, c);
        }
        if h < 200 {
            return true;
        }
        fill(dc, r(25, 129, w - 25, 130), rgb(0x383340));
        text(dc, "Время кадра", r(26, 140, 220, 161), 14, 600, INK);
        label_right(
            dc,
            "последние 60 с",
            r(w - 175, 141, w - 26, 159),
            11,
            400,
            rgb(DIM),
        );
        if h >= 235 {
            graph(dc, r(27, 166, w - 27, (h - 55).min(242)), false);
        }
        if h >= 275 {
            text(
                dc,
                "5,4 мс  ·  среднее по кадрам",
                r(26, h - 50, 280, h - 25),
                12,
                500,
                SECOND,
            );
            label_right(
                dc,
                "GPU  83%     RAM  10,2 ГБ",
                r(w - 240, h - 50, w - 25, h - 25),
                12,
                500,
                rgb(SECOND),
            );
        }
    } else if id == 6 {
        text(dc, "Сессия завершена", r(26, 76, w - 26, 109), 23, 650, INK);
        for (i, (a, b, c)) in [
            ("Длительность", "42:18", ""),
            ("Средний FPS", "176", "FPS"),
            ("1% Low", "121", "FPS"),
            ("Пик GPU", "69", "°C"),
        ]
        .iter()
        .enumerate()
        {
            stat(dc, 26 + ((w - 52) / 4) * i as i32, 119, a, b, c);
        }
        fill(dc, r(26, 177, w - 26, 178), rgb(0x373142));
        stroke_icon(dc, Icon::Check, 26, 191, 19, rgb(0x85e2bb));
        text(
            dc,
            "Профиль завершён · прежние настройки восстановлены",
            r(55, 185, w - 22, 216),
            13,
            500,
            SECOND,
        );
    } else {
        let (headline, detail, sym) = match id {
            0 => (
                "Игровой режим активирован",
                "Видеообои приостановлены · профиль применён",
                Icon::Check,
            ),
            4 => (
                "Устойчивое снижение FPS",
                "184 → 47 FPS · ниже порога 4 секунды",
                Icon::Chip,
            ),
            5 => (
                "Соединение стабилизировалось",
                "Пинг игры вернулся к 32 мс",
                Icon::Check,
            ),
            8 => (
                "Нестабильное соединение",
                "Игровой пинг: 32 → 148 мс",
                Icon::Network,
            ),
            _ => (
                "Источник FPS недоступен",
                "Сессия продолжается · замены нулём нет",
                Icon::Shield,
            ),
        };
        stroke_icon(dc, sym, 27, 82, 20, rgb(accent));
        text(dc, headline, r(58, 72, w - 18, 104), 18, 600, INK);
        text(dc, detail, r(58, 105, w - 18, 127), 12, 450, SECOND);
    }
    true
}

#[link(name = "gdi32")]
unsafe extern "system" {
    fn CreateDIBSection(
        dc: Raw,
        header: *const u8,
        usage: u32,
        bits: *mut Raw,
        section: Raw,
        offset: u32,
    ) -> Raw;
    fn GdiFlush() -> i32;
}
#[link(name = "user32")]
unsafe extern "system" {
    fn SendMessageW(w: Raw, msg: u32, a: usize, b: isize) -> isize;
    fn IsWindowVisible(w: Raw) -> i32;
}
struct Canvas {
    dc: Raw,
    bmp: Raw,
    old: Raw,
    ptr: *const u8,
    len: usize,
}
impl Canvas {
    fn new(w: i32, h: i32) -> Option<Self> {
        use super::{CreateCompatibleDC, DeleteDC, DeleteObject, SelectObject};
        let dc = unsafe { CreateCompatibleDC(null_mut()) };
        if dc.is_null() {
            return None;
        }
        let mut pixels = null_mut();
        let info = [40, w, -h, 1 | (32 << 16), 0, 0, 0, 0, 0, 0, 0];
        let bmp =
            unsafe { CreateDIBSection(dc, info.as_ptr().cast(), 0, &mut pixels, null_mut(), 0) };
        if bmp.is_null() || pixels.is_null() {
            unsafe {
                if !bmp.is_null() {
                    DeleteObject(bmp);
                }
                DeleteDC(dc);
            }
            return None;
        }
        let old = unsafe { SelectObject(dc, bmp) };
        if old.is_null() || old as isize == -1 {
            unsafe {
                DeleteObject(bmp);
                DeleteDC(dc);
            }
            return None;
        }
        Some(Self {
            dc,
            bmp,
            old,
            ptr: pixels.cast(),
            len: (w * h * 4) as usize,
        })
    }
}
impl Drop for Canvas {
    fn drop(&mut self) {
        unsafe {
            super::SelectObject(self.dc, self.old);
            super::DeleteObject(self.bmp);
            super::DeleteDC(self.dc);
        }
    }
}
struct Command {
    dc: Raw,
    id: u8,
}
unsafe extern "system" fn wnd(w: Raw, msg: u32, a: usize, b: isize) -> isize {
    use super::super::{DefWindowProcW, GetWindowLongPtrW};
    if msg == 0x318 {
        // no arbitrary render DC; only the one bound to this temporary hidden window
        let ptr = unsafe { GetWindowLongPtrW(w, -21) } as *const Command;
        if !ptr.is_null() {
            let c = unsafe { &*ptr };
            if a == c.dc as usize && b == 4 {
                return draw(c.dc, c.id) as isize;
            }
        }
        return 0;
    }
    unsafe { DefWindowProcW(w, msg, a, b) }
}
fn write_gallery(stream: &mut impl Write) -> io::Result<()> {
    use super::super::{
        Class, CreateWindowExW, DestroyWindow, GetModuleHandleW, RegisterClassW, SetWindowLongPtrW,
        wide,
    };
    use crate::tray::GetWindowThreadProcessId;
    fn failed(stage: &'static str, frame: u8) -> io::Error {
        // Only fixed stage names and a [0,16] frame index. No HWNDs, paths, PIDs or desktop data.
        eprintln!("NXGP_ERROR stage={stage} frame={frame}");
        io::Error::other("owned frame unavailable")
    }
    let module = unsafe { GetModuleHandleW(null()) };
    let name = wide("NEXORA.Gaming.Preview.V1");
    let cls = Class {
        style: 0,
        callback: Some(wnd),
        cls_extra: 0,
        wnd_extra: 0,
        module,
        icon: null_mut(),
        cursor: null_mut(),
        background: null_mut(),
        menu: null(),
        name: name.as_ptr(),
    };
    if unsafe { RegisterClassW(&cls) } == 0 {
        return Err(failed("register-class", 0));
    }
    let _ = typography::prepare();
    stream.write_all(&[b'N', b'X', b'G', b'P', 1, COUNT, 0, 0])?;
    for id in 0..COUNT {
        let (w, h, _) = geom(id);
        let can = Canvas::new(w, h).ok_or_else(|| failed("create-dib", id))?;
        if id == 0 && !glass::prepare_preview(can.dc) {
            return Err(failed("prepare-gdi-plus", id));
        }
        let hwnd = unsafe {
            CreateWindowExW(
                0x08000000 | 0x80 | 0x20,
                name.as_ptr(),
                name.as_ptr(),
                0x80000000,
                0,
                0,
                w,
                h,
                null_mut(),
                null_mut(),
                module,
                null_mut(),
            )
        };
        if hwnd.is_null() {
            return Err(failed("create-window", id));
        }
        // Never shown, no focus stealing, no hooks, no screen capture. Both the receiver and
        // this DIB are created by the current process. The private command is valid only across SendMessage.
        let mut pid = 0;
        let c = Command { dc: can.dc, id };
        let result = unsafe {
            SetWindowLongPtrW(hwnd, -21, (&raw const c) as isize);
            let result =
                if GetWindowThreadProcessId(hwnd, &mut pid) == 0 || pid != std::process::id() {
                    Err("owner")
                } else if IsWindowVisible(hwnd) != 0 {
                    Err("unexpected-visibility")
                } else if SendMessageW(hwnd, 0x318, can.dc as usize, 4) != 1 {
                    Err("paint")
                } else if GdiFlush() == 0 {
                    Err("flush-dib")
                } else {
                    Ok(())
                };
            SetWindowLongPtrW(hwnd, -21, 0);
            let closed = DestroyWindow(hwnd) != 0;
            if closed {
                result
            } else {
                Err("destroy-window")
            }
        };
        result.map_err(|stage| failed(stage, id))?;
        stream.write_all(&[id, 1, 0, 0])?;
        stream.write_all(&(w as u16).to_le_bytes())?;
        stream.write_all(&(h as u16).to_le_bytes())?;
        stream.write_all(&(can.len as u32).to_le_bytes())?;
        stream.write_all(unsafe { std::slice::from_raw_parts(can.ptr, can.len) })?;
    }
    stream.flush()
}
pub(in crate::tray) fn run() -> u8 {
    // One finite request, no ambient inputs, no background process, no arbitrary path/handle.
    let mut out = io::BufWriter::new(io::stdout().lock());
    if write_gallery(&mut out).is_ok() {
        0
    } else {
        2
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn preview_geometry_is_fixed_and_transition_monotonic() {
        let mut prev = super::geom(1);
        for i in 9..super::COUNT {
            let n = super::geom(i);
            assert!(n.0 >= prev.0 && n.1 >= prev.1 && n.2 >= prev.2 && n.2 < 1.);
            prev = n;
        }
        let e = super::geom(2);
        assert!(prev.0 < e.0 && prev.1 < e.1);
        assert!(super::geom(1) == super::geom(3));
        assert!(
            (0..super::COUNT)
                .map(|id| {
                    let (w, h, _) = super::geom(id);
                    w * h * 4
                })
                .sum::<i32>()
                < 16_000_000
        );
    }
}

#[cfg(all(test, feature = "gsmtc-media"))]
mod live_qa;
