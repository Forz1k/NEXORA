//! Double-buffered GDI render; no desktop capture, transparency or render loop.
//! WM_PRINTCLIENT paints only our own scene, also used by synthetic hosted QA.
pub(in crate::tray) mod gaming;
use super::glass;
use super::scene::{self, Icon, Page, Target};
use super::{
    CreateRoundRectRgn, Data, DeleteObject, Focus, GetClientRect, GetSysColor, Raw, Rect,
    high_contrast, wide,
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
#[repr(C)]
struct Extent {
    x: i32,
    y: i32,
}
#[link(name = "gdi32")]
unsafe extern "system" {
    fn GetTextExtentPoint32W(dc: Raw, text: *const u16, n: i32, size: *mut Extent) -> i32;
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
    fn GetCharABCWidthsW(dc: Raw, first: u32, last: u32, widths: *mut Abc) -> i32;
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
    rounded_gdi(dc, r, diameter, color);
}
fn rounded_gdi(dc: Raw, r: Rect, diameter: i32, color: u32) {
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
// The Public variant is opt-in at immutable catalogue/heading callsites.
// It is not a cache: dynamic labels, numeric runs and measured ink near the
// moving rim retain the original GDI measurement and reveal path.
enum LabelText<'a> {
    Ordinary(&'a str),
    Public(&'static str),
}
fn label(dc: Raw, s: &str, r: Rect, size: i32, weight: i32, color: u32) {
    draw_label(dc, LabelText::Ordinary(s), r, size, weight, color, 0)
}
fn label_center(dc: Raw, s: &str, r: Rect, size: i32, weight: i32, color: u32) {
    draw_label(dc, LabelText::Ordinary(s), r, size, weight, color, 1)
}
fn label_right(dc: Raw, s: &str, r: Rect, size: i32, weight: i32, color: u32) {
    draw_label(dc, LabelText::Ordinary(s), r, size, weight, color, 2)
}
fn public_label(dc: Raw, s: &'static str, r: Rect, size: i32, weight: i32, color: u32) {
    draw_label(dc, LabelText::Public(s), r, size, weight, color, 0)
}
#[repr(C)]
#[derive(Clone, Copy, Default)]
struct Abc {
    a: i32,
    b: u32,
    c: i32,
}
struct NumericRun {
    cells: [i32; 16],
    width: i32,
}
// Preserve equal digit cells in short purely numeric labels (clock/timer,
// date/percent), without altering arbitrary mixed Cyrillic/provider strings or
// invoking unsupported OpenType features through DrawTextW. Same face/metrics
// as the text gate; if a run cannot fit, keep existing literal ellipsis.
fn numeric_run(dc: Raw, s: &str) -> Option<NumericRun> {
    if s.is_empty()
        || s.len() > 16
        || !s.bytes().any(|c| c.is_ascii_digit())
        || !s
            .bytes()
            .all(|c| c.is_ascii_digit() || b" :.,%+-/".contains(&c))
        || !super::typography::using_inter()
    {
        return None;
    }
    let mut abc = [Abc::default(); 27]; // U+0020..=U+003A
    if unsafe { GetCharABCWidthsW(dc, 32, 58, abc.as_mut_ptr()) } == 0 {
        return None;
    }
    let advance = |c: u8| {
        let m = abc[(c - 32) as usize];
        (m.a + m.b as i32 + m.c).max(m.b as i32).max(1)
    };
    let digit = (b'0'..=b'9').map(&advance).max()?;
    let mut result = NumericRun {
        cells: [0; 16],
        width: 0,
    };
    for (i, c) in s.bytes().enumerate() {
        let w = if c.is_ascii_digit() {
            digit
        } else {
            advance(c)
        };
        result.cells[i] = w;
        result.width = result.width.checked_add(w)?;
    }
    Some(result)
}
struct RouteFonts {
    dc: Raw,
    entries: Vec<(i32, i32, Raw)>,
}
impl Drop for RouteFonts {
    fn drop(&mut self) {
        for (_, _, font) in self.entries.drain(..) {
            unsafe {
                DeleteObject(font);
            }
        }
    }
}
thread_local! {static ROUTE_FONTS:std::cell::RefCell<Option<RouteFonts>>=const{std::cell::RefCell::new(None)};}
struct RouteFontScope(Option<RouteFonts>);
impl RouteFontScope {
    fn enter(dc: Raw) -> Self {
        Self(ROUTE_FONTS.replace(Some(RouteFonts {
            dc,
            entries: Vec::with_capacity(16),
        })))
    }
}
impl Drop for RouteFontScope {
    fn drop(&mut self) {
        ROUTE_FONTS.replace(self.0.take());
    }
}
// Fonts carry no rendered text or pixels; the selected original font on each
// DC is restored before a scoped handle can be deleted. Font creation failure
// and the small bound retain the normal per-label creation path.
fn drawing_font(dc: Raw, size: i32, weight: i32) -> (Raw, bool) {
    let Some(font) = ROUTE_FONTS.with_borrow_mut(|cache| {
        let cache = cache.as_mut().filter(|c| c.dc == dc)?;
        if let Some((_, _, font)) = cache
            .entries
            .iter()
            .find(|&&(s, w, _)| s == size && w == weight)
        {
            return Some(*font);
        }
        if cache.entries.len() >= 16 {
            return None;
        }
        let font = super::typography::make_font(size, weight);
        if font.is_null() {
            return None;
        }
        cache.entries.push((size, weight, font));
        Some(font)
    }) else {
        return (super::typography::make_font(size, weight), false);
    };
    (font, true)
}
fn draw_label(
    dc: Raw,
    text: LabelText<'_>,
    mut r: Rect,
    size: i32,
    weight: i32,
    color: u32,
    align: u32,
) {
    let (s, public) = match text {
        LabelText::Ordinary(s) => (s, false),
        LabelText::Public(s) => (s, true),
    };
    let (font, scoped) = drawing_font(dc, size, weight);
    let old = if font.is_null() {
        null_mut()
    } else {
        unsafe { SelectObject(dc, font) }
    };
    let words = wide(s);
    let numeric = numeric_run(dc, s).filter(|n| n.width <= r.r - r.l);
    let mut ink_bounds = r;
    let mut color = color;
    let mut visible = true;
    let mut snapshot = None;
    if super::morph_text::active(dc)
        && !(public
            && !s.is_empty()
            && numeric.is_none()
            && !font.is_null()
            && !old.is_null()
            && old as isize != -1
            && super::morph_text::whole_label_admitted(dc, r))
    {
        // Same selected font and same single-line literal layout as the real draw.
        let mut measure = Rect::default();
        if unsafe { DrawTextW(dc, words.as_ptr(), -1, &mut measure, 0x400 | 0x20 | 0x800) } != 0 {
            let width = (numeric.as_ref().map_or(measure.r - measure.l, |n| n.width) + 2)
                .max(0)
                .min((r.r - r.l).max(0));
            let height = (measure.b - measure.t + 2).max(0).min((r.b - r.t).max(0));
            let left = match align {
                1 => r.l + (r.r - r.l - width) / 2,
                2 => r.r - width,
                _ => r.l,
            };
            let top = r.t + (r.b - r.t - height) / 2;
            ink_bounds = scene::rect(left, top, left + width, top + height);
        }
        let (alpha, before) = super::morph_text::before(dc, ink_bounds);
        snapshot = before;
        visible = alpha > 0;
        // Dynamic/uncacheable routes keep no text or raster copies. Read a
        // single background pixel of this owned memory DC only during the fade.
        if alpha > 0 && alpha < 256 {
            #[link(name = "gdi32")]
            unsafe extern "system" {
                fn GetPixel(dc: Raw, x: i32, y: i32) -> u32;
            }
            let bg = unsafe { GetPixel(dc, ink_bounds.l, ink_bounds.t) };
            if bg != 0xffffffff {
                color = blend(bg, color, (alpha * 100 + 128) / 256);
            }
        }
    }
    if visible {
        unsafe {
            SetBkMode(dc, 1);
            SetTextColor(dc, color);
            if let Some(n) = numeric {
                let mut x = match align {
                    1 => r.l + (r.r - r.l - n.width) / 2,
                    2 => r.r - n.width,
                    _ => r.l,
                };
                for (i, c) in s.bytes().enumerate() {
                    let right = x + n.cells[i];
                    let mut cell = scene::rect(x, r.t, right, r.b);
                    let literal = [c as u16, 0];
                    DrawTextW(dc, literal.as_ptr(), 1, &mut cell, 0x24 | 0x800 | 1);
                    x = right;
                }
            } else {
                DrawTextW(
                    dc,
                    words.as_ptr(),
                    -1,
                    &mut r,
                    0x24 | 0x8000 | 0x800 | align,
                );
            }
        };
    }
    if let Some(before) = snapshot {
        super::morph_text::after(dc, before);
    } // vertically centered single line, end ellipsis, literal ampersands
    if !font.is_null() {
        unsafe {
            if !old.is_null() {
                SelectObject(dc, old);
            }
            if !scoped {
                DeleteObject(font);
            }
        };
    }
}
#[cfg(any(test, nexora_gaming_pair_probe))]
pub(super) struct PaintTestDib {
    pub(super) dc: Raw,
    bitmap: Raw,
    old: Raw,
    pixels: *mut u32,
    len: usize,
}
#[cfg(any(test, nexora_gaming_pair_probe))]
impl PaintTestDib {
    pub(super) fn new(w: i32, h: i32) -> Self {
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
        }
        let dc = unsafe { CreateCompatibleDC(null_mut()) };
        assert!(!dc.is_null());
        let mut bits = null_mut();
        let info = [40, w, -h, 1 | (32 << 16), 0, 0, 0, 0, 0, 0, 0];
        let bitmap =
            unsafe { CreateDIBSection(dc, info.as_ptr().cast(), 0, &mut bits, null_mut(), 0) };
        assert!(!bitmap.is_null() && !bits.is_null());
        let old = unsafe { SelectObject(dc, bitmap) };
        assert!(!old.is_null() && old as isize != -1);
        Self {
            dc,
            bitmap,
            old,
            pixels: bits.cast(),
            len: (w * h) as usize,
        }
    }
    fn flush() {
        #[link(name = "gdi32")]
        unsafe extern "system" {
            fn GdiFlush() -> i32;
        }
        unsafe {
            GdiFlush();
        }
    }
    pub(super) fn reset(&self, color: u32) {
        Self::flush();
        unsafe { std::slice::from_raw_parts_mut(self.pixels, self.len) }.fill(color);
    }
    pub(super) fn snapshot(&self) -> Vec<u32> {
        Self::flush();
        unsafe { std::slice::from_raw_parts(self.pixels, self.len) }.to_vec()
    }
}
#[cfg(any(test, nexora_gaming_pair_probe))]
impl Drop for PaintTestDib {
    fn drop(&mut self) {
        unsafe {
            SelectObject(self.dc, self.old);
            DeleteObject(self.bitmap);
            DeleteDC(self.dc);
        }
    }
}
#[cfg(test)]
#[test]
fn scoped_route_fonts_match_original_owned_dib_without_persisting_handles() {
    let dib = PaintTestDib::new(320, 132);
    let paint = || {
        for (i, (text, size, weight)) in [
            ("Ресурсы компьютера", 12, 600),
            ("CPU", 13, 500),
            ("27,0%", 25, 650),
            ("Нет измерений", 12, 400),
            ("RAM", 13, 500),
            ("14,0 / 32,0 ГБ", 25, 650),
        ]
        .into_iter()
        .enumerate()
        {
            let y = (i as i32 / 2) * 44;
            let x = (i as i32 % 2) * 160;
            label(
                dib.dc,
                text,
                scene::rect(x + 2, y + 2, x + 157, y + 42),
                size,
                weight,
                rgb(0xf3f2fa),
            );
        }
    };
    dib.reset(0x0011_121a);
    paint();
    let original = dib.snapshot();
    dib.reset(0x0011_121a);
    {
        let _scope = RouteFontScope::enter(dib.dc);
        paint();
        ROUTE_FONTS.with_borrow(|slot| assert_eq!(slot.as_ref().unwrap().entries.len(), 4));
    }
    assert!(ROUTE_FONTS.with_borrow(|slot| slot.is_none()));
    assert_eq!(
        dib.snapshot(),
        original,
        "scoped HFONT reuse changed actual own-window glyph pixels"
    );
}
#[cfg(test)]
#[test]
fn public_static_labels_match_exact_gdi_measure_path() {
    use super::{
        layer::Shape,
        morph_text::{Gate, paint, whole_label_admitted},
    };
    // Every opt-in literal, including the two footer sizes, narrow PC labels
    // and current public availability variants. Dynamic values stay ordinary.
    let labels = [
        ("Виджеты рабочего стола", 14, 600, 0),
        ("Каталог видов · схематичные миниатюры", 12, 400, 0),
        ("Время и планы", 14, 600, 0),
        ("Компьютер", 14, 600, 0),
        ("Другие виды", 14, 600, 0),
        (scene::widget_footer_caption(true), 11, 400, 0),
        (scene::widget_footer_caption(false), 12, 400, 0),
        ("Ресурсы компьютера", 12, 600, 0),
        ("Свежие замеры", 11, 500, 2),
        ("Нет свежих замеров", 11, 500, 2),
        ("Часть данных недоступна", 11, 500, 2),
        ("Нет измерений", 11, 500, 2),
        ("Разовый снимок", 11, 500, 2),
        ("CPU", 13, 500, 0),
        ("RAM", 13, 500, 0),
        ("GPU", 13, 500, 0),
        ("VRAM", 13, 500, 0),
        ("Текущий замер · без истории", 12, 400, 0),
        ("Разовое измерение", 12, 400, 0),
        ("Нет свежего замера", 12, 400, 0),
        ("Нет измерения", 12, 400, 0),
        ("Нет измерения", 11, 400, 0),
        ("GPU и VRAM · Нет измерений", 12, 400, 0),
        ("Система", 15, 600, 0),
        ("Потоков CPU", 13, 400, 0),
        ("Время работы", 13, 400, 0),
        ("Питание", 15, 600, 0),
        ("Звук", 15, 600, 0),
    ];
    // Explicitly exercise the system fallback face without changing OS HCM or
    // registration. The ordinary path also uses the host's actual typography.
    #[link(name = "gdi32")]
    unsafe extern "system" {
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
    }
    let dib = PaintTestDib::new(640, 128);
    let mut compared = 0;
    let mut admitted = 0;
    for dpi in [96, 120, 144, 168, 192] {
        let dp = |v: i32| (v * dpi + 48) / 96;
        for (text, sz, weight, align) in labels {
            let size = dp(sz);
            let large = scene::rect(dp(25), dp(25), dp(250), dp(46));
            let small = scene::rect(dp(25), dp(25), dp(70), dp(34));
            let full = Gate {
                shape: Shape {
                    area: scene::rect(0, 0, dp(300), dp(64)),
                    radius: dp(18) as f32,
                },
                offset: dp(3),
                ramp: dp(12),
            };
            let partial = Gate {
                shape: Shape {
                    area: scene::rect(0, 0, dp(110), dp(64)),
                    radius: dp(18) as f32,
                },
                ..full
            };
            let hidden = Gate {
                shape: Shape {
                    area: scene::rect(0, 0, dp(11), dp(64)),
                    radius: dp(5) as f32,
                },
                ..full
            };
            for font_mode in [0, 1] {
                let _scope = RouteFontScope::enter(dib.dc);
                if font_mode == 1 {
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
                    assert!(!font.is_null());
                    ROUTE_FONTS.with_borrow_mut(|s| {
                        s.as_mut().unwrap().entries.push((size, weight, font))
                    });
                }
                // Validate the legacy nonempty ink bounds from actual selected
                // font on the target DC. No synthetic text advances.
                let (font, _) = drawing_font(dib.dc, size, weight);
                assert!(!font.is_null());
                let old = unsafe { SelectObject(dib.dc, font) };
                assert!(!old.is_null() && old as isize != -1);
                let mut m = Rect::default();
                let words = wide(text);
                let ok =
                    unsafe { DrawTextW(dib.dc, words.as_ptr(), -1, &mut m, 0x400 | 0x20 | 0x800) }
                        != 0;
                unsafe {
                    SelectObject(dib.dc, old);
                }
                assert!(
                    ok && m.r >= m.l && m.b > m.t,
                    "invalid GDI metrics: {text}, dpi={dpi}, weight={weight}"
                );
                for (bounds, gate, can_skip) in [
                    (large, full, true),
                    (small, full, true),
                    (large, partial, false),
                    (large, hidden, false),
                ] {
                    let run = |kind| {
                        dib.reset(if font_mode == 0 {
                            0x0011_121a
                        } else {
                            0x00ee_eef0
                        });
                        let (patches, complete) = unsafe {
                            paint(dib.dc, gate, None, || {
                                assert_eq!(whole_label_admitted(dib.dc, bounds), can_skip);
                                draw_label(
                                    dib.dc,
                                    kind,
                                    bounds,
                                    size,
                                    weight,
                                    if font_mode == 0 {
                                        0x00ee_eefe
                                    } else {
                                        0x0011_121a
                                    },
                                    align,
                                );
                            })
                        };
                        assert!(patches.is_empty() && complete);
                        dib.snapshot()
                    };
                    assert_eq!(
                        run(LabelText::Ordinary(text)),
                        run(LabelText::Public(text)),
                        "public text changed pixels: {text}, DPI={dpi}, fallback={font_mode}"
                    );
                    compared += 1;
                    admitted += usize::from(can_skip);
                }
            }
        }
    }
    // Recording and semantic groups must never use the shortcut; missing
    // font selection must also take the original path (same stock-font draw).
    let gate = Gate {
        shape: Shape {
            area: scene::rect(0, 0, 600, 128),
            radius: 18.,
        },
        offset: 0,
        ramp: 12,
    };
    let r = scene::rect(32, 32, 260, 64);
    for mode in [0, 1, 2] {
        let run = |kind| {
            dib.reset(0x0011_121a);
            let _scope = RouteFontScope::enter(dib.dc);
            if mode == 2 {
                ROUTE_FONTS
                    .with_borrow_mut(|s| s.as_mut().unwrap().entries.push((14, 600, null_mut())));
            }
            let backing = (mode == 0).then_some((dib.pixels.cast_const(), 640, 128));
            let (patches, complete) = unsafe {
                paint(dib.dc, gate, backing, || {
                    let _group = (mode == 1).then(|| super::morph_text::group(dib.dc, r));
                    assert_eq!(whole_label_admitted(dib.dc, r), mode == 2);
                    draw_label(dib.dc, kind, r, 14, 600, 0x00ff_ffff, 0);
                })
            };
            assert!(complete);
            let mut pixels = dib.snapshot();
            for patch in &patches {
                patch.reveal(&mut pixels, gate);
            }
            (pixels, patches.len())
        };
        assert_eq!(
            run(LabelText::Ordinary("Ресурсы компьютера")),
            run(LabelText::Public("Ресурсы компьютера"))
        );
        compared += 1;
    }
    println!(
        "NX_PUBLIC_STATIC_TEXT compared={compared} whole_boxes={admitted} exact_gdi_parity=PASS"
    );
}

pub(super) fn paint_window(w: Raw, d: &Data) {
    let mut p: Paint = unsafe { zeroed() };
    let dc = unsafe { BeginPaint(w, &mut p) };
    if !dc.is_null() {
        let before_key = d.key_receipt(w);
        let toast = d.clipboard_feedback();
        let toast_revision = d.clipboard_revision.get();
        d.begin_clipboard_paint();
        let presented = if d.flat.get() {
            render_actual(dc, w, d)
        } else if !d.present(w, None) {
            d.discard_clipboard_pending();
            // An older or restricted compositor: whole-window opacity and the flat region.
            d.enter_flat(w) && render_actual(dc, w, d)
        } else {
            true
        };
        let mut r = Rect::default();
        let ok =
            presented && unsafe { GetClientRect(w, &mut r) } != 0 && d.can_paint_controls(w, r);
        d.drawn
            .set(ok.then(|| (d.page.get(), d.logical(r.r), d.logical(r.b))));
        // A stale/reentrant render cannot authorize a remapped focus tile.
        d.keyboard.finish_paint(
            before_key,
            if ok && before_key.is_some() {
                d.key_receipt(w)
            } else {
                None
            },
        );
        d.finish_clipboard_paint(ok, d.logical(r.r), d.original_y(d.logical(r.b)));
        d.clipboard_toast_painted.set(
            if presented
                && d.focus_pointer_available(w)
                && d.frame.get().is_some_and(|g| g.compact())
                && d.compact_layout(d.logical(r.r)).activity.is_some()
            {
                if toast == d.clipboard_feedback() && toast_revision == d.clipboard_revision.get() {
                    toast
                } else {
                    None
                }
            } else {
                None
            },
        );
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
            if d.media_enabled.get()
                && (ok && d.page.get() == Page::Music
                    || presented
                        && d.compact_layout(d.logical(r.r))
                            .media
                            .is_some_and(|m| m.r - m.l >= 104)
                        && d.curve.get().to != 1.
                        && d.focus_pointer_available(w))
            {
                d.media_view.borrow().generation
            } else {
                0
            },
        );
        #[cfg(feature = "gsmtc-media")]
        d.seek_painted.set(
            if ok
                && d.page.get() == Page::Music
                && d.media_layout.get() != crate::island_media_center::MediaLayout::LyricsOnly
            {
                let v = d.media_view.borrow();
                let target = scene::media_seek(d.logical(r.r), d.media_layout.get());
                v.timeline
                    .filter(|t| t.seek_window_ms().is_some() && v.track_revision != 0)
                    .filter(|_| {
                        target.b <= d.original_y(d.logical(r.b))
                            && d.media_presented.get() == v.generation
                            && v.generation != 0
                    })
                    .and_then(|t| {
                        d.media_client
                            .borrow()
                            .as_ref()
                            .map(|c| (c.cookie, v.generation, t))
                    })
            } else {
                None
            },
        );
        unsafe { EndPaint(w, &p) };
    }
}
pub(super) fn render(dc: Raw, w: Raw, d: &Data) {
    // Neither a reveal on the owner's screen nor consent to clipboard access
    // grants an external print DC access. Refuse the whole page in ALL states,
    // including during teardown, in every build. Never change the caller's DC.
    if d.live_gaming.get().is_some()
        || d.page.get() == Page::Clipboard
        || d.has_clipboard_toast_payload()
    {
        return;
    }
    #[cfg(feature = "gsmtc-media")]
    if d.privacy.enabled() && !d.reference_scene() {
        return;
    }
    render_without_action_authority(dc, w, d);
}
#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn render_synthetic_clipboard(dc: Raw, w: Raw, d: &Data) {
    // The disposable, package-verified synthetic harness calls this function
    // directly. No Windows message, CLI switch or product build exposes it.
    assert!(d.page.get() == Page::Clipboard || d.has_clipboard_toast_payload());
    assert!(!dc.is_null() && !w.is_null() && w == d.window.get());
    render_without_action_authority(dc, w, d);
}
#[cfg(all(test, feature = "gsmtc-media"))]
pub(super) fn render_synthetic_clipboard_off(dc: Raw, w: Raw, d: &Data) {
    use super::super::clipboard_session::SessionState;
    // The public print routes remain universally denied. This callable only
    // in unit-test builds draws the inert, explicitly synthetic off page.
    assert!(d.reference_scene() && d.page.get() == Page::Clipboard);
    assert!(!dc.is_null() && !w.is_null() && w == d.window.get());
    assert!(!d.privacy.enabled());
    {
        let c = d.clipboard.borrow();
        assert!(
            matches!(c.state(), SessionState::Off | SessionState::Unavailable)
                && c.count() == 0
                && !c.has_raw_preview()
        );
    }
    let prior = (d.drawn.get(), d.clipboard_painted.borrow().is_some());
    render_without_action_authority(dc, w, d);
    assert_eq!(
        prior,
        (d.drawn.get(), d.clipboard_painted.borrow().is_some())
    );
}
fn render_without_action_authority(dc: Raw, w: Raw, d: &Data) {
    // Offscreen QA evidence is never an authorization to act on a row.
    let capture = d.clipboard_paint_active.replace(false);
    render_actual(dc, w, d);
    d.clipboard_paint_active.set(capture);
}
pub(super) fn render_actual(dc: Raw, w: Raw, d: &Data) -> bool {
    let mut r = Rect::default();
    if unsafe { GetClientRect(w, &mut r) } == 0 || r.r <= 0 || r.b <= 0 {
        return false;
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
    let mut private_surface = d.private_pixel_surface();
    let epoch = d.border_cache_epoch.get();
    draw_scene(surface, r, d);
    private_surface |= d.private_pixel_surface();
    // Direct (unbuffered) fallback cannot prove that every GDI operation
    // reached the screen; never authorize a private row action in that case.
    let presented = if buffered {
        let copied = (!private_surface || epoch == d.border_cache_epoch.get())
            && unsafe { BitBlt(dc, 0, 0, r.r, r.b, mem, 0, 0, 0x00CC0020) } != 0;
        if private_surface || d.private_pixel_surface() {
            // Best-effort local bitmap clear; no cache or durable preview.
            fill(mem, r, 0);
        }
        unsafe { SelectObject(mem, old) };
        copied
    } else {
        !private_surface
    };
    if !bm.is_null() {
        unsafe { DeleteObject(bm) };
    }
    if !mem.is_null() {
        unsafe { DeleteDC(mem) };
    }
    presented
}

#[link(name = "gdi32")]
unsafe extern "system" {
    fn CreatePen(style: i32, width: i32, color: u32) -> Raw;
    fn Polyline(dc: Raw, p: *const super::Point, n: i32) -> i32;
}
// NEXORA's own 24-unit icon grid. Simplified instrument glyphs, not a symbol
// font or imported Apple artwork. All paths use one optical weight, a common
// safe inset and round joins; function identity is conveyed by silhouette.
fn icon_paths(icon: Icon) -> &'static [&'static [(f32, f32)]] {
    match icon {
        Icon::Home => &[
            &[(3.0, 10.5), (12.0, 3.0), (21.0, 10.5)],
            &[
                (5.5, 9.0),
                (5.5, 20.0),
                (10.0, 20.0),
                (10.0, 14.0),
                (14.0, 14.0),
                (14.0, 20.0),
                (18.5, 20.0),
                (18.5, 9.0),
            ],
        ],
        Icon::Clock => &[
            &[
                (12.0, 2.8),
                (14.8, 3.2),
                (17.4, 4.5),
                (19.5, 6.6),
                (20.8, 9.2),
                (21.2, 12.0),
                (20.8, 14.8),
                (19.5, 17.4),
                (17.4, 19.5),
                (14.8, 20.8),
                (12.0, 21.2),
                (9.2, 20.8),
                (6.6, 19.5),
                (4.5, 17.4),
                (3.2, 14.8),
                (2.8, 12.0),
                (3.2, 9.2),
                (4.5, 6.6),
                (6.6, 4.5),
                (9.2, 3.2),
                (12.0, 2.8),
            ],
            &[(12.0, 6.5), (12.0, 12.0), (16.0, 14.0)],
        ],
        Icon::Pc => &[
            &[
                (5.0, 4.5),
                (19.0, 4.5),
                (20.5, 5.0),
                (21.0, 6.5),
                (21.0, 15.0),
                (20.5, 16.5),
                (19.0, 17.0),
                (5.0, 17.0),
                (3.5, 16.5),
                (3.0, 15.0),
                (3.0, 6.5),
                (3.5, 5.0),
                (5.0, 4.5),
            ],
            &[(12.0, 17.0), (12.0, 20.5)],
            &[(8.0, 20.5), (16.0, 20.5)],
        ],
        Icon::Power => &[
            &[(9.0, 3.0), (9.0, 8.0)],
            &[(15.0, 3.0), (15.0, 8.0)],
            &[
                (6.0, 8.0),
                (18.0, 8.0),
                (18.0, 12.5),
                (16.5, 15.0),
                (14.0, 16.5),
                (10.0, 16.5),
                (7.5, 15.0),
                (6.0, 12.5),
                (6.0, 8.0),
            ],
            &[(12.0, 16.5), (12.0, 21.0)],
        ],
        Icon::Sound => &[
            &[
                (3.0, 9.0),
                (7.0, 9.0),
                (12.0, 5.0),
                (12.0, 19.0),
                (7.0, 15.0),
                (3.0, 15.0),
                (3.0, 9.0),
            ],
            &[
                (15.2, 8.8),
                (16.5, 10.2),
                (17.0, 12.0),
                (16.5, 13.8),
                (15.2, 15.2),
            ],
            &[
                (18.0, 6.0),
                (20.0, 8.5),
                (21.0, 12.0),
                (20.0, 15.5),
                (18.0, 18.0),
            ],
        ],
        Icon::Muted => &[
            &[
                (3.0, 9.0),
                (7.0, 9.0),
                (12.0, 5.0),
                (12.0, 19.0),
                (7.0, 15.0),
                (3.0, 15.0),
                (3.0, 9.0),
            ],
            &[(15.5, 9.0), (21.0, 15.0)],
            &[(21.0, 9.0), (15.5, 15.0)],
        ],
        Icon::Chip => &[
            &[(7., 7.), (17., 7.), (17., 17.), (7., 17.), (7., 7.)],
            &[(10., 10.), (14., 10.), (14., 14.), (10., 14.), (10., 10.)],
            &[(9., 3.), (9., 7.)],
            &[(15., 3.), (15., 7.)],
            &[(9., 17.), (9., 21.)],
            &[(15., 17.), (15., 21.)],
            &[(3., 9.), (7., 9.)],
            &[(3., 15.), (7., 15.)],
            &[(17., 9.), (21., 9.)],
            &[(17., 15.), (21., 15.)],
        ],
        Icon::Gpu => &[
            &[(3., 6.), (21., 6.), (21., 17.), (3., 17.), (3., 6.)],
            &[(5., 17.), (5., 20.), (13., 20.), (13., 17.)],
            &[
                (10., 8.),
                (12., 9.),
                (13., 11.5),
                (12., 14.),
                (10., 15.),
                (8., 14.),
                (7., 11.5),
                (8., 9.),
                (10., 8.),
            ],
            &[(16., 9.), (18., 9.)],
            &[(16., 12.), (18., 12.)],
        ],
        Icon::Uptime => &[
            &[
                (12., 3.),
                (15., 3.5),
                (18., 5.),
                (20., 8.),
                (21., 12.),
                (20., 16.),
                (18., 19.),
                (15., 20.5),
                (12., 21.),
                (9., 20.5),
                (6., 19.),
                (4., 16.),
                (3., 12.),
                (4., 8.),
            ],
            &[(3., 3.), (3., 9.), (9., 9.)],
            &[(12., 7.), (12., 12.), (16., 12.)],
        ],
        Icon::Options => &[
            &[(3.0, 6.0), (9.0, 6.0)],
            &[(12.0, 6.0), (21.0, 6.0)],
            &[(10.5, 3.5), (10.5, 8.5)],
            &[(3.0, 12.0), (15.0, 12.0)],
            &[(18.0, 12.0), (21.0, 12.0)],
            &[(16.5, 9.5), (16.5, 14.5)],
            &[(3.0, 18.0), (6.0, 18.0)],
            &[(9.0, 18.0), (21.0, 18.0)],
            &[(7.5, 15.5), (7.5, 20.5)],
        ],
        Icon::Aurora => &[&[
            (12.0, 3.0),
            (13.2, 7.2),
            (14.8, 9.2),
            (16.8, 10.8),
            (21.0, 12.0),
            (16.8, 13.2),
            (14.8, 14.8),
            (13.2, 16.8),
            (12.0, 21.0),
            (10.8, 16.8),
            (9.2, 14.8),
            (7.2, 13.2),
            (3.0, 12.0),
            (7.2, 10.8),
            (9.2, 9.2),
            (10.8, 7.2),
            (12.0, 3.0),
        ]],
        Icon::Forward => &[&[(9.5, 5.0), (16.5, 12.0), (9.5, 19.0)]],
        Icon::Back => &[&[(14.5, 5.0), (7.5, 12.0), (14.5, 19.0)]],
        Icon::Refresh => &[
            &[
                (19.5, 8.0),
                (17.5, 5.7),
                (14.7, 4.2),
                (11.6, 3.8),
                (8.5, 4.5),
                (5.9, 6.5),
                (4.3, 9.2),
                (4.0, 12.3),
                (4.8, 15.4),
                (6.6, 18.0),
                (9.5, 19.6),
                (12.5, 20.1),
                (15.5, 19.4),
                (18.0, 17.5),
            ],
            &[(19.5, 3.8), (19.5, 8.0), (15.3, 8.0)],
        ],
        Icon::Widgets => &[
            &[
                (4.0, 3.5),
                (9.0, 3.5),
                (10.0, 4.5),
                (10.0, 9.0),
                (9.0, 10.0),
                (4.0, 10.0),
                (3.0, 9.0),
                (3.0, 4.5),
                (4.0, 3.5),
            ],
            &[
                (15.0, 3.5),
                (20.0, 3.5),
                (21.0, 4.5),
                (21.0, 9.0),
                (20.0, 10.0),
                (15.0, 10.0),
                (14.0, 9.0),
                (14.0, 4.5),
                (15.0, 3.5),
            ],
            &[
                (4.0, 14.0),
                (9.0, 14.0),
                (10.0, 15.0),
                (10.0, 19.5),
                (9.0, 20.5),
                (4.0, 20.5),
                (3.0, 19.5),
                (3.0, 15.0),
                (4.0, 14.0),
            ],
            &[
                (15.0, 14.0),
                (20.0, 14.0),
                (21.0, 15.0),
                (21.0, 19.5),
                (20.0, 20.5),
                (15.0, 20.5),
                (14.0, 19.5),
                (14.0, 15.0),
                (15.0, 14.0),
            ],
        ],
        Icon::Calendar => &[
            &[
                (5.0, 5.0),
                (19.0, 5.0),
                (20.5, 6.5),
                (20.5, 19.0),
                (19.0, 20.5),
                (5.0, 20.5),
                (3.5, 19.0),
                (3.5, 6.5),
                (5.0, 5.0),
            ],
            &[(3.5, 10.0), (20.5, 10.0)],
            &[(8.0, 3.0), (8.0, 7.0)],
            &[(16.0, 3.0), (16.0, 7.0)],
        ],
        Icon::Note => &[
            &[
                (5.5, 3.0),
                (14.5, 3.0),
                (19.0, 7.5),
                (19.0, 19.5),
                (17.5, 21.0),
                (5.5, 21.0),
                (4.5, 19.5),
                (4.5, 4.5),
                (5.5, 3.0),
            ],
            &[(14.5, 3.0), (14.5, 7.5), (19.0, 7.5)],
            &[(8.0, 12.0), (15.5, 12.0)],
            &[(8.0, 16.0), (15.5, 16.0)],
        ],
        Icon::Check => &[&[(4.5, 12.0), (9.5, 17.0), (19.5, 7.0)]],
        Icon::Network => &[
            &[
                (3.0, 8.2),
                (5.7, 6.3),
                (8.8, 5.1),
                (12.0, 4.7),
                (15.2, 5.1),
                (18.3, 6.3),
                (21.0, 8.2),
            ],
            &[
                (6.0, 12.0),
                (8.8, 10.3),
                (12.0, 9.8),
                (15.2, 10.3),
                (18.0, 12.0),
            ],
            &[
                (9.0, 15.6),
                (10.5, 14.7),
                (12.0, 14.5),
                (13.5, 14.7),
                (15.0, 15.6),
            ],
            &[(11.8, 19.0), (12.2, 19.0)],
        ],
        Icon::Bluetooth => &[&[
            (7.0, 7.0),
            (17.8, 16.8),
            (12.0, 21.0),
            (12.0, 3.0),
            (17.8, 7.2),
            (7.0, 17.0),
        ]],
        Icon::Shield => &[&[
            (12.0, 3.0),
            (16.5, 5.0),
            (20.0, 6.0),
            (20.0, 11.0),
            (19.4, 14.2),
            (17.8, 17.0),
            (15.1, 19.4),
            (12.0, 21.0),
            (8.9, 19.4),
            (6.2, 17.0),
            (4.6, 14.2),
            (4.0, 11.0),
            (4.0, 6.0),
            (7.5, 5.0),
            (12.0, 3.0),
        ]],
        Icon::Moon => &[&[
            (20.8, 14.6),
            (18.0, 15.4),
            (15.0, 15.2),
            (12.4, 14.0),
            (10.4, 11.9),
            (9.3, 9.2),
            (9.2, 6.4),
            (10.0, 3.2),
            (7.0, 4.3),
            (4.8, 6.3),
            (3.4, 9.0),
            (3.1, 12.0),
            (3.7, 15.0),
            (5.5, 17.7),
            (8.2, 19.6),
            (11.2, 20.7),
            (14.3, 20.6),
            (17.2, 19.3),
            (19.5, 17.2),
            (20.8, 14.6),
        ]],
        Icon::Photo => &[
            &[
                (5.0, 4.0),
                (19.0, 4.0),
                (20.5, 5.5),
                (20.5, 18.5),
                (19.0, 20.0),
                (5.0, 20.0),
                (3.5, 18.5),
                (3.5, 5.5),
                (5.0, 4.0),
            ],
            &[
                (4.0, 17.0),
                (9.5, 11.5),
                (14.0, 16.0),
                (17.5, 12.5),
                (20.5, 15.5),
            ],
            &[
                (8.0, 7.8),
                (8.8, 8.1),
                (9.1, 8.9),
                (8.8, 9.7),
                (8.0, 10.0),
                (7.2, 9.7),
                (6.9, 8.9),
                (7.2, 8.1),
                (8.0, 7.8),
            ],
        ],
        Icon::Disk => &[
            &[
                (6.0, 5.0),
                (18.0, 5.0),
                (21.0, 14.0),
                (21.0, 18.5),
                (19.5, 20.0),
                (4.5, 20.0),
                (3.0, 18.5),
                (3.0, 14.0),
                (6.0, 5.0),
            ],
            &[(3.0, 14.0), (21.0, 14.0)],
            &[(17.0, 17.0), (18.5, 17.0)],
        ],
        Icon::Sun => &[
            &[
                (12.0, 6.5),
                (14.7, 7.2),
                (16.5, 9.2),
                (17.5, 12.0),
                (16.5, 14.8),
                (14.7, 16.8),
                (12.0, 17.5),
                (9.3, 16.8),
                (7.5, 14.8),
                (6.5, 12.0),
                (7.5, 9.2),
                (9.3, 7.2),
                (12.0, 6.5),
            ],
            &[(12.0, 2.5), (12.0, 4.0)],
            &[(12.0, 20.0), (12.0, 21.5)],
            &[(2.5, 12.0), (4.0, 12.0)],
            &[(20.0, 12.0), (21.5, 12.0)],
            &[(5.3, 5.3), (6.4, 6.4)],
            &[(17.6, 17.6), (18.7, 18.7)],
            &[(5.3, 18.7), (6.4, 17.6)],
            &[(17.6, 6.4), (18.7, 5.3)],
        ],
        Icon::Cloud => &[&[
            (6.5, 18.5),
            (4.7, 18.0),
            (3.5, 16.6),
            (3.0, 14.8),
            (3.4, 12.9),
            (4.7, 11.4),
            (6.6, 10.9),
            (7.2, 8.5),
            (9.1, 6.5),
            (11.5, 5.8),
            (14.0, 6.2),
            (16.0, 7.8),
            (17.1, 10.2),
            (19.1, 10.4),
            (20.5, 11.8),
            (21.0, 13.8),
            (20.5, 16.0),
            (19.0, 17.7),
            (17.0, 18.5),
            (6.5, 18.5),
        ]],
        #[cfg(feature = "gsmtc-media")]
        Icon::Music => &[
            &[(7.5, 17.0), (7.5, 6.3), (19.5, 3.8), (19.5, 15.0)],
            &[(7.5, 9.5), (19.5, 7.0)],
            &[
                (7.5, 16.5),
                (5.5, 16.2),
                (3.7, 17.2),
                (3.2, 18.8),
                (4.3, 20.0),
                (6.1, 19.9),
                (7.5, 18.6),
                (7.5, 16.5),
            ],
            &[
                (19.5, 14.5),
                (17.5, 14.2),
                (15.7, 15.2),
                (15.2, 16.8),
                (16.3, 18.0),
                (18.1, 17.9),
                (19.5, 16.6),
                (19.5, 14.5),
            ],
        ],
    }
}
fn icon_weight(size: i32) -> f32 {
    // 1.6 px at 24 px; slightly optically boosted below 18 px. Preserve a
    // legible one-pixel fallback when antialiasing is unavailable.
    (size.max(1) as f32 / 15.0).max(1.15)
}
fn stroke_icon(dc: Raw, icon: Icon, x: i32, y: i32, size: i32, color: u32) {
    if size <= 0 {
        return;
    }
    let smooth: Vec<Vec<glass::PointF>> = icon_paths(icon)
        .iter()
        .map(|path| {
            path.iter()
                .map(|&(px, py)| glass::PointF {
                    x: x as f32 + px * size as f32 / 24.,
                    y: y as f32 + py * size as f32 / 24.,
                })
                .collect()
        })
        .collect();
    let width = icon_weight(size);
    if glass::lines(dc, &smooth, width, color) {
        return;
    }
    let pen = unsafe { CreatePen(0, width.round().max(1.) as i32, color) };
    if pen.is_null() {
        return;
    }
    let old = unsafe { SelectObject(dc, pen) };
    if !old.is_null() && old as isize != -1 {
        // No fixed 16-point buffer: the authored smooth curves are longer.
        for path in &smooth {
            let points: Vec<super::Point> = path
                .iter()
                .map(|p| super::Point {
                    x: p.x.round() as i32,
                    y: p.y.round() as i32,
                })
                .collect();
            unsafe { Polyline(dc, points.as_ptr(), points.len() as i32) };
        }
        unsafe { SelectObject(dc, old) };
    }
    unsafe { DeleteObject(pen) };
}

/// Type catalogue miniatures, never a live widget frame. Clock/calendar use
/// local time/date already displayed on this page. Other types use *empty*
/// schematic layouts: no fabricated samples, device states, completed tasks,
/// user photos, or note text. Small/compressed rows keep the strict glyph.
fn widget_miniature(dc: Raw, glyph: Icon, r: Rect, time: [u16; 8], ink: u32) -> bool {
    let side = (r.r - r.l).min(r.b - r.t);
    if side < 28 {
        return false;
    }
    let f = |x: f32, y: f32| glass::PointF {
        x: r.l as f32 + x * side as f32 / 24.,
        y: r.t as f32 + y * side as f32 / 24.,
    };
    let stroke = (side as f32 / 24.).clamp(1., 1.75);
    let path = |pts: &[(f32, f32)]| pts.iter().map(|&(x, y)| f(x, y)).collect::<Vec<_>>();
    let band = |l: i32, t: i32, r_: i32, b: i32| {
        scene::rect(
            r.l + side * l / 24,
            r.t + side * t / 24,
            r.l + side * r_ / 24,
            r.t + side * b / 24,
        )
    };
    let empty_rail = |y: f32| path(&[(3., y), (21., y), (21., y + 3.), (3., y + 3.), (3., y)]);
    let dash = |x: f32, y: f32| path(&[(x, y), (x + 3., y)]);
    match glyph {
        Icon::Clock => {
            // Actual local digital clock; this is a catalogue form, not an
            // assertion that a desktop clock is enabled or running.
            if side >= 36 {
                let value = format!("{:02}:{:02}", time[4], time[5]);
                label_center(
                    dc,
                    &value,
                    band(1, 5, 23, 17),
                    (side * 7 / 24).max(10),
                    650,
                    ink,
                );
                glass::lines(dc, &[path(&[(7., 18.), (17., 18.)])], stroke, ink)
            } else {
                let circle = (0..=20)
                    .map(|i| {
                        let a = i as f32 * std::f32::consts::TAU / 20.;
                        f(12. + 8.8 * a.sin(), 12. - 8.8 * a.cos())
                    })
                    .collect::<Vec<_>>();
                let hand = |part: f32, len: f32| {
                    let a = part * std::f32::consts::TAU;
                    vec![f(12., 12.), f(12. + len * a.sin(), 12. - len * a.cos())]
                };
                glass::lines(
                    dc,
                    &[
                        circle,
                        hand(time[4] as f32 / 12. + time[5] as f32 / 720., 4.6),
                        hand(time[5] as f32 / 60., 6.6),
                    ],
                    stroke,
                    ink,
                )
            }
        }
        Icon::Calendar => {
            let ok = glass::lines(
                dc,
                &[
                    path(&[(3., 5.), (21., 5.), (21., 21.), (3., 21.), (3., 5.)]),
                    path(&[(3., 9.), (21., 9.)]),
                    path(&[(8., 3.), (8., 6.)]),
                    path(&[(16., 3.), (16., 6.)]),
                ],
                stroke,
                ink,
            );
            if ok {
                label_center(
                    dc,
                    &format!("{}", time[3]),
                    band(5, 9, 19, 21),
                    (side * 10 / 24).max(10),
                    600,
                    ink,
                );
            }
            ok
        }
        Icon::Pc => {
            // Empty summary rows (no fake CPU/RAM/temperature reading).
            glass::lines(
                dc,
                &[
                    path(&[(3., 4.), (21., 4.), (21., 20.), (3., 20.), (3., 4.)]),
                    path(&[(5., 8.), (12., 8.)]),
                    dash(16., 8.),
                    path(&[(5., 12.), (10., 12.)]),
                    dash(16., 12.),
                    path(&[(5., 16.), (13., 16.)]),
                    dash(16., 16.),
                ],
                stroke,
                ink,
            )
        }
        Icon::Chip => {
            // Unfilled graph frame and ticks only, not a synthetic curve.
            glass::lines(
                dc,
                &[
                    path(&[(4., 4.), (4., 20.), (21., 20.)]),
                    path(&[(3., 8.), (5., 8.)]),
                    path(&[(3., 14.), (5., 14.)]),
                    path(&[(10., 19.), (10., 21.)]),
                    path(&[(16., 19.), (16., 21.)]),
                    dash(16., 5.),
                ],
                stroke,
                ink,
            )
        }
        Icon::Gpu => glass::lines(
            dc,
            &[empty_rail(6.), empty_rail(15.), dash(16., 3.)],
            stroke,
            ink,
        ),
        Icon::Note | Icon::Check => {
            let note = path(&[(4., 3.), (20., 3.), (20., 21.), (4., 21.), (4., 3.)]);
            if glyph == Icon::Check {
                // Empty task boxes; never suggest that anyone completed tasks.
                glass::lines(
                    dc,
                    &[
                        note,
                        path(&[(6., 6.), (9., 6.), (9., 9.), (6., 9.), (6., 6.)]),
                        path(&[(11., 7.5), (17., 7.5)]),
                        path(&[(6., 13.), (9., 13.), (9., 16.), (6., 16.), (6., 13.)]),
                        path(&[(11., 14.5), (17., 14.5)]),
                    ],
                    stroke,
                    ink,
                )
            } else {
                glass::lines(
                    dc,
                    &[
                        note,
                        path(&[(7., 7.), (17., 7.)]),
                        path(&[(7., 11.), (17., 11.)]),
                        path(&[(7., 15.), (14., 15.)]),
                    ],
                    stroke,
                    ink,
                )
            }
        }
        Icon::Network => glass::lines(
            dc,
            &[
                path(&[(7., 11.), (7., 4.), (4., 7.)]),
                path(&[(7., 4.), (10., 7.)]),
                dash(15., 7.),
                path(&[(7., 13.), (7., 20.), (4., 17.)]),
                path(&[(7., 20.), (10., 17.)]),
                dash(15., 17.),
            ],
            stroke,
            ink,
        ),
        Icon::Power => {
            // A source-type plug plus an empty value slot; no battery assumed.
            stroke_icon(
                dc,
                Icon::Power,
                band(3, 3, 14, 14).l,
                band(3, 3, 14, 14).t,
                side * 11 / 24,
                ink,
            );
            glass::lines(
                dc,
                &[path(&[(3., 18.), (21., 18.)]), dash(16., 8.)],
                stroke,
                ink,
            )
        }
        Icon::Uptime => {
            stroke_icon(
                dc,
                Icon::Clock,
                band(3, 3, 14, 14).l,
                band(3, 3, 14, 14).t,
                side * 11 / 24,
                ink,
            );
            label_center(
                dc,
                "—",
                band(3, 15, 21, 23),
                (side * 6 / 24).max(9),
                600,
                ink,
            );
            true
        }
        Icon::Disk => glass::lines(
            dc,
            &[
                path(&[(3., 6.), (21., 6.), (21., 20.), (3., 20.), (3., 6.)]),
                empty_rail(10.),
                path(&[(5., 16.), (9., 16.)]),
                dash(16., 16.),
            ],
            stroke,
            ink,
        ),
        Icon::Photo => {
            // Empty photo frame with crop corners; no user image is loaded.
            glass::lines(
                dc,
                &[
                    path(&[(3., 4.), (21., 4.), (21., 20.), (3., 20.), (3., 4.)]),
                    path(&[(9., 9.), (6., 9.), (6., 12.)]),
                    path(&[(15., 15.), (18., 15.), (18., 12.)]),
                ],
                stroke,
                ink,
            )
        }
        _ => false,
    }
}

#[cfg(test)]
#[test]
fn strict_icon_optical_grid() {
    let icons = [
        Icon::Home,
        Icon::Clock,
        Icon::Pc,
        Icon::Power,
        Icon::Sound,
        Icon::Options,
        Icon::Aurora,
        Icon::Back,
        Icon::Refresh,
        Icon::Widgets,
        Icon::Calendar,
        Icon::Note,
        Icon::Check,
        Icon::Network,
        Icon::Bluetooth,
        Icon::Muted,
        Icon::Chip,
        Icon::Gpu,
        Icon::Uptime,
        Icon::Forward,
        Icon::Shield,
        Icon::Moon,
        Icon::Photo,
        Icon::Disk,
        Icon::Sun,
        Icon::Cloud,
        #[cfg(feature = "gsmtc-media")]
        Icon::Music,
    ];
    for icon in icons {
        let paths = icon_paths(icon);
        assert!(!paths.is_empty());
        for path in paths {
            assert!((2..=32).contains(&path.len()), "{icon:?}");
            for &(x, y) in *path {
                assert!(
                    (2.5..=21.5).contains(&x) && (2.5..=21.5).contains(&y),
                    "{icon:?}"
                );
            }
            assert!(path.windows(2).all(|p| p[0] != p[1]), "{icon:?}");
        }
    }
    assert_eq!(icon_weight(14), 1.15);
    assert!((icon_weight(24) - 1.6).abs() < 0.001);
    assert!((icon_weight(28) - 28. / 15.).abs() < 0.001);
}

#[cfg(test)]
#[test]
fn numeric_cells_keep_timer_advance() {
    if high_contrast() {
        return;
    }
    assert!(super::typography::prepare());
    let dc = unsafe { CreateCompatibleDC(null_mut()) };
    assert!(!dc.is_null());
    let font = super::typography::make_font(24, 650);
    assert!(!font.is_null());
    let old = unsafe { SelectObject(dc, font) };
    assert!(!old.is_null() && old as isize != -1);
    let a = numeric_run(dc, "00:00").unwrap();
    let b = numeric_run(dc, "11:11").unwrap();
    let c = numeric_run(dc, "88:88").unwrap();
    assert_eq!(a.width, b.width);
    assert_eq!(a.width, c.width);
    assert!(numeric_run(dc, "Таймер 05:00").is_none());
    println!("NX_TYPOGRAPHY_NUMERIC cells=EQUAL timer_width={}", a.width);
    unsafe {
        SelectObject(dc, old);
        DeleteObject(font);
        DeleteDC(dc);
    }
}
/// Body colour of the open panel as 0x00RRGGBB; the reveal of a growing panel fades from it.
#[cfg(test)]
#[test]
fn prepared_home_nav_and_footer_match_live_whole_group_gate() {
    use super::{
        layer::Shape,
        morph_text::{Gate, group_in_with_home_mode, paint},
    };
    let dib = PaintTestDib::new(340, 120);
    let whole = scene::rect(15, 27, 321, 99);
    let padded = scene::rect(19, 31, 151, 61);
    let face = scene::rect(20, 32, 150, 60);
    let mut opacities = vec![];
    for shell_left in [-18, -5, 0, 4, 10, 20] {
        let gate = Gate {
            shape: Shape {
                area: scene::rect(shell_left, -18, 364, 130),
                radius: 18.,
            },
            offset: 0,
            ramp: 12,
        };
        let alpha = gate.opacity(whole);
        opacities.push(alpha);
        // If a nonzero reveal is granted, all padded corners actually lie
        // inside the material inset. No captured control falls on the rim.
        if alpha > 0 {
            assert!(gate.opacity(padded) >= alpha);
            for x in [padded.l, padded.r - 1] {
                for y in [padded.t, padded.b - 1] {
                    assert_eq!(gate.shape.cover(x, y), 255);
                }
            }
        }
        let run = |record: bool, home: bool| {
            dib.reset(0x0011_121a);
            let backing = record.then_some((dib.pixels.cast_const(), 340, 120));
            let (patches, complete) = unsafe {
                paint(dib.dc, gate, backing, || {
                    let group = group_in_with_home_mode(dib.dc, padded, whole, home);
                    if group.visible {
                        rounded(dib.dc, face, 12, 0x0050_405a);
                        label(dib.dc, "Начать таймер", face, 12, 500, 0x00f2_f2f2);
                    }
                })
            };
            assert!(complete);
            let mut pixels = dib.snapshot();
            for patch in patches {
                patch.reveal(&mut pixels, gate);
            }
            pixels
        };
        let live = run(false, true);
        let replay = run(true, true);
        assert_eq!(
            replay, live,
            "Home prepared group changed admission at alpha={alpha}"
        );
        let faded = run(true, false);
        if alpha != 0 && alpha < 256 {
            assert_ne!(replay, faded, "ordinary group should retain existing fade");
        } else {
            assert_eq!(replay, faded);
        }
    }
    assert!(
        opacities.contains(&0)
            && opacities.contains(&256)
            && opacities.iter().any(|&a| a > 0 && a < 256)
    );
    println!(
        "NX318_HOME_GROUP_ALPHA {:?} cached_and_live_exact",
        opacities
    );
}
pub(super) fn panel_color(d: &Data) -> u32 {
    if d.look.get().theme == 4 {
        d.look.get().tint(0x151025)
    } else {
        0x11121a
    }
}
/// Colours are COLORREF; `part` is a percentage of `b`.
fn blend(a: u32, b: u32, part: u32) -> u32 {
    [0, 8, 16].into_iter().fold(0, |acc, shift| {
        let (x, y) = ((a >> shift) & 255, (b >> shift) & 255);
        acc | (((x * (100 - part) + y * part) / 100) << shift)
    })
}
pub(super) fn draw_scene(dc: Raw, area: Rect, d: &Data) {
    draw_scene_parts(dc, area, d, true);
}
pub(super) fn draw_scene_base(dc: Raw, area: Rect, d: &Data) {
    draw_scene_parts(dc, area, d, false);
}
/// The same painter is used for a normal frame and the cached border-only path.
pub(super) fn draw_border(dc: Raw, area: Rect, d: &Data, now: Instant) {
    let progress = d
        .frame
        .get()
        .map_or(0., |g| if g.compact() { 0. } else { g.progress });
    let l = d.living.get();
    let border = d.behavior.get().visual(progress, l);
    #[cfg(feature = "gsmtc-media")]
    let album = if border.border == 14 {
        track_art(d).map(|a| a.tint)
    } else {
        None
    };
    #[cfg(not(feature = "gsmtc-media"))]
    let album = None;
    if !high_contrast() && border.border != 0 && border.brightness != 0 {
        let count = if d.frame.get().is_some_and(|g| g.morph) {
            1
        } else {
            3
        };
        let phase = d.border_phase(now);
        for shape in d.shapes(area.r, area.b).into_iter().take(count) {
            glass::contour(
                dc,
                shape.area,
                shape.radius,
                d.dip(1).max(1) as f32,
                border,
                phase,
                progress,
                l.inner,
                album,
            );
        }
    }
}
pub(super) fn draw_neighbour_borders(
    dc: Raw,
    d: &Data,
    g: super::liquid::FrameGeometry,
    now: Instant,
) {
    if high_contrast() {
        return;
    }
    let b = d.behavior.get();
    #[cfg(feature = "gsmtc-media")]
    let album = if b.border == 14 {
        track_art(d).map(|a| a.tint)
    } else {
        None
    };
    #[cfg(not(feature = "gsmtc-media"))]
    let album = None;
    if b.enabled(false) {
        for (i, r) in super::liquid::parts(g.row).into_iter().enumerate() {
            if g.sibling_visible(i)
                && let Some(r) = r
            {
                let s = d.shape(r, 0.);
                glass::contour(
                    dc,
                    s.area,
                    s.radius,
                    d.dip(1).max(1) as f32,
                    b,
                    d.border_phase(now),
                    0.,
                    0,
                    album,
                );
            }
        }
    }
}
/// Resolve only the thumbnail belonging to this currently displayed live track. Nothing
/// in paint opens a provider, decodes a stream, caches a last track, or authorizes playback.
#[cfg(feature = "gsmtc-media")]
fn track_art(d: &Data) -> Option<std::sync::Arc<super::media::artwork::Art>> {
    if !d.media_enabled.get() || d.suppressed.get() {
        return None;
    }
    let v = d.media_view.try_borrow().ok()?;
    d.media_client
        .try_borrow()
        .ok()?
        .as_ref()?
        .art(v.generation, v.track_revision)
}
// Coordinates are in the presented window, not in the unshifted page buffer. Keep the
// artwork padded from the moving rim and reserve this same box for the whole control
// before painting either its glyph, its accent or its label. No change to input geometry.
#[cfg(feature = "gsmtc-media")]
fn travelling_cover(d: &Data, g: super::liquid::FrameGeometry) -> Option<Rect> {
    use crate::island_media_center::MediaLayout;
    if !g.morph
        || g.source != 0
        || d.page.get() != Page::Music
        || d.media_layout.get() == MediaLayout::LyricsOnly
    {
        return None;
    }
    let start = g.row.media?;
    let w = g.target.r - g.target.l;
    let cover = scene::media_cover(w, d.media_layout.get());
    let mix = |a: i32, b: i32| a + ((b - a) as f32 * g.progress).round() as i32;
    let end_side = (cover.r - cover.l - 2).min(d.fit_y(cover.b - 1) - d.fit_y(cover.t + 1));
    let margin = 8;
    let room_w = g.panel.r - g.panel.l - 2 * margin;
    let room_h = g.panel.b - g.panel.t - 6;
    if end_side <= 0 || room_w <= 0 || room_h <= 0 {
        return None;
    }
    let side = mix(16, end_side).min(room_w).min(room_h);
    if d.dip(side) <= 0 {
        return None;
    }
    let x = mix(start.l + 11, g.page_origin() + cover.l + 1).clamp(
        g.panel.l + margin,
        (g.panel.r - side - margin).max(g.panel.l + margin),
    );
    let y = mix((start.t + start.b) / 2 - 8, d.fit_y(cover.t + 1))
        .clamp(g.panel.t + 3, (g.panel.b - side - 3).max(g.panel.t + 3));
    Some(scene::rect(
        d.dip(x),
        d.dip(y),
        d.dip(x) + d.dip(side),
        d.dip(y) + d.dip(side),
    ))
}
/// Input is already fitted native pixels in the unshifted page buffer.
/// Reserve the complete actual control bounds from the travelling image.
#[cfg(feature = "gsmtc-media")]
fn travelling_control_clear(d: &Data, bounds: Rect) -> bool {
    let Some(g) = d.frame.get() else {
        return true;
    };
    let Some(art) = travelling_cover(d, g) else {
        return true;
    };
    let shift = d.dip(g.page_origin());
    let control = scene::rect(bounds.l + shift, bounds.t, bounds.r + shift, bounds.b);
    let gap = d.dip(3);
    let blocked = control.l < art.r + gap
        && control.r > art.l - gap
        && control.t < art.b + gap
        && control.b > art.t - gap;
    #[cfg(test)]
    super::liquid_qa::media_control_paint(control, blocked);
    !blocked
}
// Preserve the privacy state when another lane expands. This is an indicator,
// never a click target, provider request, app identity claim, or speech signal.
fn header_privacy_color(d: &Data) -> Option<u32> {
    if d.privacy_fixture() != 0 {
        return Some(rgb(0xff9a4d));
    }
    #[cfg(feature = "gsmtc-media")]
    if d.privacy.enabled() {
        return match d.privacy.view() {
            super::privacy::View::Active(..) => Some(rgb(0xff9a4d)),
            super::privacy::View::Unavailable => Some(rgb(d.look.get().tint(0xb3b1c3))),
            _ => None,
        };
    }
    None
}
pub(super) const TOAST_DETAIL_LANE_MIN: i32 = 198;
const TOAST_TITLE: &str = "Скопировано в буфер обмена:";

/// Intermediate Home is a small independent layout on the current surface,
/// never a cached screenshot. Switch to the existing full scene only when its
/// principal first row and nav genuinely fit; the tests share this geometry.
pub(super) fn home_preview(d: &Data, g: super::liquid::FrameGeometry) -> bool {
    d.page.get() == Page::Home && page_preview(d, g)
}
/// Public native bodies whose destination layout is reflowed at the current shell
/// width. Privacy, clipboard, shared timer/music travellers and Home have distinct
/// disclosure/geometry contracts; never opt them in via a wildcard.
fn flowing_route(page: Page) -> bool {
    matches!(
        page,
        Page::Pc | Page::Tools | Page::Widgets | Page::Aurora | Page::Volume | Page::Power
    )
}
#[path = "route_flow.rs"]
mod route_flow;
use route_flow::RouteFlow;
fn route_flow(page: Page, g: super::liquid::FrameGeometry) -> Option<RouteFlow> {
    if !g.morph || !flowing_route(page) {
        return None;
    }
    RouteFlow::layout(
        g.panel.l,
        g.panel.r,
        g.panel.b - g.panel.t,
        g.target.r - g.target.l,
        g.target.b - g.target.t,
        matches!(page, Page::Volume | Page::Power),
    )
}
fn page_preview(d: &Data, g: super::liquid::FrameGeometry) -> bool {
    if !g.morph {
        return false;
    }
    let bottom = match d.page.get() {
        Page::Home => 306,
        Page::Pc | Page::Tools | Page::Widgets | Page::Aurora | Page::Volume | Page::Power => {
            return false;
        }
        Page::Clipboard => 225,
        #[cfg(feature = "gsmtc-media")]
        Page::Privacy => 209,
        #[cfg(test)]
        Page::PrivacyFixture => 208,
        Page::Timer => return false,
        #[cfg(feature = "gsmtc-media")]
        Page::Music => return false,
    };
    let target = d.shape(g.target, 1.).area;
    let w = target.r - target.l;
    let gate = page_gate(d, g);
    gate.opacity(scene::rect(
        d.dip(18),
        d.dip(59),
        w - d.dip(18),
        d.dip(d.fit_y(bottom)),
    )) < 224
}
fn page_gate(d: &Data, g: super::liquid::FrameGeometry) -> super::morph_text::Gate {
    let target = d.shape(g.target, 1.).area;
    let shape = d.shape(g.panel, g.progress);
    let w = target.r - target.l;
    super::morph_text::Gate {
        shape,
        offset: (shape.area.r - w).max(0),
        ramp: d.dip(12),
    }
}
// The decorative plate owns its whole fitted rectangle, not just whichever
// top edge happens to be in the expanding shell. Unlike the plate, the
// semantic metadata and transport retain their independent admission gates.
#[cfg(feature = "gsmtc-media")]
fn music_player_plate_ready(d: &Data, g: super::liquid::FrameGeometry, player: Rect) -> bool {
    !g.morph || page_gate(d, g).opacity(player) > 0
}
#[cfg(feature = "gsmtc-media")]
fn music_info_bounds(d: &Data, g: super::liquid::FrameGeometry) -> Rect {
    let width = g.target.r - g.target.l;
    let info = scene::media_info(width, d.media_layout.get());
    let bottom = if scene::media_wide_solo(width, d.media_layout.get()) {
        218
    } else {
        info.t + 52
    };
    scene::rect(
        d.dip(info.l - 2),
        d.dip(d.fit_y(info.t - 2)),
        d.dip(info.r + 2),
        d.dip(d.fit_y(bottom + 2)),
    )
}
#[cfg(feature = "gsmtc-media")]
fn lyrics_panel_bounds(d: &Data, g: super::liquid::FrameGeometry) -> Option<Rect> {
    let width = g.target.r - g.target.l;
    let r = scene::media_lyrics(width, d.media_layout.get())?;
    Some(scene::rect(
        d.dip(r.l - 2),
        d.dip(d.fit_y(r.t - 2)),
        d.dip(r.r + 2),
        d.dip(d.fit_y(r.b + 2)),
    ))
}
#[cfg(feature = "gsmtc-media")]
fn lyrics_panel_ready(d: &Data, g: super::liquid::FrameGeometry) -> bool {
    let gate = page_gate(d, g);
    lyrics_panel_bounds(d, g).is_some_and(|bounds| {
        gate.opacity(bounds) > 0
            && travelling_cover(d, g)
                .is_none_or(|art| !rects_near(translated(bounds, gate.offset), art, d.dip(6)))
    })
}
#[cfg(feature = "gsmtc-media")]
fn music_info_ready(d: &Data, g: super::liquid::FrameGeometry) -> bool {
    use crate::island_media_center::MediaLayout;
    if d.media_layout.get() == MediaLayout::LyricsOnly {
        return false;
    }
    let gate = page_gate(d, g);
    let bounds = music_info_bounds(d, g);
    gate.opacity(bounds) > 0
        && travelling_cover(d, g).is_none_or(|art| {
            let current = translated(bounds, gate.offset);
            let dest = scene::media_cover(g.target.r - g.target.l, d.media_layout.get());
            let nominal = d
                .dip(dest.r - dest.l - 2)
                .min(d.dip(d.fit_y(dest.b - 1) - d.fit_y(dest.t + 1)));
            let title_y = current.t + d.dip(18);
            // The p=.50 Split frame used to land text far below the travelling
            // thumbnail just because the text fit. Retain the moving pair until
            // their actual rows, cover size and spacing read as a single object.
            !rects_near(current, art, d.dip(6))
                && art.b - art.t >= nominal * 2 / 3
                && title_y >= art.t
                && title_y <= art.b
                && (art.t - d.dip(d.fit_y(dest.t))).abs() <= d.dip(36)
        })
}
struct PcMeters {
    is_live: bool,
    cpu: Option<u32>, // hundredths of one percent, same as PcNumbers
    memory: Option<(u64, u64)>,
}
fn pc_meters(d: &Data, n: crate::island_model::PcNumbers) -> PcMeters {
    // A reference-owned PC fixture is distinct from the reference Home demo.
    // The actual product uses the already-authorized/rate-limited live source.
    #[cfg(test)]
    let live = if d.reference_clock.get().is_some() {
        None
    } else {
        Some(d.home_load())
    };
    #[cfg(not(test))]
    let live = Some(d.home_load());
    let is_live = live.is_some();
    let cpu = match live {
        Some(sample) => sample.cpu.map(|v| v * 10),
        None => n.cpu,
    }
    .filter(|v| *v <= 10_000);
    let memory = match live {
        Some(sample) => sample.memory,
        None => n.memory.and_then(|m| {
            m.physical_total_bytes
                .checked_sub(m.physical_available_bytes)
                .map(|used| (used, m.physical_total_bytes))
        }),
    }
    .filter(|(used, total)| *total != 0 && used <= total);
    PcMeters {
        is_live,
        cpu,
        memory,
    }
}
fn meter_summary(cpu: Option<String>, memory: Option<(u64, u64)>) -> String {
    let ram = memory.and_then(|(used, total)| {
        (total > 0 && used <= total)
            .then(|| format!("RAM {}%", (used as u128 * 100 / total as u128) as u32))
    });
    match (cpu, ram) {
        (Some(a), Some(b)) => format!("{a}  ·  {b}"),
        (Some(a), None) | (None, Some(a)) => a,
        (None, None) => "Нет свежих данных".to_owned(),
    }
}
#[cfg(all(test, feature = "gsmtc-media"))]
fn pc_anchor_summary(d: &Data) -> String {
    let n = match &*d.pc_view.borrow() {
        super::pc::View::Ready(r) => r.numbers,
        _ => Default::default(),
    };
    let values = pc_meters(d, n);
    meter_summary(
        values
            .cpu
            .map(|v| format!("CPU {:.1}%", v as f64 / 100.).replace('.', ",")),
        values.memory,
    )
}
fn material_surface(look: super::look::Look, hc: bool, dark: u32, pure: u32, system: i32) -> u32 {
    if hc {
        return unsafe { GetSysColor(system) };
    }
    if look.theme == 4 {
        return rgb(look.tint(pure));
    }
    if dark <= 0x656974 {
        match look.theme {
            1 => blend(rgb(dark), rgb(0x18181c), 25),
            2 => blend(rgb(dark), rgb(0x16343d), 24),
            3 => blend(rgb(dark), rgb(0x442134), 24),
            _ => rgb(dark),
        }
    } else {
        rgb(dark)
    }
}
// The passive projection and the settled painter use the same material
// primitives. No HWND events, eligibility checks or settings are owned here.
fn paint_box(dc: Raw, dpi: i32, r: Rect, rad: i32, color: u32, line: u32, hc: bool) {
    let dp = |v| (v * dpi + 48) / 96;
    let (radius, unit) = (dp(rad), dp(1));
    if !hc && glass::panel(dc, r, radius as f32, color, line, unit.max(1) as f32) {
        return;
    }
    rounded(dc, r, dp(2 * rad), line);
    rounded(dc, inset(r, unit.max(1)), dp(2 * rad - 2), color);
}
#[allow(clippy::too_many_arguments)]
fn paint_wash(dc: Raw, dpi: i32, r: Rect, rad: i32, top: u32, foot: u32, ink: u32, hc: bool) {
    let dp = |v| (v * dpi + 48) / 96;
    let radius = dp(rad);
    if hc {
        paint_box(dc, dpi, r, rad, top, ink, true);
    } else if !glass::wash(dc, r, radius as f32, top, foot) {
        rounded(dc, r, dp(2 * rad), foot);
    }
}
#[derive(Clone, Copy)]
struct PassiveStyle {
    dpi: i32,
    hc: bool,
    pure: bool,
    card: u32,
    panel: u32,
    tile: u32,
    edge: u32,
    accent: u32,
    active: u32,
    ink: u32,
    low: u32,
}
impl PassiveStyle {
    fn new(look: super::look::Look, dpi: i32, hc: bool) -> Self {
        let surface = |dark, pure, system| material_surface(look, hc, dark, pure, system);
        let theme = |v, system| {
            if hc {
                unsafe { GetSysColor(system) }
            } else {
                rgb(look.tint(v))
            }
        };
        let card = surface(0x1b1e2d, 0x25223a, 5);
        Self {
            dpi,
            hc,
            pure: look.theme == 4,
            card,
            panel: surface(0x11121a, 0x151025, 5),
            tile: surface(0x20232e, 0x28243d, 5),
            edge: surface(0x494b54, 0x514c68, 8),
            accent: theme(0xd2a8ff, 8),
            active: blend(card, theme(0x65429b, 5), 40),
            ink: surface(0xf3f2fa, 0xfcfbff, 8),
            low: surface(0xb3b1c3, 0xd3c8f5, 8),
        }
    }
    fn plate(self, dc: Raw, r: Rect, selected: bool, tab: bool) {
        if selected {
            let face = if self.pure && !self.hc {
                blend(self.panel, self.accent, 16)
            } else {
                self.active
            };
            let edge = if tab {
                blend(self.edge, self.accent, 80)
            } else {
                self.accent
            };
            paint_box(dc, self.dpi, r, 12, face, edge, self.hc);
        } else if !tab {
            if self.hc {
                paint_box(dc, self.dpi, r, 12, self.tile, self.edge, true);
            } else {
                paint_wash(dc, self.dpi, r, 12, self.card, self.panel, self.ink, false);
            }
        }
    }
}
// The compact model contains no preview values, identifiers or executable names.
#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetTickCount64() -> u64;
}
pub(super) fn visible_game(d: &Data) -> Option<super::gaming_snapshot::View> {
    d.live_gaming
        .get()
        .and_then(|s| d.cue_projection(s, unsafe { GetTickCount64() }))
        .map(|v| v.0)
        .filter(|v| !v.hide_owned)
}
fn paint_game_tile(d: &Data, dc: Raw, x: i32, y: i32, size: i32) -> bool {
    d.game_tile.try_borrow().ok().is_some_and(|tile| {
        tile.as_ref().is_some_and(|t| {
            t.remaining(super::gaming_snapshot::now()).is_some()
                && glass::game_tile(dc, &t.pbgra, x, y, size)
        })
    })
}
// Present-call FPS, never Displayed FPS. Wide profile cells spell out the
// source; narrow cells and the legacy single-line lane retain the P- prefix.
fn present_unit(width_dip: i32) -> &'static str {
    if width_dip >= 65 {
        "Present FPS"
    } else {
        "P-FPS"
    }
}
fn live_game_caption(seconds: u32, fps: Option<u16>) -> String {
    match fps {
        Some(n) => format!("{} {}", (u32::from(n) + 5) / 10, present_unit(35)),
        None if seconds >= 86_400 => format!("{} д", seconds / 86_400),
        None if seconds >= 3_600 => format!("{}:{:02} ч", seconds / 3_600, (seconds / 60) % 60),
        None => format!("{:02}:{:02}", seconds / 60, seconds % 60),
    }
}
fn event_label(kind: u8) -> (&'static str, u32) {
    match kind {
        1 => ("Спад", 0xf4b364),
        2 => ("Норма", 0x8fe6ae),
        3 => ("Ритм", 0xf4b364),
        _ => ("Игра", 0xbda2ff),
    }
}
fn live_game_lanes(c: Rect, hc: bool) -> (i32, i32, i32) {
    let left = c.l + if c.r - c.l >= 88 && !hc { 38 } else { 5 };
    (left, left + 47, c.r - 10)
}
#[cfg(test)]
mod gaming_live_tests {
    use super::*;
    #[test]
    fn no_fabricated_fps_on_loss_or_stale() {
        assert_eq!(live_game_caption(354, None), "05:54");
        assert_eq!(live_game_caption(4169, None), "1:09 ч");
        for (x, expected) in [
            (0, "0 P-FPS"),
            (90, "9 P-FPS"),
            (990, "99 P-FPS"),
            (9990, "999 P-FPS"),
            (65534, "6553 P-FPS"),
        ] {
            assert_eq!(live_game_caption(354, Some(x)), expected);
        }
        // Source timestamp expiry (incl. 6s legacy context and 2s detail) covered by mixed-version wire tests.
    }
    #[test]
    fn digit_width_never_changes_anchor_or_reserves_another_lane() {
        let dc = unsafe { CreateCompatibleDC(null_mut()) };
        assert!(!dc.is_null());
        for dpi in [96, 120, 144, 192] {
            let dp = |v: i32| (v * dpi + 48) / 96;
            let f = super::super::typography::make_font(dp(13), 600);
            assert!(!f.is_null());
            let old = unsafe { SelectObject(dc, f) };
            assert!(!old.is_null() && old as isize != -1);
            for width in [340, 388, 480, 604] {
                for hc in [false, true] {
                    let c = scene::pill(width, scene::COMPACT_W);
                    let (left, start, end) = live_game_lanes(c, hc);
                    assert!(start > left && end - start >= 80);
                    for digits in ["9", "99", "999", "6553", "05:54"] {
                        let available = if digits.contains(':') {
                            end - start
                        } else {
                            end - 39 - start
                        };
                        let mut size = Extent { x: 0, y: 0 };
                        let words = wide(digits);
                        assert_ne!(
                            unsafe {
                                GetTextExtentPoint32W(
                                    dc,
                                    words.as_ptr(),
                                    (words.len() - 1) as i32,
                                    &mut size,
                                )
                            },
                            0
                        );
                        let width = numeric_run(dc, digits).map_or(size.x, |n| n.width);
                        assert!(
                            width > 0 && width <= dp(available),
                            "real GDI fit: {digits} @ {dpi}"
                        );
                    }
                }
            }
            unsafe {
                SelectObject(dc, old);
                DeleteObject(f);
            }
            // Measure actual selected typeface at each production font size.
            // Profile cell has 1 DIP inset on either side; legacy has 37 DIP.
            for (slot, px, available) in [(46, 10, 44), (65, 10, 63), (37, 11, 37)] {
                let font = super::super::typography::make_font(dp(px), 500);
                assert!(!font.is_null());
                let prev = unsafe { SelectObject(dc, font) };
                assert!(!prev.is_null() && prev as isize != -1);
                let mut size = Extent { x: 0, y: 0 };
                let words = wide(present_unit(slot));
                assert_ne!(
                    unsafe {
                        GetTextExtentPoint32W(
                            dc,
                            words.as_ptr(),
                            (words.len() - 1) as i32,
                            &mut size,
                        )
                    },
                    0
                );
                assert!(
                    size.x > 0 && size.x <= dp(available),
                    "Present unit @ {dpi} / {slot}: {}",
                    size.x
                );
                unsafe {
                    SelectObject(dc, prev);
                    DeleteObject(font);
                }
            }
        }
        unsafe {
            DeleteDC(dc);
        }
    }
}
fn draw_scene_parts(dc: Raw, area: Rect, d: &Data, draw_contour: bool) {
    d.wave_shown.set(false); // set again below when this frame draws the wave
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
    // Keep the material neutral even in Sakura; accent only interaction and local reflection.
    // Pure still uses its existing light color transformation, high contrast uses OS colors.
    let surface = |dark, pure, system| material_surface(look, hc, dark, pure, system);
    let style = PassiveStyle::new(look, dpi, hc);
    let ground = surface(0x09090e, 0x080a13, 5);
    let panel = style.panel;
    let card = style.card;
    let rail = surface(0x383a40, 0x37364b, 5);
    let tile = style.tile;
    let edge = style.edge;
    let outer = surface(0x656974, 0x8f77b2, 8);
    let ink = style.ink;
    let low = style.low;
    let accent = style.accent;
    // Pure is light, so do not run the high-luminance green through a hue shift.
    let metric_ink = |c: u32| {
        if look.theme == 4 && !hc {
            rgb(if c == 0x4be08d || c == 0x25b5d6 {
                0x126057
            } else {
                0x6840a5
            })
        } else {
            theme(c, 13)
        }
    };
    let active = style.active;
    let box_ = |r, radius, color, line| paint_box(dc, dpi, r, radius, color, line, hc);
    let wash = |r, radius, top, foot| paint_wash(dc, dpi, r, radius, top, foot, ink, hc);
    let txt = |s: &str, l, t, r, b, sz, bold, c| {
        if r > l && b > t {
            label(dc, s, rect(l, t, r, b), dp(sz), bold, c)
        }
    };
    let icon = |i, x, y, s, c| stroke_icon(dc, i, dp(x), dp(d.fit_y(y)), dp(s), c);
    let open = h > scene::COMPACT_H + 3 && d.frame.get().is_none_or(|g| !g.compact());
    if !open {
        let layout = d.compact_layout(w);
        let compact_ground = if hc || look.theme == 4 {
            ground
        } else {
            rgb(match look.theme {
                1 => 0x101014,
                2 => 0x09151b,
                3 => 0x1b1019,
                _ => 0x09090e,
            })
        };
        // One projection/time per frame: draw all private fields from the same
        // source expiry boundary. Nothing escapes the current paint call.
        let game = visible_game(d);
        let compact_accent = if hc {
            ink
        } else if look.theme != 4
            && let Some(view) = game.as_ref()
        {
            let semantic = if let Some(alert) = view.alert {
                event_label(alert.kind).1
            } else if let Some(pressure) = view.pressure {
                if matches!(pressure.kind, 2 | 4) {
                    0x78d5ba
                } else {
                    0xf3b772
                }
            } else if view.cue.is_some_and(|c| c.phase != 2) {
                0x78d5ba
            } else {
                0xab91ea
            };
            theme(semantic, 8)
        } else {
            rgb(match look.theme {
                1 => 0xaea4c3,
                2 => 0x69d9e5,
                3 => 0xee8fca,
                4 => 0x5e5091,
                _ => 0x9475ef,
            })
        };
        let rim = if hc {
            ink
        } else {
            blend(compact_accent, compact_ground, 44)
        };
        fill(dc, area, compact_ground);
        for (i, slot) in super::liquid::parts(layout).into_iter().enumerate() {
            let Some(part) = slot else { continue };
            let bounds = rect(part.l, part.t, part.r, part.b);
            box_(bounds, (part.b - part.t) / 2, compact_ground, rim);
            if !hc && look.theme != 4 {
                // A small, low-alpha reflection confined to the actual capsule.
                let (u, power) = d.magnet.get().focus(i);
                if power > 0.01 {
                    let cx = part.l + ((part.r - part.l) as f32 * u) as i32;
                    glass::ambient(
                        dc,
                        rect(
                            (cx - 54).max(part.l + 2),
                            part.t + 1,
                            (cx + 54).min(part.r - 2),
                            part.b - 2,
                        ),
                        compact_accent,
                        (power * 56.) as u32,
                    );
                }
                glass::reflection(
                    dc,
                    bounds,
                    dp(1).max(1) as f32,
                    0.3 + (u - 0.3) * power,
                    blend(compact_accent, ink, 25),
                );
            }
        }
        let c = layout.core;
        if c.r - c.l >= 88 && !hc {
            let (x, y, size) = (dp(c.l + 12), dp((c.t + c.b) / 2 - 10), dp(20));
            if game.is_none() || !paint_game_tile(d, dc, x, y, size) {
                let _ = glass::mark(dc, x, y, size);
            }
        }
        if let Some(cue) = game.and_then(|v| v.cue) {
            let (left, _, end) = live_game_lanes(c, hc);
            let tint = if hc {
                ink
            } else {
                theme(if cue.phase == 2 { 0xb59af7 } else { 0x71d7bb }, 8)
            };
            let title = if cue.catalogue == 1 {
                "VALORANT"
            } else if cue.phase == 2 {
                "Игра обнаружена"
            } else {
                "Игровая сессия"
            };
            let sub = match (cue.phase, cue.mode) {
                (2, 1) => "Режим включён",
                (2, _) => "Начало сессии",
                _ => "Сессия завершена",
            };
            let mid = (c.t + c.b) / 2;
            txt(title, left, c.t + 2, end, mid + 1, 12, 650, ink);
            txt(sub, left, mid, end, c.b - 1, 10, 500, tint);
        } else if let Some(m) = game.filter(|v| v.alert.is_none()).and_then(|v| v.pressure) {
            let (left, _, end) = live_game_lanes(c, hc);
            let name = if m.kind <= 2 {
                "VRAM платы"
            } else {
                "Память ПК"
            };
            let recovered = matches!(m.kind, 2 | 4);
            let sub = format!(
                "{} · {}%",
                if recovered {
                    "Снизилось"
                } else {
                    "Заполнено"
                },
                (m.used * 100 + m.total / 2) / m.total
            );
            let tint = if hc {
                ink
            } else {
                theme(if recovered { 0x71d7bb } else { 0xffbf79 }, 8)
            };
            let mid = (c.t + c.b) / 2;
            txt(name, left, c.t + 2, end, mid + 1, 12, 650, ink);
            txt(&sub, left, mid, end, c.b - 1, 10, 550, tint);
        } else if let Some(v) = game.filter(|v| v.priority != 0 && v.alert.is_none()) {
            let left = c.l + if c.r - c.l >= 88 && !hc { 37 } else { 5 };
            let right = c.r - 6;
            let mid = (c.t + c.b) / 2;
            let ids = [v.priority & 7, (v.priority >> 3) & 7, (v.priority >> 6) & 7];
            let slots = ids
                .iter()
                .take_while(|id| **id != 0)
                .count()
                .min(((right - left) / 46).clamp(1, 3) as usize);
            let width = (right - left) / slots as i32;
            for (i, id) in ids.iter().take(slots).enumerate() {
                let (title, value) = match *id {
                    1 => (
                        present_unit(width),
                        v.fps10.map(|n| ((u32::from(n) + 5) / 10).to_string()),
                    ),
                    2 => (
                        "мс/кадр",
                        v.mean100.map(|n| {
                            if n < 10000 {
                                format!("{:.1}", n as f64 / 100.)
                            } else {
                                ((n + 50) / 100).to_string()
                            }
                        }),
                    ),
                    3 => ("сессия", Some(live_game_caption(v.seconds, None))),
                    4 => {
                        let t = d.clock();
                        ("часы", Some(format!("{:02}:{:02}", t[4], t[5])))
                    }
                    5 => (
                        "GPU °C",
                        v.board.and_then(|b| b.temp).map(|c| c.to_string()),
                    ),
                    6 => ("GPU %", v.board.and_then(|b| b.busy).map(|n| n.to_string())),
                    7 => (
                        "VRAM %",
                        v.board
                            .and_then(|b| b.vram)
                            .map(|(u, t)| ((u * 100 + t / 2) / t).to_string()),
                    ),
                    _ => continue,
                };
                let x = left + (i as i32) * width;
                // Fixed-width graphic slots: figures lead, the unit stays in its own
                // baseline. Never animate between measured values or resize with digits.
                let short_value = value.as_deref().unwrap_or("—");
                let weight = if i == 0 { 680 } else { 600 };
                label_center(
                    dc,
                    short_value,
                    rect(x + 1, c.t + 1, x + width - 1, mid + 5),
                    dp(if short_value.chars().count() > 5 {
                        12
                    } else {
                        15
                    }),
                    weight,
                    ink,
                );
                label_center(
                    dc,
                    title,
                    rect(x + 1, mid + 2, x + width - 1, c.b - 1),
                    dp(10),
                    500,
                    if i == 0 && !hc {
                        blend(low, compact_accent, 30)
                    } else {
                        low
                    },
                );
                if i > 0 {
                    rounded(dc, rect(x, mid - 1, x + 1, mid + 2), 1, low);
                }
            }
        } else if let Some(sample) = game {
            let value = live_game_caption(sample.seconds, sample.fps10);
            let (left, start, end) = live_game_lanes(c, hc);
            let (caption, color) = event_label(sample.alert.map_or(0, |a| a.kind));
            label(
                dc,
                caption,
                rect(left, c.t, start - 1, c.b),
                dp(12),
                600,
                if hc || sample.alert.is_none() {
                    ink
                } else {
                    theme(color, 8)
                },
            );
            if let Some((number, unit)) = value.rsplit_once(' ') {
                // Leave the previous time-only geometry untouched on no-data fallback.
                let unit_w = if sample.fps10.is_some() { 37 } else { 25 };
                label_right(
                    dc,
                    number,
                    rect(start, c.t, end - unit_w - 2, c.b),
                    dp(13),
                    600,
                    ink,
                );
                label_right(
                    dc,
                    unit,
                    rect(end - unit_w, c.t, end, c.b),
                    dp(11),
                    500,
                    ink,
                );
            } else {
                label_right(dc, &value, rect(start, c.t, end, c.b), dp(13), 600, ink);
            }
        } else {
            let caption = super::clock_caption(d.clock());
            label_center(
                dc,
                &caption,
                rect(
                    c.l + if c.r - c.l >= 88 && !hc { 38 } else { 5 },
                    c.t,
                    c.r - 9,
                    c.b,
                ),
                dp(13),
                600,
                ink,
            );
        }
        #[cfg(feature = "gsmtc-media")]
        if let Some(m) = layout.media
            && d.track_pill()
        {
            let v = d.media_view.borrow();
            let mw = m.r - m.l;
            if hc
                || !track_art(d).is_some_and(|a| {
                    a.draw(dc, dp(m.l + 11), dp(d.fit_y((m.t + m.b) / 2 - 8)), dp(16))
                })
            {
                icon(
                    Icon::Music,
                    m.l + 11,
                    (m.t + m.b) / 2 - 8,
                    16,
                    theme(0xb5a2ff, 8),
                );
            }
            let action = v
                .actions()
                .find(|a| matches!(a, Action::Play | Action::Pause));
            let show_wave = mw >= 190 && d.playing();
            let reserve = if show_wave {
                58
            } else if mw >= 104 {
                35
            } else {
                7
            };
            if mw >= 85 {
                txt(&v.title, m.l + 35, m.t, m.r - reserve, m.b, 12, 600, ink);
            }
            if show_wave {
                let values = d.wave_values();
                for i in 0..5 {
                    let half = ((values.get(i).copied().unwrap_or(0.).clamp(0., 1.).sqrt() * 9.)
                        as i32)
                        .max(1);
                    let x = m.r - 36 - i as i32 * 4;
                    rounded(
                        dc,
                        rect(x, (m.t + m.b) / 2 - half, x + 3, (m.t + m.b) / 2 + half),
                        dp(3),
                        blend(accent, ink, 25),
                    );
                }
                d.arm_wave();
            }
            if mw >= 104 {
                let play = scene::pill_action(m);
                let text = if action == Some(Action::Pause) {
                    "Ⅱ"
                } else {
                    "▶"
                };
                label_center(
                    dc,
                    text,
                    rect(play.l, play.t, play.r, play.b),
                    dp(13),
                    600,
                    if action.is_some() { ink } else { low },
                );
            }
        }
        if let Some(a) = layout.activity
            && d.compact_activity_widths().1 != 0
        {
            let f = d.focus.get();
            #[cfg(test)]
            let shown_privacy = if d.privacy_fixture() != 0 {
                let mut a = a;
                if a.r - a.l >= 175 && f != Focus::Idle {
                    let remaining = f.remaining(Instant::now()).unwrap_or_default();
                    let stamp = format!("{:02}:{:02}", remaining / 60, remaining % 60);
                    let cy = (a.t + a.b) / 2;
                    rounded(
                        dc,
                        rect(a.r - 68, cy - 13, a.r - 5, cy + 13),
                        dp(23),
                        active,
                    );
                    label_center(
                        dc,
                        &stamp,
                        rect(a.r - 68, cy - 13, a.r - 5, cy + 13),
                        dp(13),
                        600,
                        ink,
                    );
                    a.r -= 68;
                }
                let telegram = d.privacy_fixture() == 2;
                let identity = if telegram {
                    "Telegram"
                } else if d.privacy_fixture() == 3 {
                    "Discord +1"
                } else {
                    "Discord"
                };
                let brand = rgb(if telegram { 0x26a5e4 } else { 0x5865f2 });
                box_(rect(a.l + 6, 6, a.l + 30, 30), 10, brand, brand);
                let _ = glass::fixture_app_mark(dc, telegram, dp(a.l + 10), dp(10), dp(16));
                rounded(dc, rect(a.r - 13, 12, a.r - 5, 20), dp(8), rgb(0xff9a4d));
                if a.r - a.l >= 100 {
                    txt(identity, a.l + 37, 2, a.r - 20, 19, 12, 600, ink);
                    let detail = if f == Focus::Idle {
                        "Демо · микрофон"
                    } else {
                        "Демо · микр."
                    };
                    txt(detail, a.l + 37, 18, a.r - 15, a.b, 10, 400, low);
                }
                true
            } else {
                false
            };
            #[cfg(not(test))]
            let shown_privacy = false;
            #[cfg(feature = "gsmtc-media")]
            let shown_privacy = shown_privacy || {
                let view = d.privacy.view();
                let unknown =
                    d.privacy.enabled() && matches!(view, super::privacy::View::Unavailable);
                if let Some(first) = view.name().or(if unknown {
                    Some("Нет данных")
                } else {
                    None
                }) {
                    let mut right = a.r;
                    if a.r - a.l >= 175 && f != Focus::Idle {
                        let sec = f.remaining(Instant::now()).unwrap_or_default();
                        let band = rect(a.r - 68, a.t + 5, a.r - 5, a.b - 5);
                        rounded(dc, band, dp(23), active);
                        label_center(
                            dc,
                            &format!("{:02}:{:02}", sec / 60, sec % 60),
                            band,
                            dp(13),
                            600,
                            ink,
                        );
                        right -= 68;
                    }
                    icon(Icon::Shield, a.l + 8, (a.t + a.b) / 2 - 8, 16, accent);
                    rounded(
                        dc,
                        rect(right - 13, a.t + 13, right - 5, a.t + 21),
                        dp(8),
                        if unknown { low } else { rgb(0xff9a4d) },
                    );
                    if right - a.l >= 90 {
                        txt(first, a.l + 29, a.t, right - 17, a.t + 19, 12, 600, ink);
                        let detail = if unknown {
                            "Источник недоступен".into()
                        } else {
                            format!("Микрофон · {}", view.count())
                        };
                        txt(&detail, a.l + 29, a.t + 16, right - 14, a.b, 10, 400, low);
                    }
                    true
                } else {
                    false
                }
            };
            if !shown_privacy {
                let feedback = d.clipboard_feedback();
                // The right lane derives its size from a fixed visual token, never
                // from clipboard content. Only an explicit current-session toast
                // can carry text/thumbnail; earlier privacy and timer priorities win.
                let detailed =
                    if f == Focus::Idle && a.r - a.l >= TOAST_DETAIL_LANE_MIN && a.b - a.t >= 30 {
                        if let Ok(v) = d.clipboard.try_borrow() {
                            if let Some(t) = v
                                .toast()
                                .filter(|t| t.detailed && Some(t.stamp) == feedback)
                            {
                                use crate::island_model::clipboard::{THUMB_SIDE, ToastKind};
                                let image_ok = !hc
                                    && t.thumbnail.as_ref().is_some_and(|thumb| {
                                        glass::picture(
                                            dc,
                                            thumb.pixels(),
                                            THUMB_SIDE as i32,
                                            dp(a.l + 6),
                                            dp((a.t + a.b) / 2 - 12),
                                            dp(24),
                                        )
                                    });
                                if !image_ok {
                                    icon(Icon::Note, a.l + 10, (a.t + a.b) / 2 - 8, 16, ink);
                                }
                                let l = a.l + 34;
                                let r = a.r - 7;
                                txt(TOAST_TITLE, l, a.t + 1, r, a.t + 16, 9, 600, low);
                                let caption = match t.stamp.kind {
                                    ToastKind::Image => "Изображение",
                                    ToastKind::Text => t.text.as_deref().unwrap_or("Текст"),
                                    ToastKind::Link => t.text.as_deref().unwrap_or("Ссылка"),
                                };
                                txt(caption, l, a.t + 15, r, a.b - 1, 11, 600, ink);
                                true
                            } else {
                                false
                            }
                        } else {
                            false
                        }
                    } else {
                        false
                    };
                if !detailed {
                    let (glyph, caption) = match f {
                        Focus::Running(_) | Focus::Paused(_) => {
                            let t = f.remaining(Instant::now()).unwrap_or_default();
                            (Icon::Clock, format!("{:02}:{:02}", t / 60, t % 60))
                        }
                        Focus::Done => (Icon::Clock, "Готово".into()),
                        Focus::Idle => (
                            Icon::Note,
                            if feedback.is_some() {
                                "Скопировано".into()
                            } else {
                                "".into()
                            },
                        ),
                    };
                    icon(
                        glyph,
                        a.l + 11,
                        (a.t + a.b) / 2 - 8,
                        16,
                        if f != Focus::Idle {
                            theme(0xc4a1ff, 8)
                        } else {
                            ink
                        },
                    );
                    if a.r - a.l >= 72 {
                        txt(&caption, a.l + 34, a.t, a.r - 9, a.b, 12, 600, ink);
                    }
                }
            }
        }
        if draw_contour {
            draw_border(dc, area, d, Instant::now());
        }
        return;
    }
    // Outside the shapes only the smooth edge survives, so it starts from the rim colour.
    fill(dc, area, if hc || d.flat.get() { ground } else { outer });
    let pill = scene::pill(w, scene::COMPACT_W.min((w - 80).max(1)));
    let page = d.page.get();
    let now = Instant::now();
    let transforming = d.frame.get().is_some_and(|g| g.morph);
    // Moving surface keeps one exact silhouette, header and optional contour. Before
    // content reveal, avoid constructing a full GDI+ material that will be discarded.
    let shell = rect(0, 0, w, h);
    let shell_color = if open {
        panel
    } else {
        surface(0x121318, 0x151226, 5)
    };
    let shell_radius = 20.min(h / 2);
    if transforming {
        fill(dc, area, shell_color);
        if !hc {
            let _ = glass::moving_panel_body(
                dc,
                shell,
                dp(shell_radius) as f32,
                shell_color,
                blend(outer, panel, 24),
                dp(1).max(1) as f32,
            );
        }
    } else {
        box_(shell, shell_radius, shell_color, blend(outer, panel, 24));
    }
    if open && !hc && look.theme != 4 {
        let l = d.living.get();
        let (primary, secondary) = match page {
            Page::Home => (0x7453de, 0x3387d4),
            Page::Pc => (0x25b5d6, 0x8d70db),
            Page::Aurora => (0xbd8aff, 0x6aafff),
            Page::Tools => (0x7664d9, 0x439caa),
            Page::Widgets => (0x487dcf, 0x4bb3c4),
            Page::Timer => (0xbf77da, 0x6c72d9),
            #[cfg(feature = "gsmtc-media")]
            Page::Music => (track_art(d).map_or(0x8662ed, |a| a.tint), 0x3979c8),
            #[cfg(feature = "gsmtc-media")]
            Page::Privacy => (0x6d7dba, 0x835cb7),
            #[cfg(test)]
            Page::PrivacyFixture => (0x6d7dba, 0x835cb7),
            _ => (0x636ba7, 0x457dba),
        };
        let (primary, secondary) = if l.preset == 1 {
            (0x566c9a, 0x477ea5)
        } else {
            (primary, secondary)
        };
        let b = d.behavior.get();
        let (primary, secondary) = if b.enabled(true) && !l.energy {
            #[cfg(feature = "gsmtc-media")]
            let album = if b.border == 14 {
                track_art(d).map(|a| a.tint)
            } else {
                None
            };
            #[cfg(not(feature = "gsmtc-media"))]
            let album = None;
            let a = b.color_context(0.12, 0., album).0;
            let z = b.color_context(0.6, 0., album).0;
            (blend(primary, a, 28), blend(secondary, z, 18))
        } else {
            (primary, secondary)
        };
        let t = d.ambient_phase(now) * std::f32::consts::TAU;
        let drift = (t.sin() * 25.) as i32;
        let drift2 = ((t * 2.).cos() * 17.) as i32;
        // Broad, feathered pools leave a genuinely neutral dark field between them.
        // Privacy is deliberately quieter: the orange source indicator is the focal point.
        let quiet = match page {
            #[cfg(feature = "gsmtc-media")]
            Page::Privacy => 0.55,
            #[cfg(test)]
            Page::PrivacyFixture => 0.55,
            Page::Clipboard => 0.55,
            _ => 1.12,
        };
        let a = (quiet * l.ambient as f32 * (1.04 + 0.14 * t.sin())).round() as u32;
        let b = (quiet * l.ambient as f32 * (0.70 + 0.12 * (t * 2.).cos())).round() as u32;
        if l.ambient != 0 {
            glass::ambient(
                dc,
                rect(2 + drift.max(0), 2, w * 3 / 4 + drift.min(0), h * 3 / 5),
                theme(primary, 8),
                a,
            );
            glass::ambient(
                dc,
                rect(w * 2 / 5, (h / 3 + drift2).max(3), w - 2, h - 3),
                theme(secondary, 8),
                b,
            );
        }
        if !transforming && d.cursor_allowed() {
            let ((x, y, level), _) = d.cursor_glow.get().sample(now);
            if level > 0.001 {
                let radius = dp(124);
                let cx = x.round() as i32;
                let cy = y.round() as i32;
                let local = scene::rect(
                    (cx - radius).max(2),
                    (cy - radius).max(2),
                    (cx + radius).min(area.r - 2),
                    (cy + radius).min(area.b - 2),
                );
                glass::ambient(
                    dc,
                    local,
                    theme(primary, 8),
                    (quiet * level * l.cursor as f32 * 0.70).min(42.) as u32,
                );
            }
        }
        let crown = 0.27;
        glass::reflection(
            dc,
            rect(0, 0, w, h),
            dp(1).max(1) as f32,
            crown,
            blend(accent, ink, 52),
        );
    }
    if draw_contour {
        draw_border(dc, area, d, now);
    }
    // The large page's rails and labels must never creep out from underneath
    // the small Home scene. The presented overlay has its own measured rows.
    if !draw_contour && d.frame.get().is_some_and(|g| page_preview(d, g)) {
        return;
    }
    let primary_crown = |r: Rect, radius: i32, color: u32| {
        let living = d.living.get();
        if hc || look.theme == 4 || living.energy || living.inner == 0 {
            return;
        }
        let ((x, y, level), _) = d.cursor_glow.get().sample(now);
        let hover = if !transforming
            && d.cursor_allowed()
            && x >= r.l as f32
            && x < r.r as f32
            && y >= r.t as f32
            && y < r.b as f32
        {
            level * (1. - ((y - r.t as f32) / ((r.b - r.t) as f32 * 0.7).max(1.)).clamp(0., 1.))
        } else {
            0.
        };
        let peak = ((67. + 22. * hover) * living.inner as f32 / 48.)
            .round()
            .min(98.) as u32;
        glass::card_crown(dc, r, dp(radius) as f32, dp(1).max(1) as f32, color, peak);
    };
    let page_entry_accent = |r: Rect, color: u32, available: bool| {
        if !available || transforming || hc || look.theme == 4 {
            return;
        }
        let Some(position) = d.tab_position(now) else {
            return;
        };
        let Some(index) = Page::TABS.iter().position(|p| *p == page) else {
            return;
        };
        let delta = (position - index as f32).clamp(-1., 1.);
        let amount = delta.abs();
        if amount < 0.01 {
            return;
        }
        let center = (r.l + r.r) / 2 + (delta * (r.r - r.l) as f32 * 0.20) as i32;
        let half = (r.r - r.l) / 3;
        let band = scene::rect(
            (center - half).max(r.l + 2),
            r.t + 2,
            (center + half).min(r.r - 2),
            r.t + (r.b - r.t) * 2 / 3,
        );
        glass::ambient(dc, band, color, (amount * 28.).round() as u32);
    };
    let time = d.clock();
    let f = d.focus.get();
    let at = |x: i32, y: i32| glass::PointF {
        x: dp(x) as f32,
        y: dp(d.fit_y(y)) as f32,
    };
    let lift = |c: u32, on: bool| {
        if on && !hc {
            blend(c, ink, 5 + (d.light_phase(Instant::now()) * 10.) as u32)
        } else {
            c
        }
    };
    let header = super::clock_caption(time);
    #[cfg(feature = "gsmtc-media")]
    let symbol = |act: Action, cx: i32, cy: i32, half: i32, color: u32| {
        transport_glyph(dc, act, dp(cx), dp(d.fit_y(cy)), dp(half), color)
    };
    // Expanded header also preserves the permanent core clock.
    if !transforming {
        if hc || !glass::mark(dc, dp(pill.l + 6), dp(d.fit_y(8)), dp(24)) {
            icon(Icon::Clock, pill.l + 8, 11, 18, theme(0xd2a8ff, 8));
        }
        label_center(
            dc,
            &header,
            rect(pill.l + 34, 0, pill.r - 4, 40),
            dp(13),
            600,
            ink,
        );
    }
    if open && !transforming {
        let close = scene::close_area(w);
        if let Some(c) = header_privacy_color(d) {
            rounded(dc, rect(w - 54, 16, w - 46, 24), dp(8), c);
        }
        let (cx, cy) = ((close.l + close.r) / 2, (close.t + close.b) / 2);
        let lines = [vec![at(cx - 5, cy + 3), at(cx, cy - 2), at(cx + 5, cy + 3)]];
        if hc || !glass::lines(dc, &lines, dp(2) as f32 * 0.9, low) {
            txt("⌃", close.l, close.t, close.r, close.b, 16, 600, low);
        }
    }
    if !open || w < 340 {
        return;
    }
    if h < 98 {
        return;
    }
    // Layout only: retain the destination family (wide vs narrow) throughout
    // the transition. Place the existing controls in the aperture instead of
    // painting a centred temporary page or stretching completed pixels.
    let target_w = w;
    let flow = d.frame.get().and_then(|g| route_flow(page, g));
    if flow.is_some_and(|f| f.width < 144 || d.frame.get().is_some_and(|g| g.panel.b < 48)) {
        return;
    }
    let w = flow.map_or(w, |f| f.width);
    let offset = flow.map_or(0, |f| {
        let origin = d.frame.get().map_or(0, |g| page_gate(d, g).offset);
        dp(f.x0) - origin
    });
    let rise = flow.map_or(0, |f| dp(f.lift));
    let px = |x: i32| dp(x) + offset;
    let py = |y: i32| dp(y) - rise;
    let rect = |l, t, r, b| scene::rect(px(l), py(d.fit_y(t)), px(r), py(d.fit_y(b)));
    let frame_gate = d
        .frame
        .get()
        .filter(|_| flow.is_some())
        .map(|g| page_gate(d, g));
    let on_surface = |bounds: Rect| frame_gate.is_none_or(|gate| gate.opacity(bounds) > 0);
    let optimize_public = !draw_contour
        && flow.is_some()
        && matches!(page, Page::Pc | Page::Widgets | Page::Aurora)
        && !d.private_pixel_surface();
    let _fonts = optimize_public.then(|| RouteFontScope::enter(dc));
    // If rounding at a very high DPI puts the panel past the HWND, layer.rs
    // additionally clamps the source offset. In that exceptional case the
    // nominal page gate is insufficient to cull non-text paint safely.
    let touches = |bounds: Rect| {
        !optimize_public
            || frame_gate
                .is_none_or(|gate| gate.shape.area.r > d.size.get().0 || gate.may_touch(bounds))
    };
    // No clipped ink is turned into an artificially complete line. Reject a
    // wholly exterior allocated rect before making a font, not a partially
    // admitted row. Existing per-glyph/rounded-rim gates stay authoritative.
    let text_bounds = |l, t, r, b| {
        let bounds = rect(l, t, r, b);
        (r > l
            && b > t
            && touches(bounds)
            && frame_gate.is_none_or(|g| bounds.t < g.shape.area.b && bounds.b > g.shape.area.t))
        .then_some(bounds)
    };
    let txt = |s: &str, l, t, r, b, sz, bold, c| {
        if let Some(bounds) = text_bounds(l, t, r, b) {
            label(dc, s, bounds, dp(sz), bold, c);
        }
    };
    let public_txt = |s: &'static str, l, t, r, b, sz, bold, c| {
        if let Some(bounds) = text_bounds(l, t, r, b) {
            if optimize_public {
                public_label(dc, s, bounds, dp(sz), bold, c);
            } else {
                label(dc, s, bounds, dp(sz), bold, c);
            }
        }
    };
    let icon = |i, x, y, s, c| {
        let (x, y, size) = (px(x), py(d.fit_y(y)), dp(s));
        if on_surface(scene::rect(x - 1, y - 1, x + size + 1, y + size + 1)) {
            stroke_icon(dc, i, x, y, size, c);
        }
    };
    let at = |x: i32, y: i32| glass::PointF {
        x: px(x) as f32,
        y: py(d.fit_y(y)) as f32,
    };
    let clipboard_revision = d.clipboard_revision.get();
    let clipboard_frame =
        (page == Page::Clipboard).then(|| d.clipboard.borrow().frame(w, now, true));
    match page {
        #[cfg(feature = "gsmtc-media")]
        Page::Privacy => {
            use super::privacy::View;
            let view = d.privacy.view();
            txt("Сессии микрофона", 18, 106, w - 18, 139, 22, 650, ink);
            let text = match &view {
                View::Off => "Выключено · доступ не предоставлен",
                View::Unavailable => "Источник недоступен или ещё обновляется",
                View::Observed => "В доступном списке нет активных сессий",
                View::Active(_, true) => "Обнаружена активность · список неполный",
                View::Active(_, false) => "Обнаружена активная сессия захвата",
            };
            txt(text, 18, 140, w - 18, 168, 14, 550, ink);
            if let View::Active(rows, _) = &view {
                let offset = d.privacy.offset(rows.len());
                for (i, label) in rows.iter().skip(offset).take(2).enumerate() {
                    let y = 172 + 32 * i as i32;
                    box_(rect(18, y, w - 18, y + 28), 9, card, edge);
                    let moving = d.frame.get().filter(|g| g.morph && g.source == 2 && i == 0);
                    let left = if let Some(g) = moving {
                        let start = g.row.activity.unwrap_or(g.row.core);
                        let (x, _) = g.shared_icon(
                            start.l + 8,
                            (start.t + start.b) / 2 - 8,
                            25,
                            d.fit_y(178),
                            16,
                            d.fit_y(172),
                        );
                        g.caption_after(51, x, 16, 9)
                    } else {
                        icon(Icon::Shield, 25, y + 6, 16, low);
                        51
                    };
                    txt(label, left, y, w - 36, y + 28, 14, 600, ink);
                    rounded(
                        dc,
                        rect(w - 32, y + 10, w - 24, y + 18),
                        dp(8),
                        rgb(0xff9a4d),
                    );
                }
                if rows.len() > 2 {
                    txt(
                        &format!(
                            "{}–{} из {}",
                            offset + 1,
                            (offset + 2).min(rows.len()),
                            rows.len()
                        ),
                        20,
                        233,
                        w - 150,
                        258,
                        12,
                        500,
                        low,
                    );
                }
            } else {
                txt(
                    "Только метаданные Windows · звук не записывается",
                    18,
                    177,
                    w - 18,
                    203,
                    13,
                    500,
                    low,
                );
                txt(
                    "Активная сессия не означает разговор или передачу звука.",
                    18,
                    209,
                    w - 18,
                    239,
                    12,
                    400,
                    low,
                );
            }
        }
        #[cfg(test)]
        Page::PrivacyFixture => {
            // Compile-time synthetic reference only; never imply a real capture.
            txt("Микрофон · демо", 18, 108, w - 18, 140, 22, 650, ink);
            txt(
                "Демонстрационный сценарий · источник не опрошен",
                18,
                140,
                w - 18,
                164,
                12,
                500,
                low,
            );
            let entries = match d.privacy_fixture() {
                2 => vec![("Telegram", true)],
                3 => vec![("Discord", false), ("Telegram", true)],
                _ => vec![("Discord", false)],
            };
            for (i, (name, telegram)) in entries.into_iter().enumerate() {
                let y = 170 + i as i32 * 43;
                let brand = rgb(if telegram { 0x26a5e4 } else { 0x5865f2 });
                box_(rect(18, y, w - 18, y + 38), 12, card, edge);
                if i != 0 || !d.frame.get().is_some_and(|g| g.morph && g.source == 2) {
                    let group = super::morph_text::group(dc, rect(23, y + 3, 55, y + 35));
                    if group.visible {
                        box_(rect(25, y + 5, 53, y + 33), 10, brand, brand);
                        let _ = glass::fixture_app_mark(
                            dc,
                            telegram,
                            dp(31),
                            dp(d.fit_y(y + 11)),
                            dp(16),
                        );
                    }
                }
                // The live emblem and caption share one visual row, even before
                // its resting column is available. Never expose text under it.
                let label = if i == 0
                    && let Some(g) = d.frame.get().filter(|g| g.morph && g.source == 2)
                {
                    let start = super::liquid::parts(g.row)[g.source].unwrap();
                    let (x, _) = g.shared_icon(
                        start.l + 10,
                        start.t + 10,
                        31,
                        d.fit_y(181),
                        16,
                        d.fit_y(170),
                    );
                    g.caption_after(64, x, 16, 14)
                } else {
                    64
                };
                txt(
                    &format!("{name} · демо"),
                    label,
                    y,
                    w - 50,
                    y + 38,
                    15,
                    600,
                    ink,
                );
                rounded(
                    dc,
                    rect(w - 42, y + 14, w - 32, y + 24),
                    dp(10),
                    rgb(0xff9a4d),
                );
            }
            if d.focus.get() != Focus::Idle {
                txt("Также активен таймер", 18, 248, w - 18, 270, 11, 500, low);
            }
        }
        Page::Aurora => {
            let small = scene::narrow(target_w);
            let center = if small { w / 2 } else { w / 4 };
            let size = if small {
                124.min(w - 32).min(d.fit_y(232) - d.fit_y(108)).max(1)
            } else {
                166.min(w / 2 - 24).max(1)
            };
            let top = if small { 108 } else { 132 };
            // Character receives its own wash and halo, not another grid of cards.
            // Still picture: no voice capture, generated speech or activity implied.
            if hc {
                wash(
                    rect(16, 108, w - 16, if small { 323 } else { 384 }),
                    20,
                    card,
                    panel,
                );
            }
            if !hc && look.theme != 4 {
                let a = rect(
                    (center - size * 3 / 4).max(18),
                    top - 18,
                    (center + size * 3 / 4).min(w - 18),
                    (top + size + 22).min(323),
                );
                let b = rect(
                    (center - 35).max(18),
                    top + 30,
                    (center + size).min(w - 18),
                    (top + size + 65).min(380),
                );
                if touches(a) {
                    glass::ambient(dc, a, theme(0xbd8aff, 8), 155);
                }
                if touches(b) {
                    glass::ambient(dc, b, theme(0x6aafff, 8), 96);
                }
            }
            if !hc && small {
                let halo = size / 2 + 5;
                let bounds = rect(center - halo, top - 5, center + halo, top + size + 5);
                if touches(bounds) {
                    box_(bounds, halo, panel, accent);
                }
            }
            // Exact approved original portrait. No animation or voice is implied.
            let (left, art_top, art_w, art_h) = if small {
                (px(center - size / 2), py(d.fit_y(top)), dp(size), dp(size))
            } else {
                // Settle into precisely the accepted portrait box. In flight
                // shrink uniformly, never squash the approved source to the rim.
                let end_w = dp(206);
                let (size, height) = route_flow::contain_portrait(
                    end_w,
                    dp(272),
                    dp((w / 2 - 32).max(1)),
                    dp(d.fit_y(384) - d.fit_y(112)),
                );
                let left = if size == end_w {
                    px(center - 103)
                } else {
                    px(center) - size / 2
                };
                (left, py(d.fit_y(112)), size, height)
            };
            let art = scene::rect(left, art_top, left + art_w, art_top + art_h);
            let y = top + size / 2;
            let fallback = rect(center - 36, y - 36, center + 36, y + 36);
            let fresh = || {
                if small {
                    glass::avatar(dc, left, art_top, art_w)
                } else {
                    glass::portrait(dc, left, art_top, art_w, art_h)
                }
            };
            let rendered = if hc {
                false
            } else if !touches(art) && !touches(fallback) {
                true
            } else if optimize_public {
                glass::moving_aurora(d, dc, !small, art) || fresh()
            } else {
                fresh()
            };
            if !rendered {
                if touches(fallback) {
                    box_(fallback, 36, panel, ink);
                }
                icon(Icon::Aurora, center - 15, y - 15, 30, ink);
            }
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
            if small {
                label_center(dc, "Аврора", rect(18, 232, w - 18, 262), dp(23), 650, ink);
                label_center(
                    dc,
                    "Локальный диалог через Studio",
                    rect(18, 263, w - 18, 285),
                    dp(13),
                    400,
                    low,
                );
                label_center(dc, status, rect(18, 291, w - 18, 313), dp(11), 400, low);
            } else {
                let action = scene::aurora_action_layout(w, small);
                let left = action.l;
                let right = action.r;
                page_entry_accent(
                    rect(left, 129, right, 260),
                    theme(0xbd8aff, 8),
                    active && rendered,
                );
                txt("ЛОКАЛЬНЫЙ ПОМОЩНИК", left, 116, right, 137, 11, 600, low);
                txt("Аврора", left, 137, right, 178, 34, 650, ink);
                let subtitle = if flow.is_some() && right - left < 278 {
                    "Диалог в Studio"
                } else {
                    "Локальный диалог через Studio"
                };
                txt(subtitle, left, 185, right, 213, 17, 500, ink);
                txt(status, left, 222, right, 253, 13, 500, low);
                if !active {
                    // Honest guidance in the unused right column when there is
                    // NO verified local route. No dead CTA, voice/listening,
                    // simulated chat, or animated replacement of the portrait.
                    rounded(
                        dc,
                        rect(left, 264, right, 265),
                        dp(1),
                        blend(edge, panel, 35),
                    );
                    txt("ОТКРЫТИЕ", left, 275, right, 295, 11, 600, low);
                    txt(
                        "Открой Studio через трей NEXORA",
                        left,
                        297,
                        right,
                        322,
                        14,
                        600,
                        ink,
                    );
                    txt(
                        "Текст и голос здесь не отправляются",
                        left,
                        324,
                        right,
                        348,
                        12,
                        400,
                        low,
                    );
                }
            }
        }
        Page::Clipboard => {
            let frame = clipboard_frame.as_ref().expect("Clipboard frame");
            use super::super::clipboard_session::SessionState;
            let state = frame.state;
            let stop = matches!(state, SessionState::Starting | SessionState::Active);
            let right = if stop { w - 182 } else { w - 18 };
            txt(
                "История буфера",
                18,
                105,
                right,
                132,
                if w < 550 { 15 } else { 20 },
                650,
                ink,
            );
            let status = if state == SessionState::Active && w < 550 {
                "Активно · 1 путь"
            } else {
                frame.status
            };
            txt(
                status,
                18,
                132,
                right,
                150,
                if w < 550 { 11 } else { 13 },
                500,
                low,
            );
            if state == SessionState::Active {
                let count = if let Some(kind) = frame.feedback {
                    format!(
                        "Скопировано · {} · Записей {}",
                        match kind {
                            crate::island_model::clipboard::ToastKind::Text => "Текст",
                            crate::island_model::clipboard::ToastKind::Link => "Ссылка",
                            crate::island_model::clipboard::ToastKind::Image =>
                                "Изображение (без истории)",
                        },
                        frame.count
                    )
                } else {
                    format!("Записей: {} · совпадений: {}", frame.count, frame.matched)
                };
                txt(
                    &count,
                    if frame.has_query { 140 } else { 18 },
                    194,
                    w - 18,
                    222,
                    12,
                    500,
                    low,
                );
                for (i, row) in frame.rows.iter().enumerate() {
                    let y = 238 + i as i32 * 51;
                    box_(rect(18, y, w - 18, y + 45), 10, card, edge);
                    let kind = match row.kind {
                        crate::island_model::clipboard::Kind::Text => "Текст",
                        crate::island_model::clipboard::Kind::Link => "Ссылка",
                    };
                    let seconds = row.expires_at.saturating_duration_since(now).as_secs();
                    let generic = format!(
                        "{} · {} мин{}",
                        kind,
                        seconds.div_ceil(60),
                        if row.pinned {
                            " · закреплено"
                        } else {
                            ""
                        }
                    );
                    let text = row
                        .preview
                        .as_deref()
                        .map_or(generic, |p| p.replace(['\r', '\n'], " "));
                    txt(
                        &text,
                        28,
                        y + 5,
                        super::clipboard_ui::View::row_text_right(w, row.copy_eligible),
                        y + 39,
                        13,
                        500,
                        ink,
                    );
                }
                let shown = frame.rows.len();
                if shown == 0 {
                    box_(rect(18, 238, w - 18, 334), 14, card, edge);
                    txt("История пока пуста", 32, 252, w - 32, 278, 16, 650, ink);
                    txt(
                        "Скопируй текст в выбранном приложении",
                        32,
                        280,
                        w - 32,
                        312,
                        12,
                        500,
                        low,
                    );
                } else if shown < 3 {
                    let y = 238 + shown as i32 * 51 + 10;
                    txt(
                        if frame.rows.iter().any(|r| r.copy_eligible) {
                            "Предпросмотр сокращён; «Весь текст» копирует запись полностью"
                        } else {
                            "Текст скрыт по умолчанию; ссылки не открываются"
                        },
                        24,
                        y,
                        w - 24,
                        y + 24,
                        12,
                        400,
                        low,
                    );
                }
            } else {
                box_(rect(18, 225, w - 18, 461), 17, card, edge);
                txt(
                    "Приватность по умолчанию",
                    34,
                    240,
                    w - 34,
                    270,
                    17,
                    650,
                    ink,
                );
                txt(
                    "Превью в пилюле — отдельный выбор",
                    34,
                    268,
                    w - 34,
                    284,
                    11,
                    400,
                    low,
                );
                txt(
                    "01  Только выбранное приложение",
                    34,
                    282,
                    w - 34,
                    306,
                    14,
                    600,
                    accent,
                );
                txt(
                    if w < 550 {
                        "Точный путь подтверждается отдельно"
                    } else {
                        "Открой нужное приложение, затем подтверди его точный путь."
                    },
                    34,
                    307,
                    w - 34,
                    335,
                    12,
                    400,
                    low,
                );
                txt(
                    "02  До 20 записей · 10 минут",
                    34,
                    342,
                    w - 34,
                    366,
                    14,
                    600,
                    accent,
                );
                txt(
                    "Только память; без файла истории и облака",
                    34,
                    367,
                    w - 34,
                    397,
                    12,
                    400,
                    low,
                );
                txt(
                    "03  Согласие можно отозвать",
                    34,
                    404,
                    w - 34,
                    428,
                    14,
                    600,
                    accent,
                );
                txt(
                    if w < 550 {
                        "Стоп, блокировка и закрытие очищают историю"
                    } else {
                        "Стоп, блокировка Windows и закрытие острова очищают историю."
                    },
                    34,
                    429,
                    w - 34,
                    451,
                    12,
                    400,
                    low,
                );
            }
            txt(frame.notice, 18, 482, w - 18, 505, 12, 400, low);
        }
        Page::Tools => {
            let active = d
                .notes_fence
                .borrow()
                .as_ref()
                .is_some_and(super::NotesFence::alive);
            let status = match d.notes_result.get() {
                super::RouteResult::Queued => "Запрос заметок в очереди · проверь Studio",
                super::RouteResult::Wait => "Повтори чуть позже",
                super::RouteResult::Unavailable | super::RouteResult::StudioExists => {
                    "Заметки недоступны · выбери вкладку снова"
                }
                super::RouteResult::Ready if active && w < 550 => {
                    "Заметки: открыть редактор отдельно"
                }
                super::RouteResult::Ready if active => "Заметки откроются в редакторе Studio",
                super::RouteResult::Ready => "Открой Studio через трей NEXORA",
            };
            if !active {
                // Same read-only unavailable tool row, visually aligned with
                // the actual Timer and Clipboard routes but with no arrow,
                // hit surface, or request into an absent notes editor.
                icon(Icon::Note, 30, 211, 24, low);
                txt("Заметки", 66, 197, w - 18, 218, 14, 600, ink);
                txt(
                    status,
                    66,
                    218,
                    w - 18,
                    242,
                    if w < 550 { 11 } else { 12 },
                    400,
                    low,
                );
            } else {
                txt(
                    status,
                    20,
                    206,
                    w - 18,
                    235,
                    if w < 550 { 11 } else { 13 },
                    400,
                    low,
                );
            }
        }
        Page::Widgets => {
            let small = scene::narrow(target_w);
            public_txt("Виджеты рабочего стола", 20, 106, w - 18, 128, 14, 600, ink);
            let clock = format!("{:02}:{:02}", time[4], time[5]);
            let date = format!("{:02}.{:02}", time[3], time[1]);
            // Catalog labels are available feature types, not active desktop widgets.
            // Only already displayed local date/time is dynamic; never read private
            // note/photo/task data or sample system metrics on this page.
            let rows = if flow.is_some() {
                scene::widget_cards_layout(w, small)
            } else {
                scene::widget_cards(w)
            };
            if !small {
                public_txt(
                    "Каталог видов · схематичные миниатюры",
                    20,
                    132,
                    w - 18,
                    154,
                    12,
                    400,
                    low,
                );
                for (i, title) in ["Время и планы", "Компьютер", "Другие виды"]
                    .into_iter()
                    .enumerate()
                {
                    let r = rows[i * 4];
                    public_txt(title, r.l + 4, 178, r.r - 4, 204, 14, 600, ink);
                    let divider = rect(r.l + 4, 207, r.r - 4, 208);
                    if touches(divider) {
                        rounded(dc, divider, dp(1), blend(edge, panel, 45));
                    }
                }
                for (r, (glyph, title, detail)) in
                    rows.into_iter().zip(scene::widget_list(&clock, &date))
                {
                    let group = scene::widget_list_row(d.fit_y(r.t), d.fit_y(r.b));
                    // Include the entire thumbnail AND both caption bands
                    // in the same reveal box, not just the old glyph extents.
                    let band = scene::rect(
                        px(r.l + 2),
                        py((group.icon_top - 2).min(group.title_top)),
                        px(r.r - 4),
                        py((group.icon_top + group.icon_size + 2).max(group.detail_bottom)),
                    );
                    let gate = super::morph_text::group(dc, band);
                    if !gate.visible {
                        continue;
                    }
                    let glyph_bounds = scene::rect(
                        px(r.l + 2),
                        py(group.icon_top - 2),
                        px(r.l + group.icon_size + 6),
                        py(group.icon_top + group.icon_size + 2),
                    );
                    if !hc {
                        let top = blend(card, ink, if group.icon_size >= 28 { 9 } else { 5 });
                        wash(
                            glyph_bounds,
                            if group.icon_size >= 28 { 9 } else { 7 },
                            top,
                            panel,
                        );
                        if group.icon_size >= 28 && look.theme != 4 {
                            // Quiet material edge of a schematic miniature, not
                            // a selected widget/checkbox or decorative neon tile.
                            let crown = scene::rect(
                                glyph_bounds.l + dp(7),
                                glyph_bounds.t + dp(2),
                                glyph_bounds.r - dp(7),
                                glyph_bounds.t + dp(3),
                            );
                            rounded(dc, crown, dp(1), blend(top, low, 13));
                        }
                    }
                    let glyph_ink = blend(ink, low, 28);
                    let x = px(r.l + 4);
                    let y = py(group.icon_top);
                    let size = dp(group.icon_size);
                    let mini = scene::rect(x, y, x + size, y + size);
                    if hc || !widget_miniature(dc, glyph, mini, time, glyph_ink) {
                        stroke_icon(dc, glyph, x, y, size, glyph_ink);
                    }
                    label(
                        dc,
                        title,
                        scene::rect(
                            px(r.l + group.label_left),
                            py(group.title_top),
                            px(r.r - 4),
                            py(group.title_bottom),
                        ),
                        dp(group.title_size),
                        600,
                        ink,
                    );
                    label(
                        dc,
                        detail,
                        scene::rect(
                            px(r.l + group.label_left),
                            py(group.title_bottom),
                            px(r.r - 4),
                            py(group.detail_bottom),
                        ),
                        dp(group.detail_size),
                        400,
                        low,
                    );
                }
            } else {
                let entries = scene::widget_catalog(&clock, &date);
                for (r, (glyph, value, title)) in rows.into_iter().zip(entries) {
                    // One surface per card. The value or the name leads, its kind follows quietly.
                    let cell = rect(r.l, r.t, r.r, r.b);
                    if !on_surface(cell) {
                        continue;
                    }
                    wash(cell, 14, card, panel);
                    let preview = scene::widget_preview_bounds(r, small);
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
                                px((r.l + r.r - group.icon_size) / 2),
                                py(group.icon_top),
                                dp(group.icon_size),
                                if hc { low } else { blend(low, ink, 55) }, // neutral optical weight; no live state implied
                            );
                        }
                        label_center(
                            dc,
                            value,
                            Rect {
                                l: px(preview.l + 2),
                                t: py(group.value_top),
                                r: px(preview.r - 2),
                                b: py(group.value_bottom),
                            },
                            dp(group.value_size),
                            600,
                            ink,
                        );
                    }
                    let label_height = d.fit_y(r.b - 1) - d.fit_y(preview.b);
                    label_center(
                        dc,
                        title,
                        rect(preview.l + 2, preview.b - 2, preview.r - 2, r.b - 5),
                        dp(i32::min(
                            if small { 10 } else { 12 },
                            (label_height - 1).max(1),
                        )),
                        400,
                        low,
                    );
                }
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
            public_txt(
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
        Page::Pc
            if w >= 340
                && d.game_cue_open.get().is_some()
                && visible_game(d).is_some_and(|v| {
                    v.cue
                        .is_some_and(|n| Some(n.event) == d.game_cue_open.get())
                }) =>
        {
            if let Some((v, c)) = visible_game(d).and_then(|v| v.cue.map(|c| (v, c))) {
                let started = c.phase == 2;
                let tint = if hc {
                    ink
                } else if started {
                    theme(0xb69af0, 8)
                } else {
                    theme(0x7adabe, 8)
                };
                let time = |s: u32| {
                    if s >= 3600 {
                        format!("{} ч {:02} мин", s / 3600, (s % 3600) / 60)
                    } else {
                        format!("{:02}:{:02}", s / 60, s % 60)
                    }
                };
                let rate = |f: Option<u16>| {
                    f.map(|n| format!("{:.1}", f64::from(n) / 10.).replace('.', ","))
                        .unwrap_or_else(|| "—".into())
                };
                public_txt(
                    if started {
                        "GAMING HUB  /  СТАРТ"
                    } else {
                        "GAMING HUB  /  ИТОГИ СЕССИИ"
                    },
                    22,
                    106,
                    w - 34,
                    126,
                    11,
                    650,
                    tint,
                );
                let icon = started && paint_game_tile(d, dc, dp(22), dp(d.fit_y(137)), dp(20));
                txt(
                    c.game(),
                    if icon { 51 } else { 22 },
                    128,
                    w - 22,
                    167,
                    29,
                    650,
                    ink,
                );
                public_txt(
                    if started {
                        "Игра обнаружена"
                    } else if c.windows != 0 {
                        "Сессия завершена · замеры Present FPS"
                    } else {
                        "Сессия завершена"
                    },
                    23,
                    169,
                    w - 24,
                    192,
                    15,
                    550,
                    low,
                );
                let hero = rect(16, 202, w - 16, 303);
                wash(hero, 16, blend(card, tint, 10), panel);
                primary_crown(hero, 16, tint);
                let left = 32;
                let right = w - 32;
                let mid = w / 2 + 6;
                public_txt("Длительность", left, 213, mid - 6, 237, 12, 500, low);
                txt(&time(v.seconds), left, 239, mid - 5, 272, 23, 650, ink);
                public_txt("В фокусе · наблюдалось", mid, 214, right, 236, 11, 550, low);
                txt(&time(c.focus), mid, 238, right, 271, 21, 600, ink);
                rounded(dc, rect(left, 282, right, 286), dp(4), rail);
                if v.seconds != 0 && c.focus != 0 {
                    let pos = left
                        + (i64::from(right - left) * i64::from(c.focus) / i64::from(v.seconds))
                            as i32;
                    if pos > left {
                        rounded(dc, rect(left, 282, pos, 286), dp(4), tint);
                    }
                }
                if c.windows != 0 {
                    let report = [
                        ("Средний FPS", rate(c.mean)),
                        ("Пик окна · FPS", rate(c.peak)),
                        (
                            "Просадки",
                            c.dips.map_or_else(|| "—".into(), |x| x.to_string()),
                        ),
                        ("1% Low", rate(c.low)),
                        ("0,1% Low", rate(c.tail)),
                        (
                            "Замеры",
                            format!("{:.1} с", f64::from(c.coverage) / 1000.).replace('.', ","),
                        ),
                    ];
                    let step = (w - 32) / 3;
                    for (i, (caption, n)) in report.into_iter().enumerate() {
                        let l = 16 + (i % 3) as i32 * step;
                        let t = 310 + (i / 3) as i32 * 46;
                        let tile = rect(l, t, l + step - 4, t + 43);
                        wash(
                            tile,
                            10,
                            blend(card, tint, if i == 0 { 12 } else { 4 }),
                            card,
                        );
                        public_txt(caption, l + 8, t + 2, l + step - 7, t + 19, 11, 500, low);
                        txt(&n, l + 8, t + 17, l + step - 7, t + 42, 18, 650, ink);
                    }
                    // More than one recorded section may not cover the whole game.
                    let insight = match c.dips {
                        Some(0) => "На измеренном участке просадок не зафиксировано.".to_string(),
                        Some(n) => format!("Заметных просадок на измеренном участке: {n}."),
                        None => "Оценка просадок недоступна.".to_string(),
                    };
                    txt(&insight, 22, 407, w - 22, 433, 12, 550, ink);
                } else if started {
                    public_txt(
                        "Началось локальное наблюдение",
                        22,
                        321,
                        w - 20,
                        350,
                        18,
                        600,
                        ink,
                    );
                    public_txt(
                        "Кадровые метрики требуют отдельного замера.",
                        22,
                        354,
                        w - 20,
                        382,
                        12,
                        400,
                        low,
                    );
                } else {
                    public_txt("Нет кадровых замеров", 22, 321, w - 20, 350, 19, 600, ink);
                    public_txt(
                        "Средний FPS и просадки недоступны.",
                        22,
                        355,
                        w - 20,
                        380,
                        13,
                        400,
                        low,
                    );
                }
                let mode = match c.mode {
                    1 => "Игровой режим включён",
                    2 => "Штатный режим восстановлен",
                    _ => "Изменение режима не подтверждено",
                };
                txt(
                    mode,
                    22,
                    438,
                    w - 20,
                    465,
                    13,
                    550,
                    if c.mode != 0 { tint } else { low },
                );
            }
        }
        Page::Pc
            if w >= 340
                && d.game_chart_axis.get().is_some()
                && visible_game(d).is_some_and(|v| v.chart.is_some()) =>
        {
            if let Some((v, g)) = visible_game(d).and_then(|v| v.chart.map(|g| (v, g))) {
                let ms = d.game_chart_axis.get() == Some(true);
                let tint = if hc {
                    ink
                } else if ms {
                    theme(0x69d5ea, 8)
                } else {
                    theme(0xbc9bff, 8)
                };
                let points = &g.bins[..usize::from(g.count)];
                let last = points[points.len() - 1];
                let axis = if ms {
                    "Время кадра"
                } else {
                    "Present FPS"
                };
                let graph_title = if ms {
                    "Время кадра · мс"
                } else {
                    "Частота Present · FPS"
                };
                let panel_rect = rect(16, 190, w - 16, 347);
                wash(panel_rect, 17, panel, card);
                primary_crown(panel_rect, 17, tint);
                let detail = d.game_chart_details.get();
                let icon = paint_game_tile(d, dc, dp(24), dp(d.fit_y(102)), dp(20));
                public_txt(
                    "GAMING HUB  /  СЕССИЯ",
                    if icon { 51 } else { 24 },
                    105,
                    w - 160,
                    123,
                    11,
                    650,
                    tint,
                );
                label_right(
                    dc,
                    &format!("{} · сессия", live_game_caption(v.seconds, None)),
                    rect(w - 171, 104, w - 23, 124),
                    dp(12),
                    500,
                    low,
                );
                let main = if ms {
                    format!("{:.1}", f64::from(last.mean100) / 100.)
                } else {
                    format!("{:.1}", f64::from(last.fps10) / 10.)
                }
                .replace('.', ",");
                let unit_left = if w >= 480 { 170 } else { 142 };
                txt(&main, 21, 123, unit_left - 5, 184, 39, 650, ink);
                txt(axis, unit_left, 132, w - 20, 158, 16, 620, tint);
                public_txt(
                    if ms {
                        "мс на интервал Present"
                    } else {
                        "Вызовы Present в секунду"
                    },
                    unit_left,
                    157,
                    w - 18,
                    181,
                    11,
                    500,
                    low,
                );
                let ytop = 226;
                let ybottom = 311;
                let left = 54;
                let right = w - 32;
                let measured = |p: &super::gaming_chart::Bin| {
                    if ms {
                        f64::from(p.mean100) / 100.
                    } else {
                        f64::from(p.fps10) / 10.
                    }
                };
                let max = points.iter().map(measured).fold(0., f64::max);
                let step = 10f64.powf(max.max(0.1).log10().floor());
                let ceiling = ((max / step).ceil() * step).max(0.1);
                txt(graph_title, 30, 193, w - 160, 219, 13, 600, ink);
                label_right(
                    dc,
                    "Шкала · 60 с",
                    rect(w - 150, 194, w - 31, 219),
                    dp(11),
                    500,
                    low,
                );
                let y = |v: f64| {
                    ybottom
                        - ((v / ceiling).clamp(0., 1.) * f64::from(ybottom - ytop)).round() as i32
                };
                let x =
                    |age: u32| right - (i64::from(right - left) * i64::from(age) / 60000) as i32;
                for (tick, label) in [(ytop, format!("{ceiling:.0}")), (ybottom, "0".into())] {
                    txt(&label, 25, tick - 9, left - 3, tick + 10, 10, 500, low);
                    rounded(dc, rect(left, tick, right, tick + 1), 1, rail);
                }
                let mut lines: Vec<Vec<glass::PointF>> = Vec::new();
                for p in points {
                    let xx = x(u32::from(p.end_age));
                    let sx = x(u32::from(p.end_age) + u32::from(p.span));
                    let yy = y(measured(p));
                    if !p.joined || lines.is_empty() {
                        lines.push(vec![at(sx, yy)]);
                    }
                    if let Some(path) = lines.last_mut() {
                        // Each point is a window-average, not a sampled ramp.
                        // Draw a step only if its predecessor explicitly joins.
                        if p.joined {
                            path.push(at(sx, yy));
                        }
                        path.push(at(xx, yy));
                    }
                }
                if !glass::lines(dc, &lines, dp(2).max(1) as f32, tint) {
                    // Fixed-size measured bins also remain legible on a non-GDI+ display; no interpolation.
                    for p in points {
                        let xx = x(p.end_age.into());
                        let sx = x(u32::from(p.end_age) + u32::from(p.span));
                        let yy = y(measured(p));
                        rounded(dc, rect(sx, yy - 1, xx.max(sx + 1), yy + 1), dp(2), tint);
                    }
                }
                let yy = y(measured(&last));
                rounded(dc, rect(right - 3, yy - 3, right + 3, yy + 3), dp(6), tint);
                public_txt("−60 с", left, 315, left + 50, 338, 10, 400, low);
                label_right(
                    dc,
                    "последний замер",
                    rect(w - 164, 315, right, 338),
                    dp(10),
                    400,
                    low,
                );
                let stat = |n: Option<u16>| {
                    n.map(|v| format!("{:.1}", f64::from(v) / 10.))
                        .unwrap_or_else(|| "—".into())
                };
                let stride = (w - 32) / 3;
                for (i, (title, val)) in [
                    ("Средний FPS", Some(g.avg)),
                    ("1% Low · FPS", g.low),
                    ("0,1% Low · FPS", g.low01),
                ]
                .into_iter()
                .enumerate()
                {
                    let dx = 20 + i as i32 * stride;
                    let chip = rect(dx - 3, 355, dx + stride - 7, 423);
                    wash(
                        chip,
                        12,
                        blend(card, tint, if i == 0 { 12 } else { 4 }),
                        card,
                    );
                    public_txt(title, dx + 5, 359, dx + stride - 10, 382, 11, 550, low);
                    let needed = match i {
                        1 => 300,
                        2 => 5000,
                        _ => 0,
                    };
                    if val.is_none() && g.frames < needed {
                        public_txt(
                            "Сбор данных",
                            dx + 5,
                            384,
                            dx + stride - 9,
                            414,
                            12,
                            550,
                            low,
                        );
                    } else {
                        txt(
                            &stat(val).replace('.', ","),
                            dx + 5,
                            382,
                            dx + stride - 10,
                            414,
                            21,
                            650,
                            ink,
                        );
                    }
                }
                let description = if detail {
                    format!(
                        "Present · {:.1} с · {} интервалов",
                        f64::from(g.coverage) / 1000.,
                        g.frames
                    )
                } else {
                    format!("Измерено {:.1} с", f64::from(g.coverage) / 1000.).replace('.', ",")
                };
                txt(&description, 21, 427, w - 145, 451, 12, 550, ink);
                public_txt(
                    if detail {
                        "1% Low: от 300 кадров. 0,1% Low: от 5000."
                    } else {
                        "Пустые участки графика не измерены."
                    },
                    21,
                    451,
                    w - 20,
                    476,
                    11,
                    500,
                    low,
                );
            }
        }
        Page::Pc => {
            let chart_available =
                visible_game(d).is_some_and(|v| v.chart.is_some() || v.cue.is_some());
            let view = d.pc_view.borrow();
            let reading = if let super::pc::View::Ready(r) = &*view {
                Some(r)
            } else {
                None
            };
            let n = reading.map(|r| r.numbers).unwrap_or_default();
            let PcMeters {
                is_live,
                cpu: cpu_value,
                memory: memory_value,
            } = pc_meters(d, n);
            let cpu = cpu_value
                .map(|v| format!("{:.1}%", v as f64 / 100.).replace('.', ","))
                .unwrap_or_else(|| "—".into());
            let gib =
                |bytes: u64| format!("{:.1}", bytes as f64 / 1_073_741_824.).replace('.', ",");
            let ram = memory_value
                .map(|(used, total)| format!("{} / {} ГБ", gib(used), gib(total)))
                .unwrap_or_else(|| "—".into());
            let used = memory_value.and_then(|(used, total)| {
                (total > 0 && used <= total).then(|| (used as u128 * 10_000 / total as u128) as u32)
            });
            if !scene::narrow(target_w) {
                public_txt("Ресурсы компьютера", 30, 105, w / 2, 121, 12, 600, ink);
                let source = match (is_live, cpu_value.is_some(), used.is_some()) {
                    (true, true, true) => "Свежие замеры",
                    (true, false, false) => "Нет свежих замеров",
                    (true, _, _) => "Часть данных недоступна",
                    (false, false, false) => "Нет измерений",
                    (false, _, _) => "Разовый снимок",
                };
                if optimize_public {
                    draw_label(
                        dc,
                        LabelText::Public(source),
                        rect(w / 2, 104, w - 30, 121),
                        dp(11),
                        500,
                        low,
                        2,
                    );
                } else {
                    label_right(dc, source, rect(w / 2, 104, w - 30, 121), dp(11), 500, low);
                }
                let surface = rect(16, 122, w - 16, 278);
                if hc {
                    wash(surface, 17, card, panel);
                }
                page_entry_accent(
                    surface,
                    theme(0x25b5d6, 8),
                    cpu_value.is_some() || used.is_some(),
                );
                let divider = rect(w / 2, 142, w / 2 + 1, 224);
                if touches(divider) {
                    rounded(dc, divider, dp(1), blend(edge, panel, 26));
                }
                for (r, (name, value, fraction, color)) in
                    scene::pc_metric_fields(w).into_iter().zip([
                        ("CPU", cpu, cpu_value, 0x25b5d6),
                        ("RAM", ram, used, 0x9d87ff),
                    ])
                {
                    let metric = metric_ink(color);
                    public_txt(name, r.l, 132, r.r, 152, 13, 500, low);
                    txt(
                        &value,
                        r.l,
                        155,
                        r.r,
                        185,
                        25,
                        650,
                        if fraction.is_some() { ink } else { low },
                    );
                    if fraction.is_some_and(|v| v <= 10_000) {
                        let l = r.l;
                        let right = r.r;
                        let history = d.load_history.borrow().series(name == "RAM");
                        let points: Vec<_> = history
                            .iter()
                            .rev()
                            .take_while(|v| v.is_some())
                            .copied()
                            .flatten()
                            .collect();
                        if points.len() >= 2 {
                            let top = 189;
                            let bottom = 218;
                            let line: Vec<_> = points
                                .iter()
                                .rev()
                                .enumerate()
                                .map(|(i, value)| {
                                    at(
                                        l + (right - l) * i as i32 / (points.len() - 1) as i32,
                                        bottom - (bottom - top) * (*value as i32) / 1000,
                                    )
                                })
                                .collect();
                            let mut under = line.clone();
                            under.push(at(right, bottom));
                            under.push(at(l, bottom));
                            let graph = rect(l, top, right, bottom);
                            // Stroke thickness is in native pixels, even if a
                            // very short workarea compresses its logical Y span.
                            let padding = dp(2).max(1) + 2;
                            let graph = scene::rect(
                                graph.l - padding,
                                graph.t - padding,
                                graph.r + padding,
                                graph.b + padding,
                            );
                            if touches(graph) {
                                let _ = glass::polygon(dc, &under, blend(panel, metric, 8));
                                let _ = glass::lines(dc, &[line], dp(2).max(1) as f32, metric);
                            }
                            txt(
                                &format!("Замеров: {}", points.len()),
                                l,
                                220,
                                right,
                                238,
                                11,
                                400,
                                low,
                            );
                        } else {
                            public_txt(
                                if is_live {
                                    "Текущий замер · без истории"
                                } else {
                                    "Разовое измерение"
                                },
                                l,
                                197,
                                right,
                                228,
                                12,
                                400,
                                low,
                            );
                        }
                    } else {
                        public_txt(
                            if is_live {
                                "Нет свежего замера"
                            } else {
                                "Нет измерения"
                            },
                            r.l,
                            195,
                            r.r,
                            231,
                            12,
                            400,
                            low,
                        );
                    }
                }
                let divider = rect(30, 239, w - 30, 240);
                if touches(divider) {
                    rounded(dc, divider, dp(1), blend(edge, panel, 45));
                }
                if let Some(game) = visible_game(d)
                    && game.chart.is_none()
                    && (game.mean100.is_some() || game.alert.is_some())
                {
                    let left = game
                        .mean100
                        .map(|n| {
                            format!("Интервал Present: {:.1} мс", f64::from(n) / 100.)
                                .replace('.', ",")
                        })
                        .unwrap_or_else(|| "Интервал Present: —".into());
                    if let Some(alert) = game.alert {
                        let (word, color) = event_label(alert.kind);
                        let right = format!(
                            "{word}: {:.1} → {:.1} мс",
                            f64::from(alert.baseline10) / 10.,
                            f64::from(alert.observed10) / 10.
                        )
                        .replace('.', ",");
                        txt(&left, 30, 244, w / 2 + 12, 270, 11, 500, ink);
                        label_right(
                            dc,
                            &right,
                            rect(w / 2 + 14, 244, w - 30, 270),
                            dp(11),
                            600,
                            if hc { ink } else { theme(color, 8) },
                        );
                    } else {
                        txt(&left, 30, 244, w - 30, 270, 12, 500, ink);
                    }
                } else {
                    public_txt(
                        "GPU и VRAM · Нет измерений",
                        30,
                        244,
                        w - 30,
                        270,
                        12,
                        400,
                        low,
                    );
                }
            } else {
                let cards = scene::pc_cards(w);
                for (r, (title, value, fraction, color)) in cards.into_iter().zip([
                    ("CPU", cpu, cpu_value, 0x25b5d6),
                    ("GPU", "—".into(), None, 0x65dfd2),
                    ("RAM", ram, used, 0x9d87ff),
                    ("VRAM", "—".into(), None, 0xffd287),
                ]) {
                    let bounds = rect(r.l, r.t, r.r, r.b);
                    if !touches(bounds) {
                        continue;
                    }
                    let measured = fraction.is_some();
                    let metric = metric_ink(color);
                    let top = if measured {
                        blend(card, metric, 18)
                    } else {
                        panel
                    };
                    wash(bounds, 15, top, card);
                    if measured {
                        primary_crown(rect(r.l, r.t, r.r, r.b), 15, metric);
                    }
                    public_txt(title, r.l + 14, r.t + 9, r.r - 10, r.t + 29, 13, 500, low);
                    txt(
                        &value,
                        r.l + 14,
                        r.t + 30,
                        r.r - 9,
                        r.t + 56,
                        14,
                        650,
                        if measured { ink } else { low },
                    );
                    if let Some(bp) = fraction.filter(|v| *v <= 10_000) {
                        let l = r.l + 14;
                        let right = r.r - 14;
                        let y = r.b - 18;
                        rounded(dc, rect(l, y, right, y + 6), dp(6), rail);
                        let pos = l + ((right - l) as i64 * bp as i64 / 10_000) as i32;
                        if pos > l {
                            if !hc && look.theme != 4 {
                                glass::ambient(
                                    dc,
                                    rect(l, y - 6, pos.min(right), y + 13),
                                    metric,
                                    92,
                                );
                            }
                            rounded(dc, rect(l, y, pos, y + 6), dp(6), metric);
                        }
                    } else {
                        public_txt(
                            "Нет измерения",
                            r.l + 14,
                            r.b - 26,
                            r.r - 9,
                            r.b - 8,
                            11,
                            400,
                            low,
                        );
                    }
                }
            }
            let narrow = scene::narrow(target_w);
            let sy = scene::pc_system_top(target_w);
            let gy = scene::pc_groups_top(target_w);
            let mid = w / 2;
            let quiet = |value: &str| if value == "—" { low } else { ink };
            let divider = rect(30, sy + 1, w - 30, sy + 3);
            if touches(divider) {
                rounded(dc, divider, dp(2), rail);
            }
            public_txt(
                "Система",
                30,
                sy + 8,
                w - 28,
                sy + if narrow { 32 } else { 28 },
                15,
                600,
                ink,
            );
            let logical = n.logical.map_or_else(|| "—".to_owned(), |v| v.to_string());
            let uptime = n.uptime_ms.map_or_else(
                || "—".to_owned(),
                |v| format!("{} ч {} мин", v / 3_600_000, (v / 60_000) % 60),
            );
            for (l, r, name, value) in [
                (30, mid - 8, "Потоков CPU", &logical),
                (mid + 16, w - 28, "Время работы", &uptime),
            ] {
                let (label_top, label_bottom, value_top, value_bottom) = if narrow {
                    (37, 56, 57, 83)
                } else {
                    (33, 51, 52, 75)
                };
                public_txt(name, l, sy + label_top, r, sy + label_bottom, 13, 400, low);
                txt(
                    value,
                    l,
                    sy + value_top,
                    r,
                    sy + value_bottom,
                    18,
                    600,
                    quiet(value),
                );
            }
            let power = reading.map_or("Нет снимка", |r| r.power.summary.as_str());
            for (l, r, name, value) in [
                (16, mid - 4, "Питание", power),
                (mid + 4, w - 16, "Звук", "Громкость вывода"),
            ] {
                let divider = rect(l + 14, gy + 1, r - 12, gy + 3);
                if touches(divider) {
                    rounded(dc, divider, dp(2), rail);
                }
                let (top, step) = if narrow { (4, 22) } else { (8, 24) };
                public_txt(name, l + 14, gy + top, r - 12, gy + top + 22, 15, 600, ink);
                txt(
                    value,
                    l + 14,
                    gy + top + step,
                    r - 12,
                    gy + top + step + 20,
                    if narrow { 11 } else { 13 },
                    400,
                    low,
                );
            }
            let status = if is_live {
                match (cpu_value.is_some(), used.is_some(), narrow) {
                    (true, true, true) => "CPU/RAM · свежие данные",
                    (true, true, false) => "CPU/RAM · свежие замеры, остальное: снимок по запросу",
                    (false, false, true) => "Нет свежих CPU/RAM",
                    (false, false, false) => {
                        "Нет свежих замеров CPU/RAM · снимок системы по запросу"
                    }
                    (_, _, true) => "CPU/RAM · частично",
                    (_, _, false) => "CPU/RAM · часть данных недоступна, снимок по запросу",
                }
            } else {
                match &*view {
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
                            "Разовый снимок. Обнови, чтобы увидеть новые данные"
                        }
                    }
                }
            };
            txt(
                status,
                if chart_available { 159 } else { 18 },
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
            if !scene::narrow(w) {
                let a = scene::home_wide(w);
                let greeting = match time[4] {
                    5..=11 => "Доброе утро",
                    12..=17 => "Добрый день",
                    18..=22 => "Добрый вечер",
                    _ => "Доброй ночи",
                };
                txt(
                    greeting,
                    a.greeting.l,
                    a.greeting.t,
                    a.greeting.r,
                    a.greeting.b,
                    24,
                    650,
                    ink,
                );
                let weather = d.home_weather();
                if let Some(weather) = weather.as_ref() {
                    label_right(
                        dc,
                        &weather.temperature(),
                        rect(a.weather.l, 105, a.weather.r, 121),
                        dp(13),
                        500,
                        ink,
                    );
                    label_right(
                        dc,
                        &format!("{} · {}", weather.city, weather.detail()),
                        rect(a.weather.l, 122, a.weather.r, 139),
                        dp(11),
                        400,
                        low,
                    );
                } else {
                    label_right(
                        dc,
                        "Нет свежих данных о погоде",
                        rect(a.weather.l, 105, a.weather.r, 139),
                        dp(if look.theme == 4 { 12 } else { 11 }),
                        if look.theme == 4 { 500 } else { 400 },
                        low,
                    );
                }
                let context = rect(a.context.l, a.context.t, a.context.r, a.context.b);
                if hc {
                    wash(context, 17, card, panel);
                }
                let load = d.home_load();
                page_entry_accent(
                    context,
                    theme(0x7453de, 8),
                    weather.is_some() || load.cpu.is_some() || load.memory.is_some(),
                );
                rounded(
                    dc,
                    rect(a.split, 160, a.split + 1, 292),
                    dp(1),
                    blend(edge, panel, 46),
                );
                txt("Сейчас играет", 32, 157, a.split - 16, 180, 12, 600, low);
                #[cfg(feature = "gsmtc-media")]
                {
                    let v = d.media_view.borrow();
                    let r = a.media_cover;
                    let group =
                        super::morph_text::group(dc, rect(r.l - 1, r.t - 1, r.r + 1, r.b + 1));
                    if group.visible {
                        box_(
                            rect(r.l, r.t, r.r, r.b),
                            13,
                            blend(card, ink, 4),
                            blend(edge, card, 48),
                        );
                        let side = dp(r.r - r.l - 2)
                            .min(dp(d.fit_y(r.b - 1) - d.fit_y(r.t + 1)))
                            .max(1);
                        if hc
                            || !track_art(d).is_some_and(|art| {
                                art.draw(dc, dp(r.l + 1), dp(d.fit_y(r.t + 1)), side)
                            })
                        {
                            let glyph = dp(28).min(side);
                            stroke_icon(
                                dc,
                                Icon::Music,
                                dp(r.l + 1) + (side - glyph) / 2,
                                dp(d.fit_y(r.t + 1)) + (side - glyph) / 2,
                                glyph,
                                low,
                            );
                        }
                    }
                    // End cover recording before painting the separate metadata group.
                    drop(group);
                    let info = a.media_info;
                    let metadata =
                        super::morph_text::group(dc, rect(info.l - 2, 185, info.r + 2, 255));
                    if metadata.visible {
                        let title = if !d.media_enabled.get() {
                            "Медиа отключены"
                        } else if v.title.is_empty() {
                            "Нет трека"
                        } else {
                            &v.title
                        };
                        let sub = if !d.media_enabled.get() {
                            "Выбери источник"
                        } else if v.artist.is_empty() {
                            v.state
                        } else {
                            v.artist.as_str()
                        };
                        txt(title, info.l, 187, info.r, 215, 17, 650, ink);
                        txt(sub, info.l, 216, info.r, 236, 13, 400, low);
                        if d.media_enabled.get() && !v.source.is_empty() {
                            txt(
                                player_name(&v.source),
                                info.l,
                                236,
                                info.r,
                                253,
                                11,
                                400,
                                low,
                            );
                        }
                    }
                }
                #[cfg(not(feature = "gsmtc-media"))]
                {
                    let r = a.media_cover;
                    box_(
                        rect(r.l, r.t, r.r, r.b),
                        13,
                        blend(card, ink, 4),
                        blend(edge, card, 48),
                    );
                    icon(Icon::Sound, r.l + 24, r.t + 24, 28, low);
                    txt(
                        "Медиа недоступны",
                        a.media_info.l,
                        187,
                        a.media_info.r,
                        215,
                        17,
                        650,
                        ink,
                    );
                    txt(
                        "В этой сборке",
                        a.media_info.l,
                        216,
                        a.media_info.r,
                        236,
                        13,
                        400,
                        low,
                    );
                }
                let percent = load
                    .cpu
                    .map_or_else(|| "—".to_owned(), |v| format!("{}%", (v + 5) / 10));
                let gib = |v: u64| format!("{:.1}", v as f64 / 1_073_741_824.).replace('.', ",");
                let memory = load.memory.map_or_else(
                    || "—".to_owned(),
                    |(used, total)| format!("{} / {} ГБ", gib(used), gib(total)),
                );
                let used = load.memory.and_then(|(used, total)| {
                    (total > 0 && used <= total)
                        .then(|| (used as u128 * 1000 / total as u128) as u32)
                });
                for (name, value, fraction, y, color) in [
                    ("CPU", percent, load.cpu, 163, 0x4be08d),
                    ("RAM", memory, used, 230, 0xa67bff),
                ] {
                    let l = a.metric_left;
                    let right = a.metric_right;
                    txt(name, l, y, l + 48, y + 32, 13, 500, low);
                    label_right(
                        dc,
                        &value,
                        rect(l + 49, y, right, y + 32),
                        dp(if name == "RAM" { 16 } else { 20 }),
                        650,
                        if fraction.is_some() { ink } else { low },
                    );
                    let rail_y = y + 41;
                    rounded(dc, rect(l, rail_y, right, rail_y + 6), dp(6), rail);
                    if let Some(fraction) = fraction.filter(|v| *v <= 1000) {
                        let pos = l + (right - l) * fraction as i32 / 1000;
                        if pos > l {
                            rounded(
                                dc,
                                rect(l, rail_y, pos, rail_y + 6),
                                dp(6),
                                metric_ink(color),
                            );
                        }
                    }
                }
                txt("Быстрые настройки", 24, 318, w / 2, 336, 12, 600, ink);
                label_right(
                    dc,
                    "Открывают настройки",
                    rect(w / 2, 318, w - 24, 336),
                    dp(if look.theme == 4 { 12 } else { 11 }),
                    if look.theme == 4 { 500 } else { 400 },
                    low,
                );
            } else {
                let [clock, cpu, ram, strip] = scene::home_cards(w);
                let small = scene::narrow(w);
                let radius = 14;
                // One featured weather/clock scene, a shared telemetry field, a quiet
                // status rail. No action targets change or disappear.
                let weather_available = d.home_weather().is_some();
                let sky = if weather_available {
                    blend(
                        tile,
                        theme(0x429fcf, 8),
                        if look.theme == 4 { 12 } else { 23 },
                    )
                } else {
                    card
                };
                wash(rect(clock.l, clock.t, clock.r, clock.b), 19, sky, panel);
                if weather_available && !hc && look.theme != 4 {
                    glass::ambient(
                        dc,
                        rect(clock.l + 5, clock.t + 5, clock.r - 5, clock.b - 5),
                        theme(0x468bd9, 8),
                        92,
                    );
                }
                if weather_available && !hc {
                    let hi = rect(clock.l + 18, clock.t + 5, clock.r - 18, clock.t + 7);
                    wash(hi, 1, blend(accent, sky, 28), sky);
                }
                wash(
                    rect(cpu.l, cpu.t, ram.r, ram.b),
                    radius,
                    blend(card, accent, 9),
                    card,
                );
                rounded(
                    dc,
                    rect(cpu.r + 4, cpu.t + 15, cpu.r + 6, cpu.b - 14),
                    dp(2),
                    blend(rail, low, 18),
                );
                wash(
                    rect(strip.l, strip.t, strip.r, strip.b),
                    12,
                    blend(card, theme(0x3387d4, 8), 6),
                    panel,
                );
                if let Some(now) = d.home_weather() {
                    // Reference 03: sky, temperature and city. The clock stays on the pill above.
                    let size = if small { 30 } else { 60 };
                    let x = clock.l + if small { 6 } else { 24 };
                    let y = clock.t + if small { 28 } else { 24 };
                    let weather_icon = if now.code > 1 {
                        Icon::Cloud
                    } else if now.day {
                        Icon::Sun
                    } else {
                        Icon::Moon
                    };
                    icon(weather_icon, x + size / 8, y, size * 4 / 5, low);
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
                    txt(name, r.l + pad, r.t + 10, r.r - pad, r.t + 34, 13, 500, low);
                    label_right(
                        dc,
                        value,
                        rect(r.l + pad, r.t + 30, r.r - pad, r.t + 53),
                        dp(if small { 11 } else { 17 }),
                        600,
                        ink,
                    );
                    let (l, right, y) = (r.l + pad, r.r - pad, r.t + 57);
                    rounded(dc, rect(l, y, right, y + 10), dp(10), rail);
                    if let Some(part) = part.filter(|v| *v <= 1000) {
                        let end = l + (right - l) * part as i32 / 1000;
                        if end > l {
                            if !hc && look.theme != 4 {
                                glass::ambient(
                                    dc,
                                    rect(l, y - 7, end, y + 17),
                                    theme(color, 13),
                                    116,
                                );
                            }
                            rounded(dc, rect(l, y, end, y + 10), dp(10), metric_ink(color));
                        }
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
                        "Музыка не подключена".to_owned()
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
                icon(
                    glyph,
                    strip.l + 16,
                    strip.t + if w >= 620 { 25 } else { 14 },
                    18,
                    accent,
                );
                let power = d.power.borrow();
                let cut = if small || w >= 620 {
                    strip.r - 10
                } else {
                    strip.l + (strip.r - strip.l) * 56 / 100
                };
                txt(
                    &line,
                    strip.l + 44,
                    strip.t + if w >= 620 { 20 } else { 0 },
                    cut,
                    strip.b,
                    13,
                    600,
                    ink,
                );
                if !small && w < 620 {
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
            // Status readout, not six fake on/off switches. Unknown never resembles success.
            use crate::island_system_status::{OutputEndpoint, link_caption};
            let aggregate = d.home_system_view().unwrap_or_default();
            let output = match aggregate.output {
                OutputEndpoint::Available {
                    percent,
                    muted: true,
                } => {
                    if w < 700 {
                        format!("{percent}% · Без звука")
                    } else {
                        format!("{percent}% · Заглушено")
                    }
                }
                OutputEndpoint::Available {
                    percent,
                    muted: false,
                } => format!("{percent}%"),
                OutputEndpoint::Unavailable => "Нет данных".to_owned(),
            };
            let values = [
                ("Ethernet", link_caption(aggregate.links.ethernet)),
                ("Wi-Fi", link_caption(aggregate.links.wifi)),
                ("Bluetooth", aggregate.bluetooth.caption()),
                ("Микрофон", aggregate.capture.caption()),
                ("Звук · выход", output.as_str()),
                ("Интернет / VPN", "Не проверяется"),
            ];
            let panel_top = if w >= 620 { 420 } else { 394 };
            if w < 620 || hc {
                wash(rect(16, panel_top, w - 16, 495), 14, card, panel);
            } else {
                rounded(
                    dc,
                    rect(24, panel_top, w - 24, panel_top + 1),
                    dp(1),
                    blend(edge, panel, 45),
                );
            }
            txt(
                "Состояние системы",
                28,
                panel_top + 2,
                w - 24,
                panel_top + 20,
                11,
                600,
                low,
            );
            let missing = values[..5]
                .iter()
                .filter(|(_, value)| *value == "Нет данных")
                .count();
            if w >= 620 && missing < 5 {
                let right = if missing == 0 {
                    d.power.borrow().summary.clone()
                } else {
                    format!("Без данных: {missing} из 5")
                };
                label_right(
                    dc,
                    &right,
                    rect(w / 2, panel_top + 2, w - 28, panel_top + 20),
                    dp(11),
                    500,
                    low,
                );
            }
            if d.content_height.get() < 490 {
                txt(
                    "Недостаточно места для статуса",
                    28,
                    445,
                    w - 25,
                    486,
                    12,
                    500,
                    low,
                );
            } else if missing == 5 {
                txt(
                    "Нет свежих системных данных",
                    28,
                    panel_top + 22,
                    w - 28,
                    panel_top + 43,
                    14,
                    600,
                    ink,
                );
                txt(
                    if w >= 620 {
                        "Сеть, Bluetooth и аудио пока не измерены · VPN не проверяется"
                    } else {
                        "Сеть, Bluetooth, аудио · VPN не проверяется"
                    },
                    28,
                    panel_top + 44,
                    w - 28,
                    492,
                    if look.theme == 4 && w >= 620 { 12 } else { 11 },
                    if look.theme == 4 { 500 } else { 400 },
                    low,
                );
            } else {
                for (index, (r, (name, value))) in scene::home_status_cells(w)
                    .into_iter()
                    .zip(values)
                    .enumerate()
                {
                    // One status rail instead of six competing cards at the full width.
                    if w < 620 {
                        wash(r, 8, blend(card, tile, 9), panel);
                    } else if index != 0 {
                        rounded(
                            dc,
                            rect(r.l - 2, r.t + 4, r.l - 1, r.b - 4),
                            1,
                            blend(edge, panel, 30),
                        );
                    }
                    let short = w < 700;
                    let name = if short && name == "Интернет / VPN" {
                        "Интернет/VPN"
                    } else {
                        name
                    };
                    let value = match value {
                        "Нет данных" if w >= 620 => "—",
                        "Локальная связь" if short => "Связь есть",
                        "Нет активной связи" => "Нет связи",
                        "Нет входа по умолчанию" => {
                            if short {
                                "Нет входа"
                            } else {
                                "Нет по умолч."
                            }
                        }
                        "Вход не заглушён" if short => "Не заглушён",
                        "Вход заглушён" if short => "Заглушён",
                        "Не проверяется" if short => "Нет оценки",
                        x => x,
                    };
                    let name_end = r.t + if short { 15 } else { 18 };
                    txt(
                        name,
                        r.l + 5,
                        r.t + 1,
                        r.r - 4,
                        name_end,
                        if short { 11 } else { 12 },
                        500,
                        low,
                    );
                    txt(
                        value,
                        r.l + 5,
                        name_end,
                        r.r - 4,
                        r.b - 1,
                        if short { 11 } else { 13 },
                        600,
                        ink,
                    );
                }
            }
        }
        Page::Volume => {
            let muted = d.volume_read.get().is_some_and(|state| state.muted());
            icon(
                if muted { Icon::Muted } else { Icon::Sound },
                20,
                68,
                24,
                ink,
            );
            txt(
                if muted {
                    "Звук выключен"
                } else {
                    "Громкость"
                },
                56,
                62,
                w - 126,
                98,
                19,
                600,
                ink,
            );
            let (l, right) = (22, w - 22);
            rounded(dc, rect(l, 122, right, 130), dp(8), rail);
            if let Some(state) = d.volume_read.get() {
                let x = l + (state.display_percent() as i32 * (right - l)) / 100;
                // A read-only meter: do not paint a draggable knob or nonzero fill at 0%.
                if x > l {
                    rounded(
                        dc,
                        rect(l, 122, x, 130),
                        dp(8),
                        if muted { low } else { accent },
                    );
                }
                label_right(
                    dc,
                    &format!("{}%", state.display_percent()),
                    rect(w - 122, 62, w - 62, 98),
                    dp(19),
                    600,
                    ink,
                );
                txt(
                    "Устройство вывода по умолчанию",
                    l,
                    144,
                    right,
                    166,
                    13,
                    400,
                    low,
                );
            } else {
                txt(
                    "Устройство вывода недоступно",
                    l,
                    144,
                    right,
                    166,
                    13,
                    500,
                    low,
                );
            }
        }
        Page::Timer => {
            if scene::timer_has_icon(w) && !d.frame.get().is_some_and(|g| g.morph && g.source == 2)
            {
                let group = super::morph_text::group(dc, rect(16, 77, 48, 109));
                if group.visible {
                    icon(Icon::Clock, 18, 79, 28, ink);
                }
            }
            let sec = f
                .remaining(Instant::now())
                .unwrap_or(if matches!(f, Focus::Idle) { 300 } else { 0 });
            let cap = match f {
                Focus::Idle => "Таймер",
                Focus::Running(_) if w < 374 => "Идёт",
                Focus::Paused(_) => "Пауза",
                Focus::Done => "Готово",
                Focus::Running(_) => "До конца",
            };
            let end = scene::timer_cut(w) - 3;
            let label = scene::timer_text_left(w);
            // Keep the numerals stationary. During a transition the source clock
            // may occupy this row temporarily: reveal neither half of the timer.
            let timer_bounds = rect(label, 67, end, 117);
            let group = super::morph_text::group(dc, timer_bounds);
            let clear = d
                .frame
                .get()
                .filter(|g| g.morph && g.source == 2)
                .is_none_or(|g| timer_rest_visible(d, g));
            if group.visible && clear {
                txt(cap, label, 67, end, 87, 12, 500, low);
                txt(
                    &format!("{:02}:{:02}", sec / 60, sec % 60),
                    label,
                    85,
                    end,
                    117,
                    24,
                    650,
                    ink,
                );
            }
        }
        Page::Power => {
            icon(Icon::Power, 20, 68, 24, ink);
            txt("Питание", 56, 62, w - 60, 98, 19, 600, ink);
            let power = d.power.borrow();
            let mid = w / 2;
            let charge = power.percent.map(|p| format!("{p}%"));
            for (l, r, name, value, detail) in [
                (16, mid - 5, "Источник", power.source, ""),
                (
                    mid + 5,
                    w - 16,
                    "Батарея",
                    charge.as_deref().unwrap_or("—"),
                    power.battery,
                ),
            ] {
                box_(rect(l, 106, r, 192), 14, card, edge);
                txt(name, l + 14, 114, r - 10, 133, 13, 400, low);
                let long = value.chars().count() > 8;
                txt(
                    value,
                    l + 14,
                    134,
                    r - 10,
                    162,
                    if long { 15 } else { 21 },
                    600,
                    ink,
                );
                txt(detail, l + 14, 163, r - 10, 183, 12, 400, low);
            }
        }
        #[cfg(feature = "gsmtc-media")]
        Page::Music => {
            use crate::island_media_center::MediaLayout;
            let layout = d.media_layout.get();
            let v = d.media_view.borrow();
            let a = scene::media_player(w, layout);
            if layout != MediaLayout::LyricsOnly {
                let player = rect(a.l, a.t, a.r, a.b);
                let solo = scene::media_wide_solo(w, layout);
                let plate_ready = d
                    .frame
                    .get()
                    .is_none_or(|g| music_player_plate_ready(d, g, player));
                if plate_ready && (!solo || hc) {
                    wash(player, 18, card, panel);
                }
                let cover = scene::media_cover(w, layout);
                let info = scene::media_info(w, layout);
                let (l, top) = (cover.l, cover.t);
                let art = rect(cover.l, cover.t, cover.r, cover.b);
                let art_image = (!hc).then(|| track_art(d)).flatten();
                let art_accent = art_image.as_ref().map_or(accent, |a| rgb(a.tint));
                let player_accent = blend(accent, art_accent, 44);
                if plate_ready {
                    // Both album-light pools are confined to that same complete plate.
                    if !hc && look.theme != 4 && art_image.is_some() {
                        glass::ambient(
                            dc,
                            rect(a.l + 8, a.t + 8, (a.l + 255).min(a.r - 8), a.t + 142),
                            art_accent,
                            70,
                        );
                        glass::ambient(
                            dc,
                            rect(a.l + 140, a.t + 8, a.r - 8, a.t + 138),
                            player_accent,
                            34,
                        );
                    }
                    if !solo {
                        primary_crown(player, 18, player_accent);
                    }
                    if solo {
                        page_entry_accent(player, player_accent, art_image.is_some());
                    }
                }
                // Only the actual layered moving-page pass has a later shared
                // cover/header draw. Avoid a stationary second plate there;
                // keep the complete resting fallback in all other paint paths.
                let travelling = !draw_contour
                    && super::morph_text::active(dc)
                    && d.frame.get().and_then(|g| travelling_cover(d, g)).is_some();
                if !travelling
                    && d.frame
                        .get()
                        .filter(|g| g.morph)
                        .is_none_or(|g| page_gate(d, g).opacity(art) > 0)
                {
                    wash(
                        art,
                        18,
                        if art_image.is_some() {
                            blend(tile, art_accent, 26)
                        } else {
                            blend(tile, theme(0x9c7fdc, 8), 24)
                        },
                        panel,
                    );
                    let sz = dp(cover.r - cover.l - 2)
                        .min(dp(d.fit_y(cover.b - 1) - d.fit_y(top + 1)))
                        .max(1);
                    if !art_image.is_some_and(|a| a.draw(dc, dp(l + 1), dp(d.fit_y(top + 1)), sz)) {
                        if solo {
                            if !hc && look.theme != 4 {
                                glass::ambient(
                                    dc,
                                    rect(cover.l + 8, cover.t + 10, cover.r - 8, cover.b - 8),
                                    accent,
                                    42,
                                );
                            }
                            let glyph = dp(58).min(sz);
                            stroke_icon(
                                dc,
                                Icon::Music,
                                dp(l + 1) + (sz - glyph) / 2,
                                dp(d.fit_y(top + 1)) + (sz - glyph) / 2,
                                glyph,
                                low,
                            );
                        } else {
                            icon(
                                Icon::Music,
                                l + (cover.r - cover.l - 36) / 2,
                                top + (cover.b - cover.t - 36) / 2,
                                36,
                                low,
                            );
                        }
                    }
                }
                let title = if !d.media_enabled.get() {
                    "Музыка не подключена"
                } else if v.title.is_empty() {
                    "Нет активного трека"
                } else {
                    &v.title
                };
                let (
                    title_bottom,
                    artist_top,
                    artist_bottom,
                    album_top,
                    album_bottom,
                    source_top,
                    source_bottom,
                ) = if solo {
                    (193, 195, 218, 220, 240, 242, 260)
                } else {
                    (
                        top + 28,
                        top + 30,
                        top + 52,
                        top + 53,
                        top + 75,
                        top + 76,
                        top + 99,
                    )
                };
                // The title/artist pair is complete in its own right; album
                // and source are a second whole pair. The moving anchor hands
                // over only once the primary pair clears the travelling art.
                let info_box = rect(info.l - 2, info.t - 2, info.r + 2, artist_bottom + 2);
                let group = super::morph_text::group(dc, info_box);
                let primary_ready = group.visible
                    && d.frame
                        .get()
                        .filter(|g| g.morph)
                        .is_none_or(|g| music_info_ready(d, g));
                if primary_ready {
                    txt(
                        title,
                        info.l,
                        info.t,
                        info.r,
                        title_bottom,
                        if solo { 26 } else { 20 },
                        650,
                        ink,
                    );
                    txt(
                        if !d.media_enabled.get() || v.artist.is_empty() {
                            "Исполнитель недоступен"
                        } else {
                            &v.artist
                        },
                        info.l,
                        artist_top,
                        info.r,
                        artist_bottom,
                        if solo { 16 } else { 14 },
                        500,
                        low,
                    );
                }
                drop(group);
                if primary_ready {
                    let box_ = rect(info.l - 2, album_top - 1, info.r + 2, source_bottom + 2);
                    let group = super::morph_text::group(dc, box_);
                    if group.visible && travelling_control_clear(d, box_) {
                        txt(
                            if !d.media_enabled.get() || v.album.is_empty() {
                                "Альбом недоступен"
                            } else {
                                &v.album
                            },
                            info.l,
                            album_top,
                            info.r,
                            album_bottom,
                            if solo { 15 } else { 13 },
                            400,
                            low,
                        );
                        txt(
                            if !d.media_enabled.get() {
                                "Подключение вручную"
                            } else if v.source.is_empty() {
                                "Источник недоступен"
                            } else {
                                player_name(&v.source)
                            },
                            info.l,
                            source_top,
                            info.r,
                            source_bottom,
                            if solo { 14 } else { 13 },
                            400,
                            low,
                        );
                    }
                }
                if d.media_enabled.get() {
                    let track = scene::media_seek(w, layout);
                    let mid = (track.t + track.b) / 2;
                    let seek_box = rect(track.l - 6, track.t - 5, track.r + 6, 309);
                    {
                        let group = super::morph_text::group(dc, seek_box);
                        if group.visible && travelling_control_clear(d, seek_box) {
                            if let Some(t) = v.timeline {
                                let format =
                                    |ms: i64| format!("{}:{:02}", ms / 60_000, (ms / 1000) % 60);
                                let base = rect(track.l, mid - 2, track.r, mid + 2);
                                rounded(dc, base, dp(4), edge);
                                let end = t.duration_ms();
                                if end > 0 {
                                    let x = track.l
                                        + ((track.r - track.l) as i64 * t.elapsed_ms() / end)
                                            as i32;
                                    if x > track.l {
                                        rounded(
                                            dc,
                                            rect(track.l, mid - 2, x, mid + 2),
                                            dp(4),
                                            player_accent,
                                        );
                                    }
                                    if t.seek_window_ms().is_some() {
                                        rounded(
                                            dc,
                                            rect(x - 5, mid - 5, x + 5, mid + 5),
                                            dp(10),
                                            ink,
                                        );
                                    }
                                }
                                let time_top = if solo { 293 } else { 292 };
                                txt(
                                    &format(t.elapsed_ms()),
                                    track.l,
                                    time_top,
                                    track.l + 65,
                                    307,
                                    11,
                                    500,
                                    ink,
                                );
                                txt(
                                    &format!(
                                        "-{} / {}",
                                        format(t.remaining_ms()),
                                        format(t.duration_ms())
                                    ),
                                    track.r - 110,
                                    time_top,
                                    track.r,
                                    307,
                                    11,
                                    400,
                                    low,
                                );
                                txt(
                                    "По данным источника",
                                    track.l + 70,
                                    time_top,
                                    track.r - 112,
                                    307,
                                    10,
                                    400,
                                    low,
                                );
                            } else {
                                txt(
                                    "Позиция и длительность недоступны",
                                    track.l,
                                    if solo { 271 } else { 274 },
                                    track.r,
                                    if solo { 293 } else { 299 },
                                    12,
                                    400,
                                    low,
                                );
                            }
                        }
                    }
                    for act in [
                        Action::Previous,
                        if d.playing() {
                            Action::Pause
                        } else {
                            Action::Play
                        },
                        Action::Next,
                    ] {
                        let logical = scene::transport(w, layout, act);
                        let bounds =
                            rect(logical.l - 3, logical.t - 3, logical.r + 3, logical.b + 3);
                        let previous = scene::transport(w, layout, Action::Previous);
                        let next = scene::transport(w, layout, Action::Next);
                        let center = scene::transport(w, layout, Action::Play);
                        let row = rect(previous.l - 6, center.t - 6, next.r + 6, center.b + 6);
                        if !travelling_control_clear(d, row) {
                            continue;
                        }
                        let group = super::morph_text::group_in(dc, bounds, row);
                        if !group.visible {
                            continue;
                        }
                        let fitted = rect(logical.l, logical.t, logical.r, logical.b);
                        let side = (fitted.r - fitted.l).min(fitted.b - fitted.t).max(1);
                        let x = (fitted.l + fitted.r - side) / 2;
                        let y = (fitted.t + fitted.b - side) / 2;
                        let r = scene::rect(x, y, x + side, y + side);
                        let live = v.actions & act.bit() != 0;
                        let hot = d.hot.get() == Some(Target::Transport(act));
                        let main = matches!(act, Action::Play | Action::Pause);
                        if main && live && !hc && look.theme != 4 {
                            let face = theme(if hot { 0xdbcaff } else { 0xc6b5ff }, 13);
                            wash(r, 27, blend(face, ink, 16), face);
                            glass::ring(dc, r, dp(1).max(1) as f32, blend(face, ink, 25));
                        } else if main || hot {
                            wash(r, 27, blend(card, ink, if hot { 18 } else { 9 }), panel);
                            if main && live {
                                glass::ring(dc, r, dp(1).max(1) as f32, blend(edge, ink, 38));
                            }
                        }
                        let glyph = if main && live && !hc && look.theme != 4 {
                            rgb(0x1a142d)
                        } else if live {
                            ink
                        } else {
                            blend(edge, low, 23)
                        };
                        symbol(
                            act,
                            (logical.l + logical.r) / 2,
                            (logical.t + logical.b) / 2,
                            if main { 11 } else { 9 },
                            glyph,
                        );
                    }
                    let (left, right) = if solo {
                        (info.l, info.r)
                    } else {
                        (a.l + 16, a.r - 12)
                    };
                    let box_ = rect(left - 1, 358, right + 1, 390);
                    let group = super::morph_text::group(dc, box_);
                    if group.visible && travelling_control_clear(d, box_) {
                        txt(
                            if v.result.is_empty() {
                                v.state
                            } else {
                                v.result
                            },
                            left,
                            if solo { 360 } else { 359 },
                            right,
                            375,
                            12,
                            600,
                            ink,
                        );
                        let mode = match v.mode {
                            Mode::Fixed => "Выбран вручную",
                            Mode::ChooseAgain => "Выбери плеер",
                            Mode::FollowWindows => "Текущая сессия Windows",
                        };
                        txt(mode, left, 375, right, 389, 11, 400, low);
                    }
                } else {
                    if solo {
                        txt(
                            "Медиа доступны только после согласия.",
                            info.l,
                            271,
                            info.r,
                            306,
                            12,
                            400,
                            low,
                        );
                    } else {
                        txt(
                            "Отображение данных медиасессии только после согласия.",
                            a.l + 16,
                            275,
                            a.r - 16,
                            306,
                            12,
                            400,
                            low,
                        );
                    }
                }
            }
            // The lyrics body and its local actions appear as one coherent
            // unit. During morph a partly visible lyric sheet is not a UI.
            if let Some(r) = scene::media_lyrics(w, layout)
                && d.frame
                    .get()
                    .filter(|g| g.morph)
                    .is_none_or(|g| lyrics_panel_ready(d, g))
            {
                let _whole = super::morph_text::group(dc, rect(r.l - 2, r.t - 2, r.r + 2, r.b + 2));
                wash(r, 18, card, panel);
                txt(
                    "ТЕКСТ КОМПОЗИЦИИ",
                    r.l + 16,
                    r.t + 16,
                    r.r - 16,
                    r.t + 38,
                    12,
                    600,
                    low,
                );
                let key = d.track_key();
                let mut local = d.local_lyrics.borrow_mut();
                let doc = local.reconcile(key);
                let mut viewport = d.lyric_view.borrow_mut();
                viewport.layout = layout;
                let sample = v.timeline.map(|t| t.elapsed_ms());
                match viewport.frame(key, doc, sample, d.lyric_offset.get(), 6) {
                    crate::island_media_center::LyricFrame::Rows {
                        range,
                        active,
                        following,
                    } => {
                        if let Some(doc) = doc {
                            for (row, index) in range.enumerate() {
                                let y = r.t + 82 + row as i32 * 23;
                                let selected = active == Some(index);
                                if selected {
                                    box_(
                                        rect(r.l + 10, y, r.r - 10, y + 23),
                                        7,
                                        blend(card, accent, 23),
                                        blend(edge, accent, 28),
                                    );
                                }
                                txt(
                                    &doc.lines[index].text,
                                    r.l + 18,
                                    y,
                                    r.r - 16,
                                    y + 23,
                                    if layout == MediaLayout::LyricsOnly {
                                        18
                                    } else {
                                        16
                                    },
                                    if selected { 650 } else { 400 },
                                    if selected { ink } else { low },
                                );
                            }
                            txt(
                                &format!(
                                    "{} · смещение {:+.2} с",
                                    if sample.is_none() {
                                        "Нет позиции"
                                    } else if following {
                                        "Авто"
                                    } else {
                                        "Вручную"
                                    },
                                    d.lyric_offset.get() as f64 / 1000.
                                ),
                                r.l + 16,
                                r.b - 57,
                                r.r - 16,
                                r.b - 37,
                                11,
                                400,
                                low,
                            );
                        }
                    }
                    _ => {
                        txt(
                            "Нет текста",
                            r.l + 16,
                            r.t + 87,
                            r.r - 16,
                            r.t + 120,
                            25,
                            650,
                            ink,
                        );
                        txt(
                            if !d.media_enabled.get() || d.lyric_status.get().is_empty() {
                                "Текст не загружен."
                            } else {
                                d.lyric_status.get()
                            },
                            r.l + 16,
                            r.t + 123,
                            r.r - 16,
                            r.t + 145,
                            13,
                            400,
                            low,
                        );
                        // No fictitious online lookup or manufactured lyrics. The actual
                        // local-file action is supplied by scene::buttons.
                    }
                }
            }
        }
    }
    let tab_moving = if !transforming && !hc {
        d.tab_position(now)
    } else {
        None
    };
    if let Some(i) = tab_moving {
        let (i, gain) = d.tab_motion.get().map_or((i, 100), |m| m.selection(now));
        let pos = i.clamp(0., (Page::TABS.len() - 1) as f32);
        let index = pos.floor() as usize;
        let a = scene::tab_rect(w, index);
        let b = scene::tab_rect(w, (index + 1).min(Page::TABS.len() - 1));
        let x = |v: i32, z: i32| v + ((z - v) as f32 * (pos - index as f32)).round() as i32;
        let area = rect(x(a.l, b.l), a.t, x(a.r, b.r), a.b);
        box_(
            area,
            12,
            blend(panel, active, gain),
            blend(panel, blend(edge, accent, 80), gain),
        );
    }
    for b in scene::buttons_with_clipboard(d, w, clipboard_frame.as_ref()) {
        // These are drawings of existing controls; pointer/key dispatch still
        // requires a settled frame at the original final hit rectangle.
        let mut r = b.area;
        if let Some(flow) = flow {
            if r.t == 65 {
                if 65 - flow.lift < 41 || w < 340 {
                    continue;
                }
                if let Target::Tab(p) = b.target
                    && let Some(i) = Page::TABS.iter().position(|v| *v == p)
                {
                    r = scene::tab_rect_projected(w, i, horizontal_tabs(w, target_w));
                }
            } else if page == Page::Aurora && b.target == Target::Aurora {
                r = scene::aurora_action_layout(w, scene::narrow(target_w));
            } else if page == Page::Pc
                && matches!(b.target, Target::Tab(Page::Power | Page::Volume))
            {
                let y = scene::pc_group_actions(target_w)[0].t;
                r.b += y - r.t;
                r.t = y;
            }
        }
        if !scene::button_fits(r, w, h) {
            continue;
        }
        #[cfg(feature = "gsmtc-media")]
        if matches!(b.target, Target::Transport(_) | Target::MediaSeek) {
            continue; // drawn with the page as round symbols
        }
        #[cfg(feature = "gsmtc-media")]
        if matches!(
            b.target,
            Target::LyricImport
                | Target::LyricScroll(_)
                | Target::LyricFollow
                | Target::LyricOffset(_)
        ) && d
            .frame
            .get()
            .filter(|g| g.morph)
            .is_some_and(|g| !lyrics_panel_ready(d, g))
        {
            continue; // same complete-sheet geometry as the lyric body
        }
        let tab = r.t == 65;
        // The entire control must fit: never show an empty piece of the selected
        // background or half a tab while its caption is still outside the rim.
        let pad = if !hc && look.theme != 4 && b.primary {
            6
        } else {
            1
        };
        let bounds = rect(r.l - pad, r.t - pad, r.r + pad, r.b + pad);
        let whole = if tab {
            rect(12, 59, w - 12, 105)
        } else {
            bounds
        };
        #[cfg(feature = "gsmtc-media")]
        let whole = if matches!(b.target, Target::MediaLayout(_)) {
            // The layout selector is one segmented control, not three independent
            // context-free routes. No segment appears before the whole rail fits.
            rect(10, 100, w - 10, 140)
        } else {
            whole
        };
        #[cfg(feature = "gsmtc-media")]
        if !travelling_control_clear(d, whole) {
            continue;
        }
        let partial_tool = flow.is_some() && page == Page::Tools && !tab && !on_surface(whole);
        // An entire 72-DIP timer row need not fit before its leading word.
        // Partial rows are passive children, with normal ink and icon gates,
        // never a fabricated label or an early target.
        // A Home projection has already presented these passive wells. After
        // the full-page handoff match the ordinary group admission in cached
        // repaint too, without dimming the selected tab or footer a second time.
        // The flag is scoped to precisely the nav and bottom descriptor row.
        let home_control = page == Page::Home
            && (tab
                || matches!(
                    b.target,
                    Target::Focus
                        | Target::Presets
                        | Target::Tab(Page::Timer | Page::Power)
                        | Target::Aurora
                ));
        let group = (!partial_tool)
            .then(|| super::morph_text::group_in_with_home_mode(dc, bounds, whole, home_control));
        if group.as_ref().is_some_and(|group| !group.visible) {
            continue;
        }
        let hot = flow.is_none() && d.hot.get() == Some(b.target);
        let quick = scene::is_home_tile(page, b.target);
        #[cfg(feature = "gsmtc-media")]
        let media_segment = matches!(b.target, Target::MediaLayout(_));
        #[cfg(not(feature = "gsmtc-media"))]
        let media_segment = false;
        let strong = b.primary && !tab && !media_segment;
        let face = if !hc && look.theme == 4 && b.primary {
            // Pure is a light palette. Keep dark ink on a light selected surface,
            // not the darker saturated control face used in the other themes.
            blend(panel, accent, 16)
        } else if strong {
            theme(0x7551ad, 13)
        } else if b.primary {
            active
        } else if tab {
            panel
        } else {
            tile
        };
        let fore = if !hc && look.theme == 4 && b.primary {
            ink
        } else if strong {
            theme(0xffffff, 14)
        } else if b.primary {
            accent
        } else {
            ink
        };
        let face = lift(face, hot);
        let route_feedback = if quick && !transforming {
            d.press_phase(now)
                .filter(|(x, y, _)| *x >= r.l && *x < r.r && *y >= r.t && *y < r.b)
        } else {
            None
        };
        if quick && !transforming && d.keyboard.current() == Some(b.target) {
            // Distinct from hover and entirely inside the target, including at narrow widths.
            let area = rect(r.l + 1, r.t + 1, r.r - 1, r.b - 1);
            rounded(dc, area, dp(20), ink);
            rounded(
                dc,
                inset(area, dp(2).max(2)),
                dp(17),
                if hc { panel } else { tile },
            );
        } else if quick && !hc {
            // Actual routes, not On/Off toggles. A quiet recessed icon well
            // indicates they are actions; only real pointer/press feedback
            // lights the whole hit target and shows the directional cue.
            let area = rect(r.l, r.t, r.r, r.b);
            if hot || route_feedback.is_some() {
                let gain = route_feedback.map_or(0, |(_, _, p)| ((1. - p) * 12.) as u32);
                box_(
                    area,
                    12,
                    blend(card, ink, 10 + gain),
                    blend(edge, ink, 24 + gain),
                );
                if w >= 620 {
                    icon(Icon::Forward, r.r - 16, r.t + 5, 12, ink);
                }
            } else if w < 620 {
                wash(area, 12, tile, panel);
            } else {
                let top = d.fit_y(r.t);
                let end = d.fit_y(r.t + 41);
                let side = 36.min((end - top - 3).max(1));
                let cx = (r.l + r.r) / 2;
                let y = (top + end - side) / 2;
                let well = scene::rect(
                    dp(cx - side / 2),
                    dp(y),
                    dp(cx - side / 2 + side),
                    dp(y + side),
                );
                wash(well, 11, blend(card, ink, 6), panel);
            }
        } else if page == Page::Tools && !tab && !hc && !hot {
            rounded(
                dc,
                rect(r.l, r.b, r.r, r.b + 1),
                dp(1),
                blend(edge, panel, 45),
            );
        } else if !tab || (b.primary && tab_moving.is_none()) || (hot && tab_moving.is_none()) {
            // Never expand a painted tab beyond its actual hit target.
            let area = rect(r.l, r.t, r.r, r.b);
            if !hc && !b.primary && !hot && !tab {
                // Inactive controls still have a clear filled hit surface. Save bright
                // borders for focus, interaction and the primary action.
                let color = match page {
                    Page::Tools if r.t == 118 => blend(card, accent, 20),
                    _ => card,
                };
                wash(area, 12, color, panel);
            } else {
                if !hc && look.theme != 4 && b.primary {
                    glass::ambient(dc, rect(r.l - 5, r.t - 6, r.r + 5, r.b + 6), accent, 85);
                }
                box_(
                    area,
                    if tab {
                        12
                    } else if scene::is_home_tile(page, b.target) {
                        15
                    } else {
                        12
                    },
                    face,
                    if tab && b.primary {
                        blend(edge, accent, 80)
                    } else if tab {
                        face
                    } else if hot {
                        lift(blend(edge, accent, 45), true)
                    } else if b.primary {
                        accent
                    } else {
                        edge
                    },
                );
            }
        }
        if !hc
            && !transforming
            && let Some((x, y, p)) = d.press_phase(now)
            && x >= r.l
            && x < r.r
            && y >= r.t
            && y < r.b
        {
            let radius = (8. + 42. * p) as i32;
            let a = rect(
                (x - radius).max(r.l + 1),
                (y - radius).max(r.t + 1),
                (x + radius).min(r.r - 1),
                (y + radius).min(r.b - 1),
            );
            glass::ambient(
                dc,
                a,
                if quick { ink } else { accent },
                ((if quick { 20. } else { 32. }) * (1. - p)) as u32,
            );
        }
        let wide = r.r - r.l;
        if tab {
            let c = if b.primary || hot { ink } else { low };
            if let Some(ic) = b.icon {
                if flow.is_some() && target_w >= 400 && w < 400 {
                    icon(ic, (r.l + r.r) / 2 - 8, (r.t + r.b) / 2 - 8, 16, c);
                } else if !horizontal_tabs(w, if flow.is_some() { target_w } else { w }) {
                    icon(ic, (r.l + r.r) / 2 - 7, r.t + 3, 14, c);
                    label_center(
                        dc,
                        &b.text,
                        rect(r.l + 1, r.t + 17, r.r - 1, r.b),
                        dp(tab_vertical_size(w)),
                        500,
                        c,
                    );
                } else {
                    let name = if flow.is_some()
                        && let Target::Tab(p) = b.target
                    {
                        nav_caption(p, w)
                    } else {
                        &b.text
                    };
                    let block = tab_block(name).min(wide - 4);
                    let x = (r.l + r.r - block) / 2;
                    let y = (r.t + r.b) / 2 - 8;
                    // Same outline in all selection states and sizes. The
                    // existing pill and text weight indicate selected page.
                    icon(ic, x, y, 16, c);
                    let weight = if b.primary { 600 } else { 500 };
                    txt(name, x + 22, r.t, r.r - 2, r.b, 13, weight, c);
                }
            }
            continue;
        }

        if page == Page::Tools && r.t == 118 {
            let timer = b.target == Target::Tab(Page::Timer);
            let detail = if timer {
                match f {
                    Focus::Running(_) => {
                        let left = f.remaining(now).unwrap_or(0);
                        format!("Осталось {:02}:{:02}", left / 60, left % 60)
                    }
                    Focus::Paused(_) => "Пауза".into(),
                    Focus::Done => "Завершён".into(),
                    Focus::Idle => "Готов к запуску".into(),
                }
            } else {
                "Локальный редактор".to_owned()
            };
            let size = (d.fit_y(r.b) - d.fit_y(r.t) - 8).clamp(12, 32);
            let x = r.l + 12;
            let y = (d.fit_y(r.t) + d.fit_y(r.b) - size) / 2;
            if let Some(ic) = b.icon {
                let (x, y, s) = (px(x), py(y), dp(size));
                if on_surface(scene::rect(x - 1, y - 1, x + s + 1, y + s + 1)) {
                    stroke_icon(dc, ic, x, y, s, low);
                }
            }
            let left = x + size + 8;
            let right = if w >= 550 { r.r - 34 } else { r.r - 8 };
            if w >= 550 {
                icon(Icon::Forward, r.r - 24, (r.t + r.b) / 2 - 8, 16, low);
            }
            txt(&b.text, left, r.t + 8, right, r.t + 36, 16, 600, ink);
            txt(&detail, left, r.t + 36, right, r.b - 7, 12, 400, low);
            continue;
        }
        let stack = quick;
        let text_top = if quick && b.text.is_empty() {
            r.b
        } else {
            r.t + if r.b - r.t < 60 { 25 } else { 41 }
        };
        let glyph_ink = if hc {
            fore
        } else if quick || hot || b.primary {
            ink
        } else {
            low
        };
        if let Some(ic) = b.icon {
            if stack {
                // The logical content can compress vertically on shorter work areas.
                // Reserve the actual painted caption band before sizing the graphic.
                let top = d.fit_y(r.t);
                let bottom = d.fit_y(text_top);
                let desired = if r.b - r.t < 60 { 19 } else { 26 };
                let sz = desired.min((bottom - top - 2).max(1));
                stroke_icon(
                    dc,
                    ic,
                    dp((r.l + r.r - sz) / 2),
                    dp((top + bottom - sz) / 2),
                    dp(sz),
                    glyph_ink,
                );
            } else {
                let x = if b.text.is_empty() {
                    (r.l + r.r) / 2 - 8
                } else {
                    r.l + 10
                };
                icon(ic, x, (r.t + r.b) / 2 - 8, 16, glyph_ink);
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
                dp(if quick && !scene::narrow(w) {
                    scene::home_quick_label_size(w)
                } else {
                    12
                }),
                if quick && (hot || route_feedback.is_some()) {
                    600
                } else {
                    500
                },
                if quick {
                    if hot || route_feedback.is_some() {
                        ink
                    } else {
                        low
                    }
                } else {
                    fore
                },
            );
        } else if wide > 24 && !b.text.is_empty() {
            if page == Page::Tools && b.target == Target::Tab(Page::Clipboard) {
                let right = if w >= 550 { r.r - 30 } else { r.r - 6 };
                let mid = r.t + 20;
                txt(&b.text, l, r.t + 1, right, mid, 13, 600, fore);
                txt("История по согласию", l, mid, right, r.b - 1, 11, 400, low);
                if w >= 550 {
                    icon(Icon::Forward, r.r - 24, (r.t + r.b) / 2 - 8, 16, low);
                }
            } else if b.icon.is_none() {
                label_center(dc, &b.text, rect(l, r.t, r.r - 7, r.b), dp(13), 600, fore);
            } else {
                txt(&b.text, l, r.t, r.r - 4, r.b, 13, 500, fore);
            }
        }
    }
    if let Some(frame) = clipboard_frame {
        // Same immutable frame supplied labels and every action rectangle.
        // The ephemeral preview drops here; pending state keeps metadata only.
        d.stage_clipboard_paint(clipboard_revision, frame.stamp(w, h));
    }
}

/// Readable part of an application id, e.g. "Spotify.exe" or "MSEdge.site.profile". The menu that
/// chooses between players keeps the full id.
#[cfg(feature = "gsmtc-media")]
fn player_name(source: &str) -> &str {
    let head = source
        .split(['!', '.', '_', '\\'])
        .find(|part| !part.is_empty())
        .unwrap_or(source);
    match head {
        "MSEdge" => "Microsoft Edge",
        "Chrome" | "chrome" => "Google Chrome",
        "firefox" | "Firefox" => "Firefox",
        "SpotifyAB" => "Spotify",
        other => other,
    }
}
// Nominal tab block widths at Inter 13 (icon + gap + advance with GDI rounding).
fn tab_block(text: &str) -> i32 {
    22 + match text {
        "Дом" => 32,
        "Инстр." => 46,
        "Главная" => 57,
        "Музыка" => 55,
        "ПК" => 22,
        "Инструменты" => 94,
        "Виджеты" => 64,
        "Аврора" => 52,
        _ => 64,
    }
}
fn tab_vertical_size(width: i32) -> i32 {
    if width < 400 {
        10
    } else if width < 500 {
        11
    } else {
        12
    }
}

#[cfg(all(test, feature = "gsmtc-media"))]
pub(super) fn assert_typography_key_fit(d: &Data) {
    let compact = d.compact_layout(d.logical(d.size.get().0)).core;
    let caption = super::clock_caption(d.clock());
    assert!(
        text_fits_in(d, &caption, 13, 600, compact.l + 38, compact.r - 9),
        "fixed compact clock caption"
    );
    // Existing user-facing route/control geometry; no alternate fit algorithm.
    let prior_page = d.page.get();
    let prior_focus = d
        .focus
        .replace(Focus::Paused(std::time::Duration::from_secs(300)));
    d.page.set(Page::Timer);
    for width in [340, 350, 360, 370, 379, 380, 387, 390, 400, 405, 408] {
        let end = scene::timer_cut(width) - 3;
        for value in ["05:00", "99:59"] {
            assert!(
                text_fits_in_band(
                    d,
                    value,
                    24,
                    650,
                    scene::timer_text_left(width),
                    end,
                    Some(32)
                ),
                "timer {value} width {width}"
            );
        }
        assert!(
            text_fits_in(d, "Звук выключен", 19, 600, 56, width - 126),
            "mute status width {width}"
        );
        assert!(
            text_fits_in(d, "100%", 19, 600, width - 122, width - 62),
            "level width {width}"
        );
        for state in [
            Focus::Idle,
            Focus::Running(Instant::now() + std::time::Duration::from_secs(60)),
            Focus::Paused(std::time::Duration::from_secs(500)),
            Focus::Done,
        ] {
            d.focus.set(state);
            let routes = scene::buttons(d, width);
            assert!(
                routes
                    .iter()
                    .filter(|b| !b.text.is_empty())
                    .all(|b| button_text_fits(d, b)),
                "timer controls {state:?} width {width}"
            );
        }
        d.focus
            .set(Focus::Paused(std::time::Duration::from_secs(300)));
        let buttons = scene::buttons(d, width);
        let b = buttons
            .iter()
            .find(|b| b.target == Target::Focus)
            .expect("timer resume");
        assert_eq!(b.text, "Продолжить");
        assert!(button_text_fits(d, b), "timer resume width {width}");
    }
    d.focus.set(prior_focus);
    d.page.set(Page::Home);
    for width in [340, 550, 620, 640, 700, 750, 800, 850] {
        let controls = scene::buttons(d, width);
        for b in controls.iter().filter(|b| b.area.t == 65) {
            assert!(
                tab_text_fits(d, b, width),
                "native tab width {width} caption {}",
                b.text
            );
        }
        for b in controls
            .iter()
            .filter(|b| scene::is_home_tile(Page::Home, b.target) && !b.text.is_empty())
        {
            assert!(
                text_fits_in(
                    d,
                    &b.text,
                    scene::home_quick_label_size(width),
                    500,
                    b.area.l + 3,
                    b.area.r - 3
                ),
                "Home quick label width {width} {}",
                b.text
            );
        }
        if !scene::narrow(width) {
            let a = scene::home_wide(width);
            for value in ["14,4 / 32,0 ГБ", "128,0 / 256,0 ГБ"] {
                assert!(
                    text_fits_in(d, value, 16, 650, a.metric_left + 49, a.metric_right),
                    "actual Home RAM value fit {width} {value}"
                );
            }
            let b = controls
                .iter()
                .find(|b| b.target == Target::Tab(Page::Music) && b.area.t != 65)
                .expect("wide Home music action");
            assert!(
                text_fits_in(d, &b.text, 13, 500, b.area.l + 33, b.area.r - 4),
                "actual Home media action fit {width}"
            );
        }
    }
    for width in [340, 408, 620, 640, 850] {
        let action = scene::aurora_action(width);
        assert!(
            text_fits_in(d, "Открыть в Studio", 13, 600, action.l + 8, action.r - 7),
            "Aurora CTA text fit {width}"
        );
        if !scene::narrow(width) {
            assert!(
                text_fits_in(
                    d,
                    "Локальный диалог через Studio",
                    17,
                    500,
                    action.l,
                    action.r
                ),
                "Aurora subtitle fit {width}"
            );
        }
    }
    for width in [
        410, 479, 480, 500, 549, 550, 551, 575, 614, 615, 619, 620, 640,
    ] {
        let horizontal = horizontal_tabs(width, 640);
        for (i, p) in Page::TABS.iter().copied().enumerate() {
            let slot = scene::tab_rect_projected(width, i, horizontal);
            let name = nav_caption(p, width);
            let (left, right, points, weight) = if horizontal {
                let block = tab_block(name).min(slot.r - slot.l - 4);
                ((slot.l + slot.r - block) / 2 + 22, slot.r - 2, 13, 600)
            } else {
                (slot.l + 1, slot.r - 1, tab_vertical_size(width), 500)
            };
            assert!(
                text_fits_in(d, name, points, weight, left, right),
                "projected nav label {name} does not fit {width} DIP at {} effective DPI",
                d.dpi()
            );
        }
    }
    d.page.set(prior_page);
    assert_intermediate_geometry(d);
    println!(
        "NX_TYPOGRAPHY_KEY_FIT compact=PASS timer=PASS tabs=PASS home=PASS scaled_dpi={}",
        d.dpi()
    );
}
#[cfg(all(test, feature = "gsmtc-media"))]
fn assert_intermediate_geometry(d: &Data) {
    use super::liquid::FrameGeometry;
    let old_page = d.page.replace(Page::Home);
    let old_height = d.content_height.replace(Page::Home.size().1);
    let old_fixture = d.reference_privacy.replace(3);
    let mut checked_route_bands = std::collections::BTreeSet::new();
    let mut route_layouts = [false; 2];
    for width in [340, 408, 550, 620, 640, 850] {
        let envelope = width.max(scene::COMPACT_ENVELOPE_W);
        let row = scene::compact_layout_sized(envelope, 145, 190);
        let left = (envelope - width) / 2;
        let frame = |p| {
            FrameGeometry::new(
                row,
                1,
                scene::rect(left, 0, left + width, Page::Home.size().1),
                p,
                true,
            )
        };
        assert!(home_preview(d, frame(0.35)));
        assert!(!home_preview(d, frame(1.)));
        let mid = home_projection(d, frame(0.5)).expect("mid Home projection");
        assert!(mid.metrics.is_some() || mid.summary.is_some());
        if width >= 620 {
            let late = home_projection(d, frame(0.75)).expect("late Home projection");
            assert!(
                late.metrics.is_some() && late.media.is_some() && late.routes.is_some(),
                "Home middle composition missing"
            );
            assert!(late.nav.is_some(), "Home late passive nav missing");
            let near = home_projection(d, frame(0.9)).expect("near Home projection");
            assert!(
                near.nav.is_some() && near.footer.is_some(),
                "Home near-rest composition missing"
            );
            // The selected complete rail may remain in two rows if six
            // genuinely do not fit. Its typography is checked below on all
            // admitted actual pixel bands, including the near-rest frame.
        }
        for source in 0..3 {
            for step in 0..=200 {
                let g = FrameGeometry::new(
                    row,
                    source,
                    scene::rect(left, 0, left + width, Page::Home.size().1),
                    step as f32 / 200.,
                    true,
                );
                if let Some(plan) = home_projection(d, g) {
                    let mut groups = vec![plan.title];
                    groups.extend(plan.nav);
                    groups.extend(plan.weather);
                    groups.extend(plan.summary);
                    if let Some(pair) = plan.metrics {
                        groups.extend(pair);
                    }
                    groups.extend(plan.media);
                    if let Some(ProjectedRoutes {
                        heading,
                        row,
                        next,
                        cols,
                        points,
                    }) = plan.routes
                    {
                        groups.extend([heading, row]);
                        groups.extend(next);
                        assert!(matches!(cols, 3 | 6) && (10..=12).contains(&points));
                        route_layouts[usize::from(cols == 6)] = true;
                        for (index, r) in std::iter::once(row).chain(next).enumerate() {
                            for (i, (_, name, _)) in scene::SettingsLink::ROW
                                .iter()
                                .skip(index * cols)
                                .take(cols)
                                .enumerate()
                            {
                                let text = projected_route_label(d, r, cols, i);
                                let (w, h) = (text.r - text.l, text.b - text.t);
                                assert!(
                                    text.l >= r.l
                                        && text.r <= r.r
                                        && text.t >= r.t
                                        && text.b <= r.b
                                );
                                if checked_route_bands.insert((*name, d.dip(points), w, h)) {
                                    assert!(
                                        text_fits_px(name, d.dip(points), 500, w, Some(h)),
                                        "projected route label {name}, {cols} columns, {points} DIP, {w}x{h} px, dpi={}",
                                        d.dpi()
                                    );
                                }
                            }
                        }
                    }
                    groups.extend(plan.footer);
                    groups.extend(plan.actions);
                    let gate = shell_gate(d, g);
                    let marker = moving_privacy_marker(d, g).map(|(r, _)| r);
                    for (i, &r) in groups.iter().enumerate() {
                        assert!(gate.opacity(r) > 0);
                        assert!(r.t >= d.dip(43), "Home crosses top shared header");
                        assert!(marker.is_none_or(|p| !rects_near(r, p, d.dip(4))));
                        assert!(
                            groups[..i].iter().all(|prior| !rects_near(r, *prior, 0)),
                            "Home groups overlap"
                        );
                    }
                }
            }
        }
        d.page.set(Page::Timer);
        d.content_height.set(Page::Timer.size().1);
        let target = scene::rect(left, 0, left + width, 132);
        let mut visible = 0;
        let mut prev = None;
        for (from, to) in [
            (0i32, 200i32),
            (200, 30),
            (30, 70),
            (70, 0),
            (0, 86),
            (86, 20),
            (20, 136),
            (136, 10),
            (10, 180),
            (180, 0),
        ] {
            for n in 0..=(to - from).abs() {
                let step = if to >= from { from + n } else { from - n };
                let mut g = FrameGeometry::new(row, 2, target, step as f32 / 200., true);
                if let Some(old) = prev {
                    g.carry(old, to >= from);
                }
                prev = Some(g);
                if let Some(clock) = timer_traveller(d, g)
                    && let Some(r) = travelling_timer_caption(d, g, clock)
                {
                    visible += 1;
                    assert!(!timer_rest_visible(d, g));
                    assert!(!rects_near(r, clock, d.dip(4)));
                    assert!(moving_privacy_marker(d, g).is_none_or(|(p, _)| !rects_near(
                        r,
                        p,
                        d.dip(8)
                    )));
                    let gate = super::morph_text::Gate {
                        shape: d.shape(g.panel, g.progress),
                        offset: 0,
                        ramp: d.dip(12),
                    };
                    assert!(gate.opacity(r) > 0);
                }
            }
        }
        assert!(visible > 0, "timer intermediate caption width {width}");
        d.page.set(Page::Home);
        d.content_height.set(Page::Home.size().1);
    }
    // A PC reference page with no snapshot must not inherit Home's known
    // synthetic percentages. An actual PC fixture uses those exact values.
    let old_pc = d.pc_view.replace(super::pc::View::Unavailable);
    let acquisitions = super::pc::acquisition_count();
    assert!(d.reference_scene());
    d.page.set(Page::Pc);
    assert_eq!(pc_anchor_summary(d), "Нет свежих данных");
    let numbers = crate::island_model::PcNumbers {
        cpu: Some(640),
        memory: Some(nexora_telemetry::Memory {
            physical_total_bytes: 32 * 1_073_741_824,
            physical_available_bytes: 18 * 1_073_741_824,
        }),
        logical: Some(24),
        uptime_ms: Some(9000),
    };
    let values = pc_meters(d, numbers);
    assert_eq!(values.cpu, Some(640));
    assert_eq!(
        values.memory,
        Some((14 * 1_073_741_824, 32 * 1_073_741_824))
    );
    *d.pc_view.borrow_mut() = super::pc::View::Ready(super::pc::Reading::fixture(
        numbers,
        super::PowerView {
            source: "Тестовый источник",
            battery: "Нет данных",
            percent: None,
            summary: "Синтетическая проверка".into(),
        },
    ));
    assert_eq!(pc_anchor_summary(d), "CPU 6,4%  ·  RAM 43%");
    assert_eq!(super::pc::acquisition_count(), acquisitions);
    *d.pc_view.borrow_mut() = old_pc;
    // Public pages use their actual body at *all* phases, not the old
    // summary at .90 and the destination only at .99. Private exceptions
    // stay on their original late, data-minimising path.
    for page in [
        Page::Pc,
        Page::Tools,
        Page::Widgets,
        Page::Aurora,
        Page::Volume,
        Page::Power,
        Page::Clipboard,
        Page::PrivacyFixture,
    ] {
        d.page.set(page);
        let h = page.size().1;
        d.content_height.set(h);
        let row = scene::compact_layout_sized(640, 145, 190);
        let target = scene::rect(0, 0, 640, h);
        let frame = |p| FrameGeometry::new(row, 1, target, p, true);
        if matches!(page, Page::Clipboard | Page::PrivacyFixture) {
            assert!(page_preview(d, frame(0.1)));
            assert!(route_flow(page, frame(0.85)).is_none());
        } else {
            for p in [0.1, 0.25, 0.5, 0.75, 0.9, 0.98, 1.] {
                let g = frame(p);
                assert!(!page_preview(d, g));
                let flow = route_flow(page, g).unwrap();
                assert_eq!(flow.width, g.panel.r - g.panel.l);
                // Both full directions enter native rendering at these same
                // positions; the final frame equals the settled coordinate system.
                if p == 1. {
                    assert_eq!((flow.x0, flow.width, flow.lift), (0, 640, 0));
                }
                if p >= 0.75 {
                    let gate = shell_gate(d, g);
                    let bx = |x: i32| d.dip(flow.x0) + d.dip(x);
                    let by = |y: i32| d.dip(d.fit_y(y)) - d.dip(flow.lift);
                    let (l, t, r, b) = match page {
                        Page::Pc => (30, 132, flow.width / 2 - 14, 185),
                        Page::Tools => (30, 126, flow.width - 35, 183),
                        Page::Widgets => (22, 215, flow.width / 3 - 14, 257),
                        Page::Aurora => (flow.width / 2 - 36, 137, flow.width - 32, 178),
                        Page::Volume | Page::Power => (56, 62, flow.width - 126, 98),
                        _ => unreachable!(),
                    };
                    assert!(
                        gate.opacity(scene::rect(bx(l), by(t), bx(r), by(b))) > 0,
                        "first real native group does not fit: {page:?} {p}"
                    );
                }
            }
        }
        assert!(!page_preview(d, frame(1.)));
    }
    d.page.set(Page::Music);
    d.content_height.set(Page::Music.size().1);
    use crate::island_media_center::MediaLayout;
    let previous = d.media_layout.get();
    assert!(d.media_client.borrow().is_none());
    let old_enabled = d.media_enabled.replace(true);
    for layout in [
        MediaLayout::CoverOnly,
        MediaLayout::Split,
        MediaLayout::LyricsOnly,
    ] {
        d.media_layout.set(layout);
        for width in [340, 620, 640, 850] {
            let target = scene::rect(0, 0, width, Page::Music.size().1);
            let row = scene::compact_layout_sized(width.max(scene::COMPACT_ENVELOPE_W), 145, 190);
            let mut seen = 0;
            let mut lyric_previews = 0;
            let mut supplementary = 0;
            let mut landed_state = 0;
            if layout == MediaLayout::Split && width >= 620 {
                let mid = FrameGeometry::new(row, 0, target, 0.5, true);
                assert!(
                    !music_info_ready(d, mid) && music_anchor(d, mid).is_some(),
                    "Split must retain mid-flight title/cover pair"
                );
            }
            let box_ = scene::media_player(width, layout);
            let plate = scene::rect(
                d.dip(box_.l),
                d.dip(d.fit_y(box_.t)),
                d.dip(box_.r),
                d.dip(d.fit_y(box_.b)),
            );
            for source in 0..3 {
                for p in [0., 0.522, 0.627, 0.75] {
                    let g = FrameGeometry::new(row, source, target, p, true);
                    assert!(
                        !music_player_plate_ready(d, g, plate),
                        "partially exposed player plate {layout:?} {width} DIP p={p}"
                    );
                }
                assert!(music_player_plate_ready(
                    d,
                    FrameGeometry::new(row, source, target, 1., true),
                    plate
                ));
                assert!(music_player_plate_ready(
                    d,
                    FrameGeometry::new(row, source, target, 1., false),
                    plate
                ));
            }
            for (from, to) in [
                (0i32, 200i32),
                (200, 0),
                (0, 50),
                (50, 16),
                (16, 150),
                (150, 0),
            ] {
                for n in 0..=(to - from).abs() {
                    let step = if to >= from { from + n } else { from - n };
                    let g = FrameGeometry::new(row, 0, target, step as f32 / 200., true);
                    let sheet = lyrics_panel_ready(d, g);
                    let anchor = music_anchor(d, g);
                    let gate = shell_gate(d, g);
                    let preview = music_lyric_preview(d, g);
                    if let Some(r) = preview {
                        lyric_previews += 1;
                        assert!(!sheet && gate.opacity(r) > 0);
                        assert!(travelling_cover(d, g).is_none_or(|p| !rects_near(r, p, d.dip(6))));
                        assert!(anchor.is_none_or(|(title, detail)| !rects_near(
                            r,
                            title,
                            d.dip(4)
                        )
                            && detail.is_none_or(|b| !rects_near(r, b, d.dip(4)))));
                    }
                    let nav = music_passive_nav(d, g, anchor);
                    if let Some(r) = nav {
                        assert!(gate.opacity(r) >= 160);
                        assert!(travelling_cover(d, g).is_none_or(|a| !rects_near(r, a, d.dip(5))));
                    }
                    let meta = anchor.and_then(|a| music_anchor_meta(d, g, a));
                    if let Some(r) = meta {
                        supplementary += 1;
                        assert!(gate.opacity(r) >= 160 && !music_info_ready(d, g));
                        assert!(preview.is_none_or(|p| !rects_near(r, p, d.dip(5))));
                    }
                    if let Some(r) = music_mode_preview(d, g, anchor) {
                        assert!(gate.opacity(r) >= 160);
                        assert!(preview.is_none_or(|p| !rects_near(r, p, d.dip(5))));
                        assert!(nav.is_none_or(|p| !rects_near(r, p, d.dip(4))));
                        assert!(meta.is_none_or(|p| !rects_near(r, p, d.dip(4))));
                        if music_info_ready(d, g)
                            && !music_footer_ready(d, g)
                            && r.r - r.l >= d.dip(270)
                        {
                            landed_state += 1;
                            // State is static provider metadata (not title/artist).
                            // Confirm the complete longest supported caption fits.
                            assert!(text_fits_px(
                                "Вместе · Нет активной медиасессии",
                                d.dip(13),
                                600,
                                r.r - r.l,
                                Some(r.b - r.t)
                            ));
                            assert!(!rects_near(
                                r,
                                translated(music_info_bounds(d, g), page_gate(d, g).offset),
                                d.dip(4)
                            ));
                        }
                    }
                    if sheet && layout == MediaLayout::LyricsOnly {
                        assert!(anchor.is_none());
                    }
                    if let Some((r, detail)) = anchor {
                        seen += 1;
                        let gate = super::morph_text::Gate {
                            shape: d.shape(g.panel, g.progress),
                            offset: 0,
                            ramp: d.dip(12),
                        };
                        assert!(gate.opacity(r) > 0);
                        assert!(!music_info_ready(d, g));
                        if let Some(art) = travelling_cover(d, g) {
                            assert!(!rects_near(r, art, d.dip(6)));
                        }
                        if let Some(b) = detail {
                            assert!(gate.opacity(b) > 0 && !rects_near(r, b, 0));
                        }
                        if sheet {
                            let bounds = translated(
                                lyrics_panel_bounds(d, g).unwrap(),
                                page_gate(d, g).offset,
                            );
                            assert!(!rects_near(r, bounds, d.dip(4)));
                            assert!(detail.is_none_or(|b| !rects_near(b, bounds, d.dip(4))));
                        }
                    }
                }
            }
            assert!(seen > 0, "music anchor absent for {layout:?} {width} DIP");
            if scene::media_lyrics(width, layout).is_some() {
                assert!(
                    lyric_previews > 0,
                    "adaptive lyric preview absent for {layout:?} {width} DIP"
                );
            }
            if width == 640 && layout == MediaLayout::CoverOnly {
                assert!(supplementary > 0, "no fitted travelling album/source group");
            }
            if width == 640 && layout == MediaLayout::Split {
                assert!(
                    landed_state > 0,
                    "no fitted playback state between title and footer"
                );
            }
        }
    }
    d.media_enabled.set(old_enabled);
    d.media_layout.set(previous);
    d.reference_privacy.set(old_fixture);
    d.page.set(old_page);
    d.content_height.set(old_height);
    assert!(
        route_layouts.into_iter().all(|seen| seen),
        "both measured route layouts must be exercised"
    );
    println!(
        "NX315_PROJECTED_ROUTE_FIT bands={} dpi={} physical_pixel_measurement=PASS",
        checked_route_bands.len(),
        d.dpi()
    );
    println!("NX313_INTERMEDIATE_ANCHORS=PASS;synthetic_geometry;no_provider_read");
}
#[cfg(all(test, feature = "gsmtc-media"))]
pub(super) fn assert_widget_text_fit(d: &Data, w: i32) {
    let small = scene::narrow(w);
    if !small {
        for (r, (_, title, detail)) in scene::widget_cards(w)
            .into_iter()
            .zip(scene::widget_list("03:12", "27.12"))
        {
            let row = scene::widget_list_row(d.fit_y(r.t), d.fit_y(r.b));
            assert!(
                row.icon_size >= 8
                    && row.title_top >= d.fit_y(r.t)
                    && row.detail_bottom <= d.fit_y(r.b)
            );
            assert!(
                row.icon_top - 2 >= d.fit_y(r.t)
                    && row.icon_top + row.icon_size + 2 <= d.fit_y(r.b)
            );
            assert!(row.label_left >= row.icon_size + 10);
            if d.fit_y(r.b) - d.fit_y(r.t) >= 48 {
                assert!(row.icon_size >= 40);
            }
            assert!(
                text_fits_in_band(
                    d,
                    title,
                    row.title_size,
                    600,
                    r.l + row.label_left,
                    r.r - 4,
                    Some(row.title_bottom - row.title_top)
                ),
                "wide widget title {title}"
            );
            assert!(
                text_fits_in_band(
                    d,
                    detail,
                    row.detail_size,
                    400,
                    r.l + row.label_left,
                    r.r - 4,
                    Some(row.detail_bottom - row.title_bottom)
                ),
                "wide widget detail {detail}"
            );
        }
        return;
    }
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
        let caption = title;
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
    if w < 620 {
        text_fits_in(d, &b.text, tab_vertical_size(w), 500, r.l + 1, r.r - 1)
    } else {
        let block = tab_block(&b.text).min(r.r - r.l - 4);
        let l = (r.l + r.r - block) / 2 + 22;
        text_fits_in(d, &b.text, 13, 600, l, r.r - 2)
    }
}
#[cfg(all(test, feature = "gsmtc-media"))]
fn text_fits_in(d: &Data, text: &str, points: i32, weight: i32, l: i32, r: i32) -> bool {
    text_fits_in_band(d, text, points, weight, l, r, None)
}
#[cfg(nexora_clipboard_hosted_qa)]
pub(super) fn clipboard_title_fits(d: &Data, r: Rect) -> bool {
    text_fits_in_band(d, TOAST_TITLE, 9, 600, r.l + 34, r.r - 7, Some(15))
}
#[cfg(any(nexora_clipboard_hosted_qa, all(test, feature = "gsmtc-media")))]
fn text_fits_in_band(
    d: &Data,
    text: &str,
    points: i32,
    weight: i32,
    l: i32,
    r: i32,
    band: Option<i32>,
) -> bool {
    text_fits_px(
        text,
        d.dip(points),
        weight,
        d.dip(r) - d.dip(l),
        band.map(|v| d.dip(v)),
    )
}
#[cfg(any(nexora_clipboard_hosted_qa, all(test, feature = "gsmtc-media")))]
fn text_fits_px(
    text: &str,
    size_px: i32,
    weight: i32,
    width_px: i32,
    height_px: Option<i32>,
) -> bool {
    let dc = unsafe { CreateCompatibleDC(null_mut()) };
    if dc.is_null() {
        return false;
    }
    let font = super::typography::make_font(size_px, weight);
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
        && numeric_run(dc, text).map_or(size.x, |n| n.width) <= width_px
        && height_px.is_none_or(|height| size.y <= height);
    if !old.is_null() && old as isize != -1 {
        unsafe { SelectObject(dc, old) };
    }
    unsafe {
        DeleteObject(font);
        DeleteDC(dc)
    };
    ok
}
fn translated(r: Rect, dx: i32) -> Rect {
    scene::rect(r.l + dx, r.t, r.r + dx, r.b)
}
fn rects_near(a: Rect, b: Rect, pad: i32) -> bool {
    a.l < b.r + pad && a.r > b.l - pad && a.t < b.b + pad && a.b > b.t - pad
}
// No destination icon on a narrow timer. Retire the compact glyph in the upper
// lane rather than landing over MM:SS. Symmetric on reverse (no sticky state).
fn timer_traveller(d: &Data, g: super::liquid::FrameGeometry) -> Option<Rect> {
    if g.source != 2 || d.page.get() != Page::Timer {
        return None;
    }
    let (x, y, size) = g.timer_icon(d);
    if !scene::timer_has_icon(g.target.r - g.target.l) && y + size >= d.fit_y(62) {
        return None;
    }
    Some(scene::rect(
        d.dip(x),
        d.dip(y),
        d.dip(x) + d.dip(size),
        d.dip(y) + d.dip(size),
    ))
}
fn privacy_traveller(d: &Data, g: super::liquid::FrameGeometry) -> Option<Rect> {
    if g.source != 2 {
        return None;
    }
    #[cfg(any(feature = "gsmtc-media", test))]
    let start = super::liquid::parts(g.row)[2]?;
    #[cfg(feature = "gsmtc-media")]
    if d.page.get() == Page::Privacy && matches!(d.privacy.view(), super::privacy::View::Active(..))
    {
        let (x, y) = g.shared_icon(
            start.l + 8,
            (start.t + start.b) / 2 - 8,
            25,
            d.fit_y(178),
            16,
            d.fit_y(172),
        );
        return Some(scene::rect(
            d.dip(x),
            d.dip(y),
            d.dip(x + 16),
            d.dip(y + 16),
        ));
    }
    #[cfg(test)]
    if d.page.get() == Page::PrivacyFixture {
        let (x, y) = g.shared_icon(
            start.l + 10,
            start.t + 10,
            31,
            d.fit_y(181),
            16,
            d.fit_y(170),
        );
        let m = 4 + (2. * g.progress).round() as i32;
        return Some(scene::rect(
            d.dip(x - m),
            d.dip(y - m),
            d.dip(x + 16 + m),
            d.dip(y + 16 + m),
        ));
    }
    #[cfg(not(any(feature = "gsmtc-media", test)))]
    let _ = d;
    None
}
fn timer_rest_visible(d: &Data, g: super::liquid::FrameGeometry) -> bool {
    let w = g.target.r - g.target.l;
    let bounds = scene::rect(
        d.dip(scene::timer_text_left(w)),
        d.dip(67),
        d.dip(scene::timer_cut(w) - 3),
        d.dip(d.fit_y(117)),
    );
    let shape = d.shape(g.panel, g.progress);
    let offset = (shape.area.r - (d.dip(g.target.r) - d.dip(g.target.l))).max(0);
    let gate = super::morph_text::Gate {
        shape,
        offset,
        ramp: d.dip(12),
    };
    gate.opacity(bounds) > 0
        && timer_traveller(d, g)
            .is_none_or(|art| !rects_near(translated(bounds, offset), art, d.dip(4)))
}
fn moving_privacy_marker(d: &Data, g: super::liquid::FrameGeometry) -> Option<(Rect, u32)> {
    if g.sibling_visible(2) {
        return None;
    }
    let c = header_privacy_color(d)?;
    let r = g.panel;
    let room = ((r.r - r.l - 220) as f32 / 100.).clamp(0., 1.);
    let x = r.r - 18 - (32. * room).round() as i32;
    let y = 8 + (12. * room).round() as i32;
    Some((
        scene::rect(d.dip(x - 4), d.dip(y - 4), d.dip(x + 4), d.dip(y + 4)),
        c,
    ))
}
// If the final timer row does not have room yet, keep the current full numeric
// value with the moving icon. Fit physical pixels against the actual rim and
// reserve privacy and chevron rectangles; never compete with the landed row.
fn travelling_timer_caption(
    d: &Data,
    g: super::liquid::FrameGeometry,
    clock: Rect,
) -> Option<Rect> {
    if timer_rest_visible(d, g) {
        return None;
    }
    let dp = |x| d.dip(x);
    let mid = (clock.t + clock.b) / 2;
    let shape = d.shape(g.panel, g.progress);
    let gate = super::morph_text::Gate {
        shape,
        offset: 0,
        ramp: dp(12),
    };
    let privacy = moving_privacy_marker(d, g).map(|(r, _)| r);
    let chevron = scene::rect(dp(g.panel.r - 29), dp(14), dp(g.panel.r - 13), dp(27));
    let band = dp(60);
    [
        scene::rect(
            clock.r + dp(6),
            mid - dp(10),
            clock.r + dp(6) + band,
            mid + dp(10),
        ),
        scene::rect(
            clock.l - dp(6) - band,
            mid - dp(10),
            clock.l - dp(6),
            mid + dp(10),
        ),
    ]
    .into_iter()
    .find(|&r| {
        gate.opacity(r) > 0
            && privacy.is_none_or(|p| !rects_near(r, p, dp(8)))
            && (g.progress <= 0.72 || !rects_near(r, chevron, dp(6)))
    })
}
// Progressive read-only groups use the SAME rounded shell as paint/hit-testing.
// No additional Target is created and the settled-only control gate stays intact.
fn shell_gate(d: &Data, g: super::liquid::FrameGeometry) -> super::morph_text::Gate {
    super::morph_text::Gate {
        shape: d.shape(g.panel, g.progress),
        offset: 0,
        ramp: d.dip(12),
    }
}
// Passive navigation borrows the real layout and selected material; these are
// only pixels. The settled input/keyboard table is never used for dispatch here.
fn passive_nav_bounds(d: &Data, g: super::liquid::FrameGeometry) -> Option<Rect> {
    let gate = shell_gate(d, g);
    let a = gate.shape.area;
    let dp = |v| d.dip(v);
    let r = scene::rect(a.l + dp(16), dp(65), a.r - dp(16), dp(99));
    (d.logical(a.r - a.l) >= 410 && gate.opacity(r) >= 160).then_some(r)
}
// Use one policy for the whole rail. Horizontal full labels need the real
// wide grid; an intermediate aperture uses the stacked, equal-width family
// instead of forcing six icon/text pairs into half a settled row.
fn horizontal_tabs(width: i32, target: i32) -> bool {
    width >= 620 || (target >= 620 && width >= 550)
}
fn nav_caption(p: Page, width: i32) -> &'static str {
    if width < 615 {
        match p {
            Page::Tools => "Инстр.",
            Page::Home if width >= 550 => "Дом",
            _ => p.nav().0,
        }
    } else {
        p.nav().0
    }
}
fn paint_passive_nav(dc: Raw, d: &Data, g: super::liquid::FrameGeometry, style: PassiveStyle) {
    let gate = shell_gate(d, g);
    let a = gate.shape.area;
    let dp = |v| (v * style.dpi + 48) / 96;
    let width = d.logical(a.r - a.l);
    let wide = horizontal_tabs(width, g.target.r - g.target.l);
    let Some(band) = passive_nav_bounds(d, g) else {
        return;
    };
    let opacity = gate.opacity(band);
    for (index, p) in Page::TABS.iter().copied().enumerate() {
        let slot = scene::tab_rect_projected(width, index, wide);
        let (name, glyph) = (nav_caption(p, width), p.nav().1);
        let r = scene::rect(a.l + dp(slot.l), band.t, a.l + dp(slot.r), band.b);
        if gate.opacity(r) == 0 {
            continue;
        }
        let selected = p == d.page.get();
        if selected {
            style.plate(dc, r, true, true);
        }
        let color = anchor_color(dc, r, if selected { style.ink } else { style.low }, opacity);
        if wide {
            let block = tab_block(name).min(slot.r - slot.l - 4);
            let x = (slot.l + slot.r - block) / 2;
            stroke_icon(dc, glyph, a.l + dp(x), r.t + dp(9), dp(16), color);
            label(
                dc,
                name,
                scene::rect(a.l + dp(x + 22), r.t, r.r - dp(2), r.b),
                dp(13),
                if selected { 600 } else { 500 },
                color,
            );
        } else {
            stroke_icon(
                dc,
                glyph,
                (r.l + r.r - dp(14)) / 2,
                r.t + dp(3),
                dp(14),
                color,
            );
            label_center(
                dc,
                name,
                scene::rect(r.l + dp(1), r.t + dp(17), r.r - dp(1), r.b),
                dp(tab_vertical_size(width)),
                500,
                color,
            );
        }
    }
}
// Only the six public, static route names are measured. Keep one bounded
// entry per paint thread, invalidated by DPI or the Inter/system font choice.
// No new provider calls, retained text, or GDI handles on the motion path.
#[derive(Clone, Copy)]
struct RouteTextMetrics {
    dpi: u32,
    inter: bool,
    sizes: [(i32, i32); 3],
}
thread_local! {
    static ROUTE_TEXT_METRICS:std::cell::Cell<Option<RouteTextMetrics>>=const{std::cell::Cell::new(None)};
}
fn measure_route_text(d: &Data) -> RouteTextMetrics {
    let dpi = d.dpi();
    let inter = super::typography::using_inter();
    ROUTE_TEXT_METRICS.with(|cache| {
        if let Some(m) = cache.get().filter(|m| m.dpi == dpi && m.inter == inter) {
            return m;
        }
        // Failure means no complete projected route group, not clipped text.
        let mut sizes = [(i32::MAX, i32::MAX); 3];
        let dc = unsafe { CreateCompatibleDC(null_mut()) };
        if !dc.is_null() {
            for (i, slot) in sizes.iter_mut().enumerate() {
                let font = super::typography::make_font(d.dip(i as i32 + 10), 500);
                if font.is_null() {
                    continue;
                }
                let old = unsafe { SelectObject(dc, font) };
                if !old.is_null() && old as isize != -1 {
                    let mut max = (0, 0);
                    for (_, name, _) in scene::SettingsLink::ROW {
                        let words = wide(name);
                        let mut extent = Extent { x: 0, y: 0 };
                        let mut rect = Rect::default();
                        let valid = unsafe {
                            GetTextExtentPoint32W(
                                dc,
                                words.as_ptr(),
                                (words.len() - 1) as i32,
                                &mut extent,
                            )
                        } != 0
                            && unsafe {
                                DrawTextW(dc, words.as_ptr(), -1, &mut rect, 0x400 | 0x20 | 0x800)
                            } != 0;
                        if !valid {
                            max = (i32::MAX, i32::MAX);
                            break;
                        }
                        max.0 = max.0.max(extent.x).max(rect.r - rect.l);
                        max.1 = max.1.max(extent.y).max(rect.b - rect.t);
                    }
                    *slot = max;
                    unsafe {
                        SelectObject(dc, old);
                    }
                }
                unsafe {
                    DeleteObject(font);
                }
            }
            unsafe {
                DeleteDC(dc);
            }
        }
        let m = RouteTextMetrics { dpi, inter, sizes };
        if sizes.iter().all(|&(w, h)| w != i32::MAX && h != i32::MAX) {
            cache.set(Some(m));
        }
        m
    })
}
fn projected_route_cell(d: &Data, r: Rect, cols: usize) -> i32 {
    (r.r - r.l - d.dip(6) * (cols as i32 - 1)) / cols as i32
}
fn projected_route_band(d: &Data, r: Rect) -> i32 {
    (r.b - r.t - d.dip(20)).max(d.dip(16))
}
fn projected_route_label(d: &Data, r: Rect, cols: usize, index: usize) -> Rect {
    let cell = projected_route_cell(d, r, cols);
    let x = r.l + index as i32 * (cell + d.dip(6));
    scene::rect(
        x + d.dip(2),
        r.t + projected_route_band(d, r),
        x + cell - d.dip(2),
        r.b,
    )
}
fn projected_route_size(d: &Data, r: Rect, cols: usize, metrics: RouteTextMetrics) -> Option<i32> {
    let cell = projected_route_cell(d, r, cols);
    let preferred = if cell >= d.dip(91) {
        12
    } else if cell >= d.dip(84) {
        11
    } else {
        10
    };
    let label = projected_route_label(d, r, cols, 0);
    (10..=preferred).rev().find(|&size| {
        let (w, h) = metrics.sizes[(size - 10) as usize];
        // Extra pixel clearance above the existing two-DIP side padding.
        w <= label.r - label.l - 2 && h <= label.b - label.t
    })
}
#[derive(Clone, Copy)]
struct ProjectedRoutes {
    heading: Rect,
    row: Rect,
    next: Option<Rect>,
    cols: usize,
    points: i32,
}
#[derive(Clone, Copy)]
struct HomeProjection {
    title: Rect,
    nav: Option<Rect>,
    weather: Option<Rect>,
    summary: Option<Rect>,
    metrics: Option<[Rect; 2]>,
    media: Option<Rect>,
    routes: Option<ProjectedRoutes>,
    footer: Option<Rect>,
    actions: Option<Rect>,
}
fn home_projection(d: &Data, g: super::liquid::FrameGeometry) -> Option<HomeProjection> {
    if !home_preview(d, g) {
        return None;
    }
    let gate = shell_gate(d, g);
    let a = gate.shape.area;
    let dpi = d.dpi() as i32;
    let dp = |v| (v * dpi + 48) / 96;
    let logical = |v| (v * 96 + dpi / 2) / dpi;
    let h = logical(a.b - a.t);
    let width = logical(a.r - a.l);
    let left = a.l + dp(24);
    let right = a.r - dp(24);
    // Anchor to the advancing left inset from the FIRST legible frame.
    // The title descends as the actual shell makes room for the nav.
    let top = 44 + ((h - 140).max(0) * 61 / 144).min(61);
    let mut title = scene::rect(left, a.t + dp(top), right, a.t + dp(top + 34));
    if gate.opacity(title) == 0 {
        title = scene::rect(left, a.t + dp(43), right, a.t + dp(65));
    }
    if gate.opacity(title) == 0 || right - left < dp(126) {
        return None;
    }
    let nav = passive_nav_bounds(d, g).filter(|r| r.b + dp(5) <= title.t);
    let weather = if nav.is_some() && width >= 510 {
        let r = scene::rect(a.l + dp(width * 62 / 100), title.t, right, title.b);
        if gate.opacity(r) > 0 && r.l - title.l >= dp(190) {
            title.r = r.l - dp(8);
            Some(r)
        } else {
            None
        }
    } else {
        None
    };
    let wide_target = !scene::narrow(g.target.r - g.target.l);
    let divider = a.l + dp(16 + (width - 32) * 58 / 100);
    let right_metric = a.r - dp(32);
    let metric_top = title.b + dp(17);
    let row_h = dp(47 + ((h - 230).clamp(0, 145) * 15 / 145));
    let vertical = [
        scene::rect(
            divider + dp(16),
            metric_top,
            right_metric,
            metric_top + row_h,
        ),
        scene::rect(
            divider + dp(16),
            metric_top + row_h + dp(6),
            right_metric,
            metric_top + 2 * row_h + dp(6),
        ),
    ];
    let horizontal = [
        scene::rect(
            left,
            metric_top,
            (left + right) / 2 - dp(4),
            metric_top + row_h,
        ),
        scene::rect(
            (left + right) / 2 + dp(4),
            metric_top,
            right,
            metric_top + row_h,
        ),
    ];
    let fits = |pair: [Rect; 2]| {
        pair.into_iter().all(|r| gate.opacity(r) > 0) && !rects_near(pair[0], pair[1], 0)
    };
    // Move RAM down first, then move CPU to the right. Both groups are valid
    // in their intermediate geometry; if a small shell cannot fit, retain the
    // earlier pair. No animated state, so the same path reverses cleanly.
    let u = if wide_target {
        ((h - 205) as f32 / 95.)
            .clamp(0., 1.)
            .min(((width - 315) as f32 / 80.).clamp(0., 1.))
    } else {
        0.
    };
    let ease = |x: f32| {
        let x = x.clamp(0., 1.);
        x * x * (3. - 2. * x)
    };
    let mix = |a: i32, b: i32, t: f32| a + ((b - a) as f32 * t).round() as i32;
    let rect_mix = |a: Rect, b: Rect, t: f32| {
        scene::rect(
            mix(a.l, b.l, t),
            mix(a.t, b.t, t),
            mix(a.r, b.r, t),
            mix(a.b, b.b, t),
        )
    };
    // The projected rows land on the SAME y coordinates as Home's final
    // metrics, including its compressed work-area fit. Initially the stacked
    // conservative areas leave room for the rest of each label.
    let room = if wide_target {
        ease(((h - 300) as f32 / 85.).min((width - 380) as f32 / 115.))
    } else {
        0.
    };
    let landed = |y| {
        scene::rect(
            divider + dp(16),
            a.t + dp(d.fit_y(y)),
            right_metric,
            a.t + dp(d.fit_y(y + 47)),
        )
    };
    let projected = [
        rect_mix(
            rect_mix(horizontal[0], vertical[0], ease(u * 2. - 1.)),
            landed(163),
            room,
        ),
        rect_mix(
            rect_mix(horizontal[1], vertical[1], ease(u * 2.)),
            landed(230),
            room,
        ),
    ];
    let [cpu, ram] = if fits(projected) {
        projected
    } else {
        horizontal
    };
    let metrics = (width >= 255 && fits([cpu, ram])).then_some([cpu, ram]);
    let summary = if metrics.is_none() {
        let r = scene::rect(left, title.b + dp(4), right, title.b + dp(28));
        (gate.opacity(r) > 0).then_some(r)
    } else {
        None
    };
    let media = metrics.and_then(|pair| {
        let r = scene::rect(
            a.l + dp(32),
            mix(metric_top, a.t + dp(d.fit_y(157)), room),
            divider - dp(16),
            mix(ram.b, (a.t + dp(d.fit_y(296))).max(ram.b), room),
        );
        (wide_target
            && r.r - r.l >= dp(140)
            && r.b - r.t >= dp(79)
            && gate.opacity(r) > 0
            && pair.into_iter().all(|v| !rects_near(v, r, dp(5))))
        .then_some(r)
    });
    let content_bottom = metrics
        .map_or(summary.map_or(title.b, |r| r.b), |[cpu, ram]| {
            cpu.b.max(ram.b)
        })
        .max(media.map_or(0, |r| r.b));
    // Admit all full route labels at the actual selected font and physical
    // pixel widths. The six-column row must not depend on an estimated DIP
    // width for Cyrillic glyphs; use two rows until it genuinely fits.
    let route_left = a.l + dp(16);
    let route_right = a.r - dp(16);
    let desired = dp(d.fit_y(if wide_target { 318 } else { 280 }));
    let start = (content_bottom + dp(14)).max(a.t + desired.min(a.b - a.t - dp(86)));
    let heading = scene::rect(route_left, start, route_right, start + dp(18));
    let row_h = dp(38 + ((h - 345).clamp(0, 78) * 24 / 78));
    let row = scene::rect(
        route_left,
        heading.b + dp(4),
        route_right,
        heading.b + dp(4) + row_h,
    );
    let routes = if route_right - route_left >= dp(255)
        && gate.opacity(heading) > 0
        && gate.opacity(row) > 0
    {
        let measured = measure_route_text(d);
        let six = if width >= 520 {
            projected_route_size(d, row, 6, measured)
        } else {
            None
        };
        let choice = if let Some(points) = six {
            Some((6, points))
        } else {
            projected_route_size(d, row, 3, measured).map(|points| (3, points))
        };
        let next = scene::rect(
            route_left,
            row.b + dp(4),
            route_right,
            row.b + dp(4) + row_h,
        );
        choice.map(|(cols, points)| ProjectedRoutes {
            heading,
            row,
            next: (cols == 3 && gate.opacity(next) > 0).then_some(next),
            cols,
            points,
        })
    } else {
        None
    };
    let footer = routes.and_then(
        |ProjectedRoutes {
             row, next, cols, ..
         }| {
            if cols == 3 && next.is_none() {
                return None;
            }
            let y = (next.unwrap_or(row).b + dp(10))
                .max(a.t + dp(d.fit_y(if wide_target { 420 } else { 394 })));
            let r = scene::rect(left, y, right, (y + dp(68)).min(a.b - dp(12)));
            (r.b - r.t >= dp(41) && gate.opacity(r) > 0).then_some(r)
        },
    );
    let actions = footer.and_then(|f| {
        let y = (f.b + dp(7)).max(a.t + dp(d.fit_y(500)));
        let end = a.t + dp(d.fit_y(538));
        let r = scene::rect(route_left, y, route_right, end.min(a.b - dp(12)));
        (right - left >= dp(340) && r.b - r.t >= dp(20) && gate.opacity(r) > 0).then_some(r)
    });
    Some(HomeProjection {
        title,
        nav,
        weather,
        summary,
        metrics,
        media,
        routes,
        footer,
        actions,
    })
}
fn moving_home(dc: Raw, d: &Data, g: super::liquid::FrameGeometry) {
    let Some(layout) = home_projection(d, g) else {
        return;
    };
    let hc = high_contrast();
    let style = PassiveStyle::new(d.look.get(), d.dpi() as i32, hc);
    let (ink, secondary) = (style.ink, style.low);
    let dpi = style.dpi;
    let dp = |v| (v * dpi + 48) / 96;
    let logical = |v| (v * 96 + dpi / 2) / dpi;
    let gate = shell_gate(d, g);
    let tint = |r, c| anchor_color(dc, r, c, gate.opacity(r));
    // One immutable gate calculation per group. Keep each actual background
    // sample in its original draw order (the DIB can change between labels).
    let group_tint = |r| {
        let opacity = gate.opacity(r);
        move |c| anchor_color(dc, r, c, opacity)
    };
    let greeting = match d.clock()[4] {
        5..=11 => "Доброе утро",
        12..=17 => "Добрый день",
        18..=22 => "Добрый вечер",
        _ => "Доброй ночи",
    };
    let title = layout.title;
    let spacious = title.r - title.l >= dp(185);
    let size = if spacious {
        (logical(gate.shape.area.r - gate.shape.area.l) / 25 + 7).clamp(18, 24)
    } else {
        15
    };
    let heading = if spacious { greeting } else { "Главная" };
    if layout.nav.is_some() {
        paint_passive_nav(dc, d, g, style);
    }
    label(dc, heading, title, dp(size), 650, tint(title, ink));
    if let Some(r) = layout.weather {
        let tint = group_tint(r);
        if let Some(weather) = d.home_weather() {
            label_right(
                dc,
                &weather.temperature(),
                scene::rect(r.l, r.t, r.r, r.t + dp(16)),
                dp(12),
                500,
                tint(ink),
            );
            label_right(
                dc,
                &format!("{} · {}", weather.city, weather.detail()),
                scene::rect(r.l, r.t + dp(16), r.r, r.b),
                dp(11),
                400,
                tint(secondary),
            );
        } else {
            label_right(
                dc,
                "Нет свежих данных о погоде",
                r,
                dp(11),
                400,
                tint(secondary),
            );
        }
    }
    let load = d.home_load();
    if let Some(r) = layout.summary {
        let summary = meter_summary(
            load.cpu.map(|v| format!("CPU {}%", (v + 5) / 10)),
            load.memory,
        );
        label_center(dc, &summary, r, dp(12), 500, tint(r, secondary));
    }
    if let Some([cpu, ram]) = layout.metrics {
        let cpu_level = load.cpu.filter(|v| *v <= 1000);
        let ram_level = load.memory.and_then(|(used, total)| {
            (total > 0 && used <= total).then(|| (used as u128 * 1000 / total as u128) as u32)
        });
        for (r, name, value, c) in [
            (cpu, "CPU", cpu_level, 0x4be08d),
            (ram, "RAM", ram_level, 0xa67bff),
        ] {
            let tint = group_tint(r);
            let share = if layout.media.is_some() {
                ((r.r - r.l - dp(135)) as f32 / dp(40).max(1) as f32).clamp(0., 1.)
            } else {
                0.
            };
            let y = |from: i32, to: i32| from + ((to - from) as f32 * share).round() as i32;
            let name_bottom = y(r.t + dp(20), r.t + (r.b - r.t) * 32 / 47);
            let caption = scene::rect(r.l, r.t, r.r, name_bottom);
            let rich_ram =
                name == "RAM" && r.r - r.l >= dp(161) && layout.media.is_some() && value.is_some();
            let value_text = if rich_ram {
                let (used, total) = load.memory.unwrap();
                let gib = |v: u64| format!("{:.1}", v as f64 / 1_073_741_824.).replace('.', ",");
                format!("{} / {} ГБ", gib(used), gib(total))
            } else {
                value.map_or_else(
                    || {
                        if share >= 1. {
                            "—"
                        } else {
                            "Нет данных"
                        }
                        .to_owned()
                    },
                    |v| format!("{}%", if name == "RAM" { v / 10 } else { (v + 5) / 10 }),
                )
            };
            label(
                dc,
                name,
                caption,
                dp(if share >= 0.5 { 13 } else { 12 }),
                500,
                tint(secondary),
            );
            label_right(
                dc,
                &value_text,
                scene::rect(
                    y(r.l, r.l + dp(49)),
                    y(r.t + dp(18), r.t),
                    r.r,
                    y(r.b - dp(9), name_bottom),
                ),
                dp(if rich_ram {
                    16
                } else if value.is_some() {
                    20
                } else {
                    12
                }),
                650,
                tint(ink),
            );
            // Read-only meter (never an apparent slider). Unavailable = no
            // value/fill, not zero percent on a coloured track.
            let rail_top = y(r.b - dp(5), r.t + (r.b - r.t) * 41 / 47);
            if value.is_some() || share >= 1. {
                let rail = scene::rect(r.l, rail_top, r.r, r.b);
                rounded(
                    dc,
                    rail,
                    dp(6),
                    tint(material_surface(d.look.get(), hc, 0x383a40, 0x37364b, 5)),
                );
            }
            if let Some(v) = value {
                let fill = scene::rect(r.l, rail_top, r.l + (r.r - r.l) * v as i32 / 1000, r.b);
                if fill.r > fill.l {
                    let color = if hc {
                        ink
                    } else if d.look.get().theme == 4 {
                        rgb(if name == "CPU" { 0x126057 } else { 0x6840a5 })
                    } else {
                        rgb(d.look.get().tint(c))
                    };
                    rounded(dc, fill, dp(6), tint(color));
                }
            }
        }
    }
    if let Some(r) = layout.media {
        let tint = group_tint(r);
        let cap = scene::rect(r.l, r.t, r.r, r.t + dp(21));
        label(dc, "Сейчас играет", cap, dp(12), 600, tint(secondary));
        if let Some([cpu, ram]) = layout.metrics {
            let x = (r.r + cpu.l) / 2;
            let rule = scene::rect(x, cpu.t - dp(3), x + dp(1), r.b.min(ram.b + dp(15)));
            if gate.opacity(rule) > 0 {
                rounded(dc, rule, dp(1), tint(blend(style.edge, style.panel, 46)));
            }
        }
        #[cfg(feature = "gsmtc-media")]
        let (glyph, title, sub) = {
            let v = d.media_view.borrow();
            let (title, sub) = if !d.media_enabled.get() {
                ("Медиа отключены".into(), "Выбери источник".into())
            } else if v.title.is_empty() {
                ("Нет трека".into(), v.state.to_owned())
            } else {
                (
                    v.title.clone(),
                    if v.artist.is_empty() {
                        v.state.to_owned()
                    } else {
                        v.artist.clone()
                    },
                )
            };
            (Icon::Music, title, sub)
        };
        #[cfg(not(feature = "gsmtc-media"))]
        let (glyph, title, sub) = (
            Icon::Sound,
            "Медиа недоступны".to_owned(),
            "В этой сборке".to_owned(),
        );
        let y = r.t + dp(d.fit_y(188) - d.fit_y(157));
        let size = dp((36
            + ((logical(gate.shape.area.b - gate.shape.area.t) - 300).clamp(0, 180) * 40 / 180))
            .min((logical(r.r - r.l) - 106).max(36)));
        let cover = scene::rect(r.l, y, r.l + size, y + size);
        paint_box(
            dc,
            dpi,
            cover,
            13,
            blend(style.card, style.ink, 4),
            blend(style.edge, style.card, 48),
            hc,
        );
        let art_ok = {
            #[cfg(feature = "gsmtc-media")]
            {
                !hc && track_art(d).is_some_and(|art| {
                    art.draw(dc, r.l + dp(1), y + dp(1), (size - 2 * dp(1)).max(1))
                })
            }
            #[cfg(not(feature = "gsmtc-media"))]
            {
                false
            }
        };
        if !art_ok {
            let glyph_size = dp(28).min(size);
            stroke_icon(
                dc,
                glyph,
                r.l + (size - glyph_size) / 2,
                y + (size - glyph_size) / 2,
                glyph_size,
                tint(secondary),
            );
        }
        let l = r.l + size + dp(16);
        let broad = size >= dp(60);
        label(
            dc,
            &title,
            scene::rect(l, y, r.r, y + dp(27)),
            dp(if broad { 17 } else { 15 }),
            650,
            tint(ink),
        );
        label(
            dc,
            &sub,
            scene::rect(l, y + dp(28), r.r, y + dp(48)),
            dp(if broad { 13 } else { 11 }),
            400,
            tint(secondary),
        );
        #[cfg(feature = "gsmtc-media")]
        {
            // The final control is a normal navigation route, even with no
            // active track. Read current metadata only; no event or hit entry.
            let real =
                scene::home_wide(logical(gate.shape.area.r - gate.shape.area.l)).media_action;
            let action = scene::rect(
                l,
                gate.shape.area.t + dp(d.fit_y(real.t)),
                r.r,
                r.b.min(gate.shape.area.t + dp(d.fit_y(real.b))),
            );
            if action.r - action.l >= dp(160)
                && action.b - action.t >= dp(20)
                && action.t >= y + dp(64)
                && gate.opacity(action) > 0
            {
                style.plate(dc, action, false, false);
                stroke_icon(
                    dc,
                    Icon::Music,
                    action.l + dp(10),
                    (action.t + action.b - dp(16)) / 2,
                    dp(16),
                    secondary,
                );
                label(
                    dc,
                    "Открыть музыку",
                    scene::rect(action.l + dp(33), action.t, action.r - dp(4), action.b),
                    dp(13),
                    500,
                    ink,
                );
            }
        }
    }
    if let Some(ProjectedRoutes {
        heading,
        row,
        next,
        cols,
        points,
    }) = layout.routes
    {
        label(
            dc,
            "Быстрые настройки",
            scene::rect(heading.l + dp(8), heading.t, heading.r, heading.b),
            dp(12),
            600,
            tint(heading, ink),
        );
        if heading.r - heading.l >= dp(320) {
            label_right(
                dc,
                "Открывают настройки",
                scene::rect(heading.l, heading.t, heading.r - dp(8), heading.b),
                dp(11),
                400,
                tint(heading, secondary),
            );
        }
        let look = d.look.get();
        let card = material_surface(look, hc, 0x1b1e2d, 0x25223a, 5);
        let panel = material_surface(look, hc, 0x11121a, 0x151025, 5);
        let strong_ink = material_surface(look, hc, 0xf3f2fa, 0xfcfbff, 8);
        for (index, r) in std::iter::once(row).chain(next).enumerate() {
            let gap = dp(6);
            let cell = projected_route_cell(d, r, cols);
            let icon_band = projected_route_band(d, r);
            let size = dp(26).min(icon_band - dp(3));
            let text_size = dp(points);
            for (i, (_, name, ic)) in scene::SettingsLink::ROW
                .iter()
                .skip(index * cols)
                .take(cols)
                .enumerate()
            {
                let x = r.l + i as i32 * (cell + gap);
                if !hc && cols == 6 && !scene::narrow(g.target.r - g.target.l) {
                    // The real wide quick-action well is 36 DIP around a
                    // 26-DIP symbol. Grow its wash with actual space, not a
                    // binary replacement on the last moving frame.
                    let max_side = dp(36);
                    let side = (icon_band - dp(3)).clamp(1, max_side).min(cell);
                    let cx = x + cell / 2;
                    let top = r.t + (icon_band - side) / 2;
                    let area = scene::rect(cx - side / 2, top, cx - side / 2 + side, top + side);
                    let gain =
                        ((side - dp(20)).max(0) * 100 / (max_side - dp(20)).max(1)).min(100) as u32;
                    if gain > 0 {
                        let top = blend(panel, blend(card, strong_ink, 6), gain);
                        if !glass::wash(dc, area, dp(11) as f32, top, panel) {
                            rounded(dc, area, dp(22), panel);
                        }
                    }
                }
                let color = tint(r, ink);
                stroke_icon(
                    dc,
                    *ic,
                    x + (cell - size) / 2,
                    r.t + (icon_band - size) / 2,
                    size,
                    color,
                );
                label_center(
                    dc,
                    name,
                    projected_route_label(d, r, cols, i),
                    text_size,
                    500,
                    tint(r, secondary),
                );
            }
        }
    }
    if let Some(r) = layout.footer {
        let tint = group_tint(r);
        use crate::island_system_status::{OutputEndpoint, link_caption};
        let status = d.home_system_view().map_or(0, |v| {
            [
                link_caption(v.links.ethernet),
                link_caption(v.links.wifi),
                v.bluetooth.caption(),
                v.capture.caption(),
            ]
            .into_iter()
            .filter(|s| *s != "Нет данных")
            .count()
                + usize::from(matches!(v.output, OutputEndpoint::Available { .. }))
        });
        let text = if status == 0 {
            "Нет свежих системных данных".to_owned()
        } else {
            format!("Доступно источников: {status} из 5")
        };
        let header = scene::rect(r.l + dp(4), r.t + dp(2), r.r, r.t + dp(20));
        rounded(
            dc,
            scene::rect(r.l, r.t, r.r, r.t + dp(1)),
            dp(1),
            tint(blend(rgb(panel_color(d)), secondary, 20)),
        );
        label(
            dc,
            "Состояние системы",
            header,
            dp(11),
            600,
            tint(secondary),
        );
        label(
            dc,
            &text,
            scene::rect(header.l, r.t + dp(22), r.r, r.t + dp(43)),
            dp(14),
            600,
            tint(ink),
        );
        if status == 0 && r.b - r.t >= dp(61) {
            label(
                dc,
                if r.r - r.l >= dp(445) {
                    "Сеть, Bluetooth и аудио пока не измерены · VPN не проверяется"
                } else {
                    "Сеть, Bluetooth, аудио · VPN не проверяется"
                },
                scene::rect(header.l, r.t + dp(44), r.r, r.b),
                dp(11),
                400,
                tint(secondary),
            );
        }
    }
    if let Some(r) = layout.actions {
        // The real action labels depend on current focus and Studio availability;
        // never invent them in a read-only projection. Share its four/five
        // descriptors without creating any hit entries or allocating a table.
        let width = g.target.r - g.target.l;
        let logical_span = (width - 32).max(1);
        let x =
            |v| (r.l as i64 + ((v - 16) as i64 * (r.r - r.l) as i64 / logical_span as i64)) as i32;
        for (area, _, name, symbol) in scene::home_bottom(d, width) {
            let bounds = scene::rect(x(area.l), r.t, x(area.r), r.b);
            if gate.opacity(bounds) == 0 || bounds.r - bounds.l < dp(54) {
                continue;
            }
            style.plate(dc, bounds, false, false);
            if let Some(glyph) = symbol {
                stroke_icon(
                    dc,
                    glyph,
                    bounds.l + dp(10),
                    (r.t + r.b - dp(16)) / 2,
                    dp(16),
                    secondary,
                );
                label(
                    dc,
                    name,
                    scene::rect(bounds.l + dp(33), r.t, bounds.r - dp(4), r.b),
                    dp(13),
                    500,
                    ink,
                );
            } else {
                label_center(
                    dc,
                    name,
                    scene::rect(bounds.l + dp(8), r.t, bounds.r - dp(7), r.b),
                    dp(13),
                    600,
                    ink,
                );
            }
        }
    }
}
fn moving_page_anchor(
    dc: Raw,
    d: &Data,
    g: super::liquid::FrameGeometry,
    ink: u32,
    secondary: u32,
) {
    if !page_preview(d, g) {
        return;
    }
    if d.page.get() == Page::Home {
        moving_home(dc, d, g);
        return;
    }
    let dp = |x| d.dip(x);
    let shape = d.shape(g.panel, g.progress);
    let gate = super::morph_text::Gate {
        shape,
        offset: 0,
        ramp: dp(12),
    };
    let left = shape.area.l + dp(20);
    let right = shape.area.r - dp(20);
    let y = dp(if privacy_traveller(d, g).is_some() {
        53
    } else {
        56
    });
    let title = scene::rect(left, y, right, y + dp(26));
    let visible = gate.opacity(title);
    if visible == 0
        || right - left < dp(126)
        || privacy_traveller(d, g).is_some_and(|r| rects_near(r, title, dp(4)))
    {
        return;
    }
    let (main, detail): (&str, String) = match d.page.get() {
        Page::Clipboard => ("Буфер обмена", "История по согласию".into()),
        #[cfg(feature = "gsmtc-media")]
        Page::Privacy => (
            "Микрофон",
            match d.privacy.view() {
                super::privacy::View::Active(..) => "Наблюдение активно",
                super::privacy::View::Unavailable => "Источник недоступен",
                _ => "Наблюдение выключено",
            }
            .into(),
        ),
        #[cfg(test)]
        Page::PrivacyFixture => ("Микрофон · демо", "Синтетический сценарий".into()),
        _ => return,
    };
    label_center(
        dc,
        main,
        title,
        dp(if right - left >= dp(210) { 20 } else { 15 }),
        650,
        anchor_color(dc, title, ink, visible),
    );
    let band = scene::rect(left, y + dp(31), right, y + dp(52));
    let visible = gate.opacity(band);
    if visible > 0
        && right - left >= dp(162)
        && privacy_traveller(d, g).is_none_or(|r| !rects_near(r, band, dp(4)))
    {
        label_center(
            dc,
            &detail,
            band,
            dp(12),
            500,
            anchor_color(dc, band, secondary, visible),
        );
    }
}
// A growing *read-only* lyric summary. The real lyric sheet and file/action
// controls still share their original all-or-nothing admission gate.
#[cfg(feature = "gsmtc-media")]
fn transport_glyph(dc: Raw, act: Action, x: i32, y: i32, half: i32, color: u32) {
    let p = |dx: i32, dy: i32| glass::PointF {
        x: x as f32 + (half * dx) as f32 / 10.,
        y: y as f32 + (half * dy) as f32 / 10.,
    };
    let bar = |l, r| {
        glass::polygon(dc, &[p(l, -9), p(r, -9), p(r, 9), p(l, 9)], color);
    };
    match act {
        Action::Play => {
            glass::polygon(dc, &[p(-6, -10), p(10, 0), p(-6, 10)], color);
        }
        Action::Pause => {
            bar(-8, -3);
            bar(3, 8);
        }
        Action::Previous => {
            bar(-10, -7);
            glass::polygon(dc, &[p(9, -9), p(-6, 0), p(9, 9)], color);
        }
        Action::Next => {
            bar(7, 10);
            glass::polygon(dc, &[p(-9, -9), p(6, 0), p(-9, 9)], color);
        }
    }
}
// Feasibility comes from the currently visible slot. Only a legal slot gets a
// phased semantic handoff: outgoing title, then incoming passive mode labels.
// Never draw two complete headers in the same place or create duplicate targets.
#[cfg(feature = "gsmtc-media")]
fn lyrics_handoff(d: &Data, g: super::liquid::FrameGeometry) -> Option<(Rect, u32, u32)> {
    if !g.morph || d.media_layout.get() != crate::island_media_center::MediaLayout::LyricsOnly {
        return None;
    }
    let gate = shell_gate(d, g);
    let a = gate.shape.area;
    let dp = |x| d.dip(x);
    let w = g.target.r - g.target.l;
    let page = page_gate(d, g);
    let shift = page.offset;
    let slot = scene::rect(
        (a.l + dp(16)).max(dp(16) + shift),
        dp(d.fit_y(106)),
        (a.r - dp(16)).min(dp(w - 16) + shift),
        dp(d.fit_y(134)),
    );
    if slot.r - slot.l < dp(225) || gate.opacity(slot) < 200 {
        return None;
    }
    let s = |a: f32, b: f32| {
        let t = ((g.progress - a) / (b - a)).clamp(0., 1.);
        t * t * (3. - 2. * t)
    };
    let label = (256. * (1. - s(0.63, 0.79))).round() as u32;
    let selector = (256. * s(0.79, 0.91)).round() as u32;
    Some((slot, label, selector))
}
#[cfg(feature = "gsmtc-media")]
fn cover_stage(
    dc: Raw,
    d: &Data,
    g: super::liquid::FrameGeometry,
    anchor: Option<(Rect, Option<Rect>)>,
    ink: u32,
    secondary: u32,
) {
    use crate::island_media_center::MediaLayout;
    if !g.morph || d.media_layout.get() != MediaLayout::CoverOnly || !d.media_enabled.get() {
        return;
    }
    let w = g.target.r - g.target.l;
    let dp = |x| d.dip(x);
    let gate = shell_gate(d, g);
    let page = page_gate(d, g);
    let a = gate.shape.area;
    let map = |l, t, r, b| scene::rect(dp(l), dp(d.fit_y(t)), dp(r), dp(d.fit_y(b)));
    // Neither the seek/status row nor transport can fit above this threshold.
    // Also skip all anchor/meta collision work once both native groups fit.
    if a.b < dp(d.fit_y(268)) {
        return;
    }
    let cover = travelling_cover(d, g);
    let info = scene::media_info(w, MediaLayout::CoverOnly);
    let seek = scene::media_seek(w, MediaLayout::CoverOnly);
    let end = map(seek.l - 6, seek.t - 5, seek.r + 6, 309);
    let previous = scene::transport(w, MediaLayout::CoverOnly, Action::Previous);
    let center = scene::transport(w, MediaLayout::CoverOnly, Action::Play);
    let next = scene::transport(w, MediaLayout::CoverOnly, Action::Next);
    let full = map(previous.l - 6, center.t - 6, next.r + 6, center.b + 6);
    let seek_landed = page.opacity(end) > 0;
    let transport_landed = page.opacity(full) > 0;
    if seek_landed && transport_landed {
        return;
    }
    let free = |r| {
        gate.opacity(r) > 0
            && cover.is_none_or(|art| !rects_near(art, r, dp(5)))
            && anchor.is_none_or(|(t, sub)| {
                !rects_near(t, r, dp(3)) && sub.is_none_or(|z| !rects_near(z, r, dp(3)))
            })
    };
    // Clip the descriptor's box, never a glyph. This is the final seek row's
    // true data/unavailability, even when its whole control/track cannot fit.
    let status = scene::rect(
        (dp(seek.l) + page.offset).max(a.l + dp(14)),
        dp(d.fit_y(if scene::narrow(w) { 274 } else { 271 })),
        (dp(seek.r) + page.offset).min(a.r - dp(16)),
        dp(d.fit_y(if scene::narrow(w) { 299 } else { 293 })),
    );
    let meta = anchor.and_then(|b| music_anchor_meta(d, g, b));
    if !seek_landed
        && status.r - status.l >= dp(150)
        && free(status)
        && meta.is_none_or(|z| !rects_near(z, status, dp(4)))
    {
        let v = d.media_view.borrow();
        let caption;
        let text = if let Some(t) = v.timeline {
            let stamp = |ms: i64| format!("{}:{:02}", ms / 60000, (ms / 1000) % 60);
            caption = format!("{} / {}", stamp(t.elapsed_ms()), stamp(t.duration_ms()));
            caption.as_str()
        } else {
            "Позиция и длительность недоступны"
        };
        label(
            dc,
            text,
            status,
            dp(12),
            400,
            anchor_color(dc, status, secondary, gate.opacity(status)),
        );
    }
    if transport_landed {
        return;
    }
    let y = dp(d.fit_y((center.t + center.b) / 2)).min(a.b - dp(22));
    // Reserve the position row even when unavailable: a transport cue never
    // masks its explanation. Fixed X centers match the final real controls.
    if y - dp(10) < status.b + dp(4) || y - dp(10) < dp(d.fit_y(info.b + 4)) {
        return;
    }
    let v = d.media_view.borrow();
    for action in [
        Action::Previous,
        if d.playing() {
            Action::Pause
        } else {
            Action::Play
        },
        Action::Next,
    ] {
        if v.actions & action.bit() == 0 {
            continue;
        }
        let r = scene::transport(w, MediaLayout::CoverOnly, action);
        let x = dp((r.l + r.r) / 2) + page.offset;
        let bounds = scene::rect(x - dp(11), y - dp(11), x + dp(11), y + dp(11));
        if free(bounds) && meta.is_none_or(|z| !rects_near(z, bounds, dp(4))) {
            let alpha = gate.opacity(bounds).min(205);
            transport_glyph(
                dc,
                action,
                x,
                y,
                dp(8),
                anchor_color(dc, bounds, ink, alpha),
            );
        }
    }
}
#[cfg(feature = "gsmtc-media")]
fn music_lyric_preview(d: &Data, g: super::liquid::FrameGeometry) -> Option<Rect> {
    if !g.morph || lyrics_panel_ready(d, g) {
        return None;
    }
    let width = g.target.r - g.target.l;
    let r = scene::media_lyrics(width, d.media_layout.get())?;
    let gate = shell_gate(d, g);
    let a = gate.shape.area;
    let shift = page_gate(d, g).offset;
    let dp = |x| d.dip(x);
    let box_ = scene::rect(
        (dp(r.l) + shift).max(a.l + dp(13)),
        dp(d.fit_y(r.t)),
        (dp(r.r) + shift).min(a.r - dp(13)),
        dp(d.fit_y(r.b)).min(a.b - dp(12)),
    );
    (box_.r - box_.l >= dp(108)
        && box_.b - box_.t >= dp(78)
        && gate.opacity(box_) > 0
        && travelling_cover(d, g).is_none_or(|art| !rects_near(box_, art, dp(6))))
    .then_some(box_)
}
#[cfg(feature = "gsmtc-media")]
fn music_footer_ready(d: &Data, g: super::liquid::FrameGeometry) -> bool {
    use crate::island_media_center::MediaLayout;
    if d.media_layout.get() == MediaLayout::LyricsOnly || !d.media_enabled.get() {
        return false;
    }
    let w = g.target.r - g.target.l;
    let a = scene::media_player(w, d.media_layout.get());
    let i = scene::media_info(w, d.media_layout.get());
    let (l, r) = if scene::media_wide_solo(w, d.media_layout.get()) {
        (i.l, i.r)
    } else {
        (a.l + 16, a.r - 12)
    };
    let gate = page_gate(d, g);
    let box_ = scene::rect(
        d.dip(l - 1),
        d.dip(d.fit_y(358)),
        d.dip(r + 1),
        d.dip(d.fit_y(390)),
    );
    gate.opacity(box_) > 0
        && travelling_cover(d, g)
            .is_none_or(|art| !rects_near(translated(box_, gate.offset), art, d.dip(3)))
}
#[cfg(feature = "gsmtc-media")]
fn music_anchor(d: &Data, g: super::liquid::FrameGeometry) -> Option<(Rect, Option<Rect>)> {
    use crate::island_media_center::MediaLayout;
    if d.page.get() != Page::Music || music_info_ready(d, g) {
        return None;
    }
    let lyrics_only = d.media_layout.get() == MediaLayout::LyricsOnly;
    let lyric_ready = lyrics_panel_ready(d, g);
    if lyrics_only
        && (lyric_ready || lyrics_handoff(d, g).is_some_and(|(_, weight, _)| weight == 0))
    {
        return None;
    }
    let dp = |x| d.dip(x);
    let shape = d.shape(g.panel, g.progress);
    let gate = super::morph_text::Gate {
        shape,
        offset: 0,
        ramp: dp(12),
    };
    let page_gate = page_gate(d, g);
    let width = g.target.r - g.target.l;
    let actual = |l, t, r, b| {
        translated(
            scene::rect(dp(l), dp(d.fit_y(t)), dp(r), dp(d.fit_y(b))),
            page_gate.offset,
        )
    };
    let privacy = moving_privacy_marker(d, g).map(|(r, _)| r);
    let arrow = scene::rect(dp(g.panel.r - 29), dp(14), dp(g.panel.r - 13), dp(27));
    let nav = actual(12, 59, width - 12, 105);
    let modes = actual(10, 100, width - 10, 140);
    // LyricsOnly intentionally has no settled track title. Hand off once the
    // actual layout selector has room instead of jumping back into the header.
    if lyrics_only && gate.opacity(modes) > 0 && music_lyric_preview(d, g).is_some() {
        return None;
    }
    let track = scene::media_seek(width, d.media_layout.get());
    let timeline = actual(track.l - 6, track.t - 5, track.r + 6, 309);
    let previous = scene::transport(width, d.media_layout.get(), Action::Previous);
    let next = scene::transport(width, d.media_layout.get(), Action::Next);
    let center = scene::transport(width, d.media_layout.get(), Action::Play);
    let controls = actual(previous.l - 6, center.t - 6, next.r + 6, center.b + 6);
    let art = travelling_cover(d, g);
    let lyric = lyrics_panel_bounds(d, g)
        .filter(|_| lyric_ready)
        .map(|r| translated(r, page_gate.offset))
        .or_else(|| music_lyric_preview(d, g));
    let visible = |r: Rect| gate.opacity(r) > 0;
    let clear = |r: Rect| {
        visible(r)
            && r.r - r.l >= dp(86)
            && art.is_none_or(|a| !rects_near(r, a, dp(6)))
            && privacy.is_none_or(|a| !rects_near(r, a, dp(8)))
            && (g.progress <= 0.72 || !rects_near(r, arrow, dp(6)))
            && lyric.is_none_or(|sheet| !rects_near(r, sheet, dp(4)))
            && [nav, modes]
                .into_iter()
                .all(|b| !visible(b) || !rects_near(r, b, dp(4)))
            && (lyrics_only
                || [timeline, controls]
                    .into_iter()
                    .all(|b| !visible(b) || !rects_near(r, b, dp(4))))
    };
    let a = shape.area;
    let title_h = dp(if a.b - a.t >= dp(150) { 30 } else { 23 });
    let candidates = if let Some(c) = art {
        let target = scene::media_info(width, d.media_layout.get());
        let mix = |a: i32, b: i32, t: f32| a + ((b - a) as f32 * t).round() as i32;
        let u = ((g.progress - 0.48) / 0.40).clamp(0., 1.);
        let u = u * u * (3. - 2. * u);
        let center = (c.t + c.b - title_h) / 2;
        let y = mix(center, dp(d.fit_y(target.t)), u);
        let final_l = dp(target.l) + page_gate.offset;
        let final_r = dp(target.r) + page_gate.offset;
        let left = mix(c.r + dp(10), final_l, u).max(c.r + dp(10));
        let right = mix(a.r - dp(20), final_r, u).min(a.r - dp(20));
        [
            scene::rect(left, y, right, y + title_h),
            scene::rect(c.r + dp(10), center, a.r - dp(20), center + title_h),
            scene::rect(a.l + dp(20), center, c.l - dp(10), center + title_h),
            scene::rect(
                a.l + dp(20),
                c.b + dp(8),
                a.r - dp(20),
                c.b + dp(8) + title_h,
            ),
            scene::rect(
                a.l + dp(20),
                a.t + dp(40),
                a.r - dp(20),
                a.t + dp(40) + title_h,
            ),
        ]
    } else {
        let base = a.t + dp(44);
        let y = if lyrics_only && passive_nav_bounds(d, g).is_some() {
            let t = ((g.progress - 0.45) / 0.28).clamp(0., 1.);
            base + ((dp(d.fit_y(106)) - base) as f32 * t * t * (3. - 2. * t)).round() as i32
        } else {
            base
        };
        [
            scene::rect(a.l + dp(20), y, a.r - dp(20), y + title_h),
            scene::rect(a.l + dp(20), dp(144), a.r - dp(20), dp(144) + title_h),
            scene::rect(a.l + dp(20), dp(110), a.r - dp(20), dp(110) + title_h),
            if lyrics_only && g.source == 0 {
                // In the shortest part of the compact media lane do not wait for
                // a lyrics rectangle that cannot yet exist.
                scene::rect(
                    a.l + dp(20),
                    a.t + dp(7),
                    a.r - dp(20),
                    a.t + dp(7) + title_h,
                )
            } else {
                scene::rect(a.l + dp(20), dp(65), a.r - dp(20), dp(65) + title_h)
            },
            scene::rect(a.l + dp(20), base, a.r - dp(20), base + title_h),
        ]
    };
    candidates.into_iter().find(|r| clear(*r)).map(|r| {
        let band = if title_h >= dp(28) { 24 } else { 20 };
        let detail = scene::rect(r.l, r.b + dp(2), r.r, r.b + dp(band));
        (r, clear(detail).then_some(detail))
    })
}
#[cfg(feature = "gsmtc-media")]
fn music_anchor_meta(
    d: &Data,
    g: super::liquid::FrameGeometry,
    bounds: (Rect, Option<Rect>),
) -> Option<Rect> {
    use crate::island_media_center::MediaLayout;
    if d.media_layout.get() == MediaLayout::LyricsOnly || music_info_ready(d, g) {
        return None;
    }
    let (title, detail) = bounds;
    let detail = detail?;
    let dp = |x| d.dip(x);
    let width = g.target.r - g.target.l;
    let gate = shell_gate(d, g);
    let y = detail.b + dp(2);
    let r = scene::rect(detail.l, y, detail.r, y + dp(42));
    // Do not wait for the full destination column width. Only the complete
    // two-line supplementary group is admitted, in the actual available
    // column, clear of the track/transport, cover and lyric sheet.
    let seek = scene::media_seek(width, d.media_layout.get());
    (title.r - title.l >= dp(150)
        && r.t >= dp(d.fit_y(145))
        && r.b <= dp(d.fit_y(seek.t - 4))
        && gate.opacity(r) >= 160
        && travelling_cover(d, g).is_none_or(|a| !rects_near(r, a, dp(6)))
        && music_lyric_preview(d, g).is_none_or(|a| !rects_near(r, a, dp(5)))
        && lyrics_panel_bounds(d, g)
            .filter(|_| lyrics_panel_ready(d, g))
            .is_none_or(|a| !rects_near(r, translated(a, page_gate(d, g).offset), dp(5))))
    .then_some(r)
}
#[cfg(feature = "gsmtc-media")]
fn moving_music_anchor(dc: Raw, d: &Data, bounds: (Rect, Option<Rect>), ink: u32, secondary: u32) {
    let v = d.media_view.borrow();
    let enabled = d.media_enabled.get();
    let title = if !enabled {
        "Музыка отключена"
    } else if v.title.is_empty() {
        "Нет активного трека"
    } else {
        v.title.as_str()
    };
    let state = if !enabled {
        "Подключение вручную"
    } else {
        v.state
    };
    let (r, detail) = bounds;
    let opacity = d
        .frame
        .get()
        .and_then(|g| lyrics_handoff(d, g))
        .map_or(256, |(_, weight, _)| weight);
    let ink = if opacity == 256 {
        ink
    } else {
        anchor_color(dc, r, ink, opacity)
    };
    let secondary = detail
        .filter(|_| opacity != 256)
        .map_or(secondary, |b| anchor_color(dc, b, secondary, opacity));
    let broad = r.b - r.t >= d.dip(28) && r.r - r.l >= d.dip(185);
    let size = if broad {
        d.frame.get().map_or(20, |g| {
            if scene::media_wide_solo(g.target.r - g.target.l, d.media_layout.get()) {
                20 + (((g.progress - 0.55) / 0.45).clamp(0., 1.) * 4.).round() as i32
            } else {
                20
            }
        })
    } else if r.r - r.l >= d.dip(145) {
        16
    } else {
        12
    };
    // Align the larger landing title with the final metadata column; the
    // compact state keeps its centered composition. Both use the admitted box.
    if broad {
        label(dc, title, r, d.dip(size), 650, ink);
    } else {
        label_center(dc, title, r, d.dip(size), 650, ink);
    }
    if let Some(b) = detail {
        // The landed footer can already own the playback state before the
        // title lands. Don't repeat it in the temporary artist line.
        let footer_room = d.frame.get().is_some_and(|g| music_footer_ready(d, g));
        let sub = if !enabled {
            state.to_owned()
        } else if !v.artist.is_empty() {
            if footer_room {
                v.artist.clone()
            } else if broad {
                format!("{} · {}", v.artist, state)
            } else {
                state.to_owned()
            }
        } else if footer_room {
            String::new()
        } else {
            state.to_owned()
        };
        if !sub.is_empty() {
            if broad {
                label(dc, &sub, b, d.dip(13), 500, secondary);
            } else {
                label_center(dc, &sub, b, d.dip(11), 500, secondary);
            }
        }
    }
    if let Some(r) = d.frame.get().and_then(|g| music_anchor_meta(d, g, bounds)) {
        let mid = r.t + d.dip(21);
        label(
            dc,
            if !enabled || v.album.is_empty() {
                "Альбом недоступен"
            } else {
                &v.album
            },
            scene::rect(r.l, r.t, r.r, mid),
            d.dip(13),
            400,
            secondary,
        );
        label(
            dc,
            if !enabled {
                "Подключение вручную"
            } else if v.source.is_empty() {
                "Источник недоступен"
            } else {
                player_name(&v.source)
            },
            scene::rect(r.l, mid, r.r, r.b),
            d.dip(12),
            400,
            secondary,
        );
    }
}
#[cfg(feature = "gsmtc-media")]
fn music_passive_nav(
    d: &Data,
    g: super::liquid::FrameGeometry,
    anchor: Option<(Rect, Option<Rect>)>,
) -> Option<Rect> {
    let r = passive_nav_bounds(d, g)?;
    let gate = shell_gate(d, g);
    let dp = |x| d.dip(x);
    let page = page_gate(d, g);
    let w = g.target.r - g.target.l;
    let actual = translated(
        scene::rect(dp(12), dp(59), dp(w - 12), dp(105)),
        page.offset,
    );
    let art = travelling_cover(d, g);
    if gate.opacity(actual) > 0 && art.is_none_or(|a| !rects_near(actual, a, dp(3))) {
        return None;
    }
    (art.is_none_or(|a| !rects_near(r, a, dp(5)))
        && anchor.is_none_or(|(title, detail)| {
            !rects_near(r, title, dp(4)) && detail.is_none_or(|b| !rects_near(r, b, dp(4)))
        })
        && music_lyric_preview(d, g).is_none_or(|a| !rects_near(r, a, dp(5))))
    .then_some(r)
}
#[cfg(feature = "gsmtc-media")]
fn music_mode_preview(
    d: &Data,
    g: super::liquid::FrameGeometry,
    anchor: Option<(Rect, Option<Rect>)>,
) -> Option<Rect> {
    let gate = shell_gate(d, g);
    let a = gate.shape.area;
    let dp = |x| d.dip(x);
    let width = g.target.r - g.target.l;
    let page = page_gate(d, g);
    if lyrics_handoff(d, g).is_some_and(|(_, title, _)| title < 256) {
        return None;
    }
    let mapped = |l, t, r, b| {
        translated(
            scene::rect(dp(l), dp(d.fit_y(t)), dp(r), dp(d.fit_y(b))),
            page.offset,
        )
    };
    let nav = mapped(12, 59, width - 12, 105);
    let modes = mapped(10, 100, width - 10, 140);
    let art = travelling_cover(d, g);
    let ready = |r| gate.opacity(r) > 0 && art.is_none_or(|cover| !rects_near(r, cover, dp(3)));
    if ready(nav) && ready(modes) {
        return None;
    }
    let clear = |r: Rect| {
        r.r - r.l >= dp(140)
            && gate.opacity(r) >= 160
            && music_passive_nav(d, g, anchor).is_none_or(|a| !rects_near(r, a, dp(4)))
            && anchor
                .and_then(|a| music_anchor_meta(d, g, a))
                .is_none_or(|a| !rects_near(r, a, dp(4)))
            && art.is_none_or(|cover| !rects_near(r, cover, dp(5)))
            && anchor.is_none_or(|(title, detail)| {
                !rects_near(r, title, dp(4)) && detail.is_none_or(|b| !rects_near(r, b, dp(4)))
            })
            && (!ready(nav) || !rects_near(r, nav, dp(3)))
            && (!ready(modes) || !rects_near(r, modes, dp(3)))
            && music_lyric_preview(d, g).is_none_or(|p| !rects_near(r, p, dp(5)))
    };
    [
        scene::rect(a.l + dp(20), dp(65), a.r - dp(20), dp(94)),
        scene::rect(
            a.l + dp(16),
            dp(d.fit_y(106)),
            a.r - dp(16),
            dp(d.fit_y(134)),
        ),
    ]
    .into_iter()
    .find(|r| clear(*r))
    .or_else(|| {
        // The nav can take the first row while the advancing cover still
        // blocks the full-width second row. Once title/artist have landed,
        // preserve the *real* playback state in the remaining mode lane
        // until the settled footer has space. No simulated segment or hit.
        if ready(modes)
            || !d.media_enabled.get()
            || !music_info_ready(d, g)
            || music_footer_ready(d, g)
        {
            return None;
        }
        let cover = art?;
        let r = scene::rect(
            cover.r + dp(8),
            dp(d.fit_y(109)),
            a.r - dp(20),
            dp(d.fit_y(134)),
        );
        let info = translated(music_info_bounds(d, g), page.offset);
        (r.r - r.l >= dp(270)
            && clear(r)
            && !rects_near(r, info, dp(4))
            && lyrics_panel_bounds(d, g)
                .filter(|_| lyrics_panel_ready(d, g))
                .is_none_or(|p| !rects_near(r, translated(p, page.offset), dp(5)))
            && moving_privacy_marker(d, g).is_none_or(|(p, _)| !rects_near(r, p, dp(8))))
        .then_some(r)
    })
}
// Paint one complete, passive, real-mode selector using the same materials
// and 13/600 label contract as the settled segments. Bounds include a gap
// between adjacent pills. A receding title alone owns the lane until retired.
#[cfg(feature = "gsmtc-media")]
fn passive_modes(
    dc: Raw,
    d: &Data,
    g: super::liquid::FrameGeometry,
    slot: Rect,
    style: PassiveStyle,
    alpha: u32,
) {
    use crate::island_media_center::MediaLayout::{CoverOnly, LyricsOnly, Split};
    let modes: &[_] = if scene::narrow(g.target.r - g.target.l) {
        &[(CoverOnly, "Плеер"), (LyricsOnly, "Текст")]
    } else {
        &[
            (CoverOnly, "Плеер"),
            (Split, "Вместе"),
            (LyricsOnly, "Текст"),
        ]
    };
    let width = slot.r - slot.l;
    let n = modes.len() as i32;
    let dp = |v| (v * style.dpi + 48) / 96;
    for (i, (mode, name)) in modes.iter().enumerate() {
        let x = slot.l + width * i as i32 / n;
        let r = scene::rect(x, slot.t, x + (width - dp(6)) / n, slot.b);
        let selected = *mode == d.media_layout.get();
        // Keep the settled gain continuous during the Lyrics title->selector ramp.
        // Before it lands, fade the new surface *from* its underlying flat panel,
        // never paint title and selector together or composite a previous frame.
        let gain = (alpha * 100 / 256).min(100);
        let faded = PassiveStyle {
            active: blend(style.panel, style.active, gain),
            card: blend(style.panel, style.card, gain),
            edge: blend(style.panel, style.edge, gain),
            accent: blend(style.panel, style.accent, gain),
            ..style
        };
        faded.plate(dc, r, selected, false);
        let color = if selected && (!style.pure || style.hc) {
            style.accent
        } else {
            style.ink
        };
        label_center(
            dc,
            name,
            scene::rect(r.l + dp(8), r.t, r.r - dp(7), r.b),
            dp(13),
            600,
            anchor_color(dc, r, color, alpha),
        );
    }
}
#[cfg(feature = "gsmtc-media")]
fn moving_music_context(
    dc: Raw,
    d: &Data,
    g: super::liquid::FrameGeometry,
    anchor: Option<(Rect, Option<Rect>)>,
    ink: u32,
    secondary: u32,
) {
    use crate::island_media_center::MediaLayout;
    let gate = shell_gate(d, g);
    let dpi = d.dpi() as i32;
    let dp = |v| (v * dpi + 48) / 96;
    let hc = high_contrast();
    let style = PassiveStyle::new(d.look.get(), dpi, hc);
    let (ink, secondary) = if hc {
        let system = unsafe { GetSysColor(8) };
        (system, system)
    } else {
        (ink, secondary)
    };
    let passive = music_passive_nav(d, g, anchor);
    if passive.is_some() {
        paint_passive_nav(dc, d, g, style);
    }
    cover_stage(dc, d, g, anchor, ink, secondary);
    let lyric_selector =
        lyrics_handoff(d, g).filter(|(_, title, opacity)| *title == 0 && *opacity > 0);
    if let Some((slot, _, opacity)) = lyric_selector {
        let w = g.target.r - g.target.l;
        let page = page_gate(d, g);
        let landed = scene::rect(dp(10), dp(d.fit_y(100)), dp(w - 10), dp(d.fit_y(140)));
        if page.opacity(landed) == 0 {
            passive_modes(dc, d, g, slot, style, opacity);
        }
    }
    if lyric_selector.is_none()
        && let Some(r) = music_mode_preview(d, g, anchor)
    {
        let opacity = gate.opacity(r);
        let mode = match d.media_layout.get() {
            MediaLayout::CoverOnly => "Плеер",
            MediaLayout::Split => "Вместе",
            MediaLayout::LyricsOnly => "Текст",
        };
        let state = music_info_ready(d, g) && !music_footer_ready(d, g) && d.media_enabled.get();
        if passive.is_some() && !state && r.r - r.l >= dp(360) {
            passive_modes(dc, d, g, r, style, opacity);
        } else {
            let status = if state {
                let v = d.media_view.borrow();
                format!("{mode} · {}", v.state)
            } else {
                format!("Музыка · {mode}")
            };
            label(
                dc,
                &status,
                r,
                dp(13),
                600,
                anchor_color(dc, r, secondary, opacity),
            );
        }
    }
    if let Some(r) = music_lyric_preview(d, g) {
        let look = d.look.get();
        // All of the rounded plate (including its feather) fits before any
        // pixels are drawn. It is a new adaptive rectangle, not a cropped
        // screenshot or a partly painted final lyrics panel.
        let surface = |dark, pure| {
            if look.theme == 4 {
                rgb(look.tint(pure))
            } else {
                match look.theme {
                    1 => blend(rgb(dark), rgb(0x18181c), 25),
                    2 => blend(rgb(dark), rgb(0x16343d), 24),
                    3 => blend(rgb(dark), rgb(0x442134), 24),
                    _ => rgb(dark),
                }
            }
        };
        let base = surface(0x1b1e2d, 0x25223a);
        let foot = surface(0x11121a, 0x151025);
        if hc {
            rounded(dc, r, dp(18), unsafe { GetSysColor(5) });
        } else {
            let _ = glass::wash(dc, r, dp(18) as f32, base, foot);
        }
        let wide = r.r - r.l >= dp(190);
        let l = r.l + dp(if wide { 16 } else { 12 });
        let right = r.r - dp(12);
        let header_top = if r.b - r.t >= dp(100) { 16 } else { 10 };
        label(
            dc,
            if wide {
                "ТЕКСТ КОМПОЗИЦИИ"
            } else {
                "ТЕКСТ"
            },
            scene::rect(l, r.t + dp(header_top), right, r.t + dp(header_top + 22)),
            dp(11),
            600,
            secondary,
        );
        // Reconcile ONLY already-attached text against the current in-memory
        // track key. Do not look up text, read a file, poll a provider or retain
        // any old song. The full sheet owns actual lyric content and actions.
        let loaded = d.media_enabled.get()
            && d.local_lyrics
                .borrow_mut()
                .reconcile(d.track_key())
                .is_some();
        let start = (r.b - r.t - dp(45)).clamp(dp(33), dp(87));
        let y = r.t + start;
        label(
            dc,
            if loaded {
                "Текст загружен"
            } else {
                "Нет текста"
            },
            scene::rect(l, y, right, y + dp(33)),
            dp(if wide { 25 } else { 16 }),
            650,
            ink,
        );
        if wide && r.b - y >= dp(59) {
            let status = if loaded {
                "Локальный файл"
            } else if d.media_enabled.get() && !d.lyric_status.get().is_empty() {
                d.lyric_status.get()
            } else {
                "Текст не загружен."
            };
            label(
                dc,
                status,
                scene::rect(l, y + dp(36), right, y + dp(58)),
                dp(13),
                400,
                secondary,
            );
        }
    }
}
fn anchor_color(dc: Raw, r: Rect, ink: u32, opacity: u32) -> u32 {
    // COLORREF blending rounds 255/256 to a full 100 percent ink. No
    // GetPixel (or unnecessary GDI flush) is needed at that exact value.
    if opacity == 256 || (opacity == 255 && ink <= 0xffffff) {
        return ink;
    }
    #[link(name = "gdi32")]
    unsafe extern "system" {
        fn GetPixel(dc: Raw, x: i32, y: i32) -> u32;
    }
    let bg = unsafe { GetPixel(dc, r.l, r.t) };
    if bg == 0xffffffff {
        ink
    } else {
        blend(bg, ink, (opacity * 100 + 128) / 256)
    }
}
/// Shared elements stay at normal text metrics while the content clip grows.
pub(super) fn moving_header(dc: Raw, d: &Data, g: super::liquid::FrameGeometry) {
    let r = g.panel;
    let p = g.progress;
    let dpi = d.dpi() as i32;
    let dp = |v| (v * dpi + 48) / 96;
    let ink = rgb(d.look.get().tint(0xfcfbff));
    let mix = |a: i32, b: i32| a + ((b - a) as f32 * p).round() as i32;
    let start = super::liquid::parts(g.row)[g.source].unwrap();
    let head = (r.l + r.r) / 2;
    let y = mix((start.t + start.b) / 2, 20);
    let end = (g.target.l + g.target.r) / 2;
    let alpha = if g.source == 1 {
        100
    } else if g.sibling_visible(1) {
        0
    } else {
        78 + (p * 22.) as u32
    };
    let ink = blend(rgb(panel_color(d)), ink, alpha);
    let title_ink = scene::rect(dp(head - 90), dp(y - 18), dp(head + 92), dp(y + 18));
    // Keep the travelling object continuous; defer the entire secondary header
    // until it clears both brand and date, with the same decision on reverse.
    #[cfg(feature = "gsmtc-media")]
    let cover_blocks = travelling_cover(d, g).is_some_and(|art| rects_near(art, title_ink, dp(8)));
    #[cfg(not(feature = "gsmtc-media"))]
    let cover_blocks = false;
    let timer = timer_traveller(d, g);
    let timer_caption = timer.and_then(|r| travelling_timer_caption(d, g, r));
    let mut blocked = timer.is_some_and(|art| rects_near(art, title_ink, dp(8)))
        || timer_caption.is_some_and(|r| rects_near(r, title_ink, dp(8)));
    if let Some(art) = privacy_traveller(d, g) {
        blocked |= rects_near(art, title_ink, dp(8));
    }
    #[cfg(feature = "gsmtc-media")]
    let music = music_anchor(d, g);
    #[cfg(feature = "gsmtc-media")]
    if let Some((r, detail)) = music {
        blocked |= rects_near(r, title_ink, dp(6))
            || detail.is_some_and(|r| rects_near(r, title_ink, dp(6)));
    }
    let header_clear = !cover_blocks && !blocked;
    if header_clear && (g.source == 1 || (alpha > 0 && r.r - r.l >= 196)) {
        let hx = if g.source == 1 {
            mix(start.l + 12, end - 88)
        } else {
            head - 88
        };
        let size = if g.source == 1 { mix(20, 24) } else { 24 };
        let _ = glass::mark(dc, dp(hx), dp(y - size / 2), dp(size));
        let caption = super::clock_caption(d.clock());
        let left = if g.source == 1 {
            mix(start.l + 38, end - 60)
        } else {
            head - 60
        };
        let right = if g.source == 1 {
            mix(start.r - 9, end + 90)
        } else {
            head + 90
        };
        label_center(
            dc,
            &caption,
            scene::rect(dp(left), dp(y - 18), dp(right), dp(y + 18)),
            dp(13),
            600,
            ink,
        );
    }
    // A single shared cover (or its neutral glyph) travels inside the current rim.
    #[cfg(feature = "gsmtc-media")]
    if let Some(r) = travelling_cover(d, g) {
        let size = r.r - r.l;
        let hc = high_contrast();
        let art = (!hc).then(|| track_art(d)).flatten();
        let large = size >= dp(36) && shell_gate(d, g).opacity(r) > 0;
        let solo = scene::media_wide_solo(g.target.r - g.target.l, d.media_layout.get());
        // Travelling asset owns the only plate. The resting player uses a
        // graphite wash, a 1-DIP inset, muted ink and a quiet light in solo.
        let style = PassiveStyle::new(d.look.get(), dpi, hc);
        if large {
            let accent = art.as_ref().map_or_else(
                || {
                    if hc {
                        style.ink
                    } else {
                        rgb(d.look.get().tint(0x9c7fdc))
                    }
                },
                |a| rgb(a.tint),
            );
            let gate = shell_gate(d, g);
            let margin = (r.l - gate.shape.area.l - dp(8)).clamp(0, dp(1));
            let shell = scene::rect(r.l - margin, r.t - margin, r.r + margin, r.b + margin);
            if gate.opacity(shell) > 0 {
                paint_wash(
                    dc,
                    dpi,
                    shell,
                    18,
                    blend(style.tile, accent, if art.is_some() { 26 } else { 24 }),
                    style.panel,
                    style.ink,
                    hc,
                );
                if solo && art.is_none() && !hc && !style.pure {
                    glass::ambient(
                        dc,
                        scene::rect(
                            shell.l + dp(8),
                            shell.t + dp(10),
                            shell.r - dp(8),
                            shell.b - dp(8),
                        ),
                        style.accent,
                        42,
                    );
                }
            }
        }
        let drawn = art.is_some_and(|a| a.draw(dc, r.l, r.t, size));
        if !drawn {
            let glyph = dp(mix(16, if solo { 58 } else { 36 })).min(size);
            stroke_icon(
                dc,
                Icon::Music,
                r.l + (size - glyph) / 2,
                r.t + (size - glyph) / 2,
                glyph,
                blend(rgb(0xb5a2ff), style.low, (p * 100.) as u32),
            );
        }
    }
    #[cfg(feature = "gsmtc-media")]
    if g.source == 2
        && d.page.get() == Page::Privacy
        && matches!(d.privacy.view(), super::privacy::View::Active(..))
    {
        let (x, top) = g.shared_icon(
            start.l + 8,
            (start.t + start.b) / 2 - 8,
            25,
            d.fit_y(178),
            16,
            d.fit_y(172),
        );
        stroke_icon(
            dc,
            Icon::Shield,
            dp(x),
            dp(top),
            dp(16),
            blend(rgb(d.look.get().tint(0xc7a4ff)), ink, (p * 100.) as u32),
        );
    }
    #[cfg(test)]
    if g.source == 2 && d.page.get() == Page::PrivacyFixture {
        let telegram = d.privacy_fixture() == 2;
        let (x, top) = g.shared_icon(
            start.l + 10,
            start.t + 10,
            31,
            d.fit_y(181),
            16,
            d.fit_y(170),
        );
        let margin = mix(4, 6);
        let badge = scene::rect(
            dp(x - margin),
            dp(top - margin),
            dp(x + 16 + margin),
            dp(top + 16 + margin),
        );
        rounded(
            dc,
            badge,
            dp(20),
            rgb(if telegram { 0x26a5e4 } else { 0x5865f2 }),
        );
        let _ = glass::fixture_app_mark(dc, telegram, dp(x), dp(top), dp(16));
    }
    if let Some(r) = timer {
        stroke_icon(
            dc,
            Icon::Clock,
            r.l,
            r.t,
            r.r - r.l,
            rgb(d.look.get().tint(0xd2a8ff)),
        );
    }
    if let Some(r) = timer_caption {
        let f = d.focus.get();
        let sec = f
            .remaining(Instant::now())
            .unwrap_or(if f == Focus::Idle { 300 } else { 0 });
        label_center(
            dc,
            &format!("{:02}:{:02}", sec / 60, sec % 60),
            r,
            dp(13),
            600,
            rgb(d.look.get().tint(0xfcfbff)),
        );
    }
    moving_page_anchor(
        dc,
        d,
        g,
        rgb(d.look.get().tint(0xfcfbff)),
        rgb(d.look.get().tint(0xc4c9e0)),
    );
    #[cfg(feature = "gsmtc-media")]
    if let Some(bounds) = music {
        moving_music_anchor(
            dc,
            d,
            bounds,
            rgb(d.look.get().tint(0xfcfbff)),
            rgb(d.look.get().tint(0xc4c9e0)),
        );
    }
    #[cfg(feature = "gsmtc-media")]
    if d.page.get() == Page::Music {
        moving_music_context(
            dc,
            d,
            g,
            music,
            rgb(d.look.get().tint(0xfcfbff)),
            rgb(d.look.get().tint(0xc4c9e0)),
        );
    }
    // Until the neighboring privacy lane retires, it already shows the dot.
    // Afterwards carry one marker inside the growing rim, away from clock ink.
    if let Some((r, c)) = moving_privacy_marker(d, g) {
        rounded(dc, r, dp(8), c);
    }
    if p > 0.72 {
        let x = r.r - 21;
        let c = blend(
            rgb(panel_color(d)),
            rgb(d.look.get().tint(0xd3c8f5)),
            ((p - 0.72) * 355.) as u32,
        );
        let pt = |x, y| glass::PointF {
            x: dp(x) as f32,
            y: dp(y) as f32,
        };
        glass::lines(
            dc,
            &[vec![pt(x - 5, 23), pt(x, 18), pt(x + 5, 23)]],
            dp(2) as f32 * 0.9,
            c,
        );
    }
    let shape = d.shape(r, p);
    glass::rim(
        dc,
        shape.area,
        shape.radius,
        dp(1).max(1) as f32,
        rgb(0x9e8bcc),
    );
}
