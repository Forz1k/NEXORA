//! Presents the finished scene with per-pixel alpha, so the pill and the panel have smooth edges
//! over any wallpaper. The scene itself is the same bounded GDI drawing; nothing is read back from
//! the desktop. When Windows refuses the layered update, the window falls back to its flat region.
use super::{Data, GetClientRect, Raw, Rect, paint, scene};
use std::ptr::{null, null_mut};
use std::time::Instant;

#[repr(C)]
struct Size {
    x: i32,
    y: i32,
}
#[link(name = "user32")]
unsafe extern "system" {
    fn UpdateLayeredWindow(
        window: Raw,
        screen: Raw,
        position: *const super::Point,
        size: *const Size,
        source: Raw,
        origin: *const super::Point,
        key: u32,
        blend: *const [u8; 4],
        flags: u32,
    ) -> i32;
}
#[link(name = "gdi32")]
unsafe extern "system" {
    fn CreateCompatibleDC(dc: Raw) -> Raw;
    fn DeleteDC(dc: Raw) -> i32;
    fn SelectObject(dc: Raw, object: Raw) -> Raw;
    fn DeleteObject(object: Raw) -> i32;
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

/// One rounded shape in pixels.
#[derive(Clone, Copy)]
pub(super) struct Shape {
    pub(super) area: Rect,
    pub(super) radius: f32,
}
impl Shape {
    /// 0..=255 coverage of the pixel centre column/row; only the corner boxes need arithmetic.
    pub(super) fn cover(self, x: i32, y: i32) -> u32 {
        let r = self.area;
        if x < r.l || y < r.t || x >= r.r || y >= r.b {
            return 0;
        }
        let (px, py) = (x as f32 + 0.5, y as f32 + 0.5);
        let dx = (r.l as f32 + self.radius - px).max(px - (r.r as f32 - self.radius));
        let dy = (r.t as f32 + self.radius - py).max(py - (r.b as f32 - self.radius));
        if dx <= 0. || dy <= 0. {
            return 255;
        }
        let edge = self.radius - (dx * dx + dy * dy).sqrt() + 0.5;
        (edge.clamp(0., 1.) * 255.).round() as u32
    }
}
fn premultiply_pixel(p: &mut u32, a: u32) {
    *p = match a {
        0 => 0,
        255 => *p | 0xff00_0000,
        _ => {
            let part = |shift: u32| (((*p >> shift) & 255) * a / 255) << shift;
            (a << 24) | part(16) | part(8) | part(0)
        }
    };
}
/// Straight BGR from GDI becomes premultiplied BGRA inside the shapes and nothing outside them.
/// Only the corners need arithmetic; everything between them is a plain fill.
pub(super) fn cut(pixels: &mut [u32], width: i32, shapes: &[Shape]) {
    for (y, row) in pixels.chunks_exact_mut(width as usize).enumerate() {
        let y = y as i32;
        let mut here = shapes.iter().filter(|s| y >= s.area.t && y < s.area.b);
        let (Some(shape), None) = (here.next(), here.next()) else {
            for (x, p) in row.iter_mut().enumerate() {
                let covers = shapes.iter().map(|s| s.cover(x as i32, y));
                premultiply_pixel(p, covers.max().unwrap_or(0));
            }
            continue;
        };
        let (l, r) = (shape.area.l.clamp(0, width), shape.area.r.clamp(0, width));
        let corner = shape.radius.ceil() as i32;
        let flat = y >= shape.area.t + corner && y < shape.area.b - corner;
        let inner = if flat {
            l..r
        } else {
            let from = (shape.area.l + corner).clamp(l, r);
            from..(shape.area.r - corner).clamp(from, r)
        };
        for (x, p) in row.iter_mut().enumerate() {
            let x = x as i32;
            if inner.contains(&x) {
                *p |= 0xff00_0000;
            } else {
                premultiply_pixel(p, shape.cover(x, y));
            }
        }
    }
}
/// Slightly translucent smoked glass only at nominal 100% user opacity.
pub(super) fn blend_pixel(src: u32, body: u32, alpha: u32) -> u32 {
    if alpha == 256 {
        return src;
    }
    let rb = (((src & 0xff00ff) * alpha + (body & 0xff00ff) * (256 - alpha)) >> 8) & 0xff00ff;
    rb | ((((src & 0xff00) * alpha + (body & 0xff00) * (256 - alpha)) >> 8) & 0xff00)
}
/// Homogeneous interior of a moving panel. The top strip containing visible compact
/// siblings still takes its original per-pixel compositing path, including cover().
/// Other rows have a fixed source span and constant interior alpha; separate the two
/// thin side fades so LLVM can process contiguous pixels without repeated branches.
#[derive(Clone, Copy)]
struct MaterialRow {
    panel: Rect,
    offset: usize,
    span: usize,
    alpha: u32,
    body: u32,
    fade: i32,
}
impl MaterialRow {
    fn paint(self, row: &mut [u32], y: i32) {
        let a = self.panel;
        let left = (a.l.max(0) as usize).min(row.len());
        let right = (a.r.max(0) as usize).min(row.len());
        if left >= right {
            return;
        }
        let from = self.offset.clamp(left, right);
        let to = self.offset.saturating_add(self.span).clamp(from, right);
        // The body is a 24-bit GDI COLORREF: blend(body,body,k) == body, including
        // integer rounding. Never assume the high byte of an input DIB pixel is zero.
        row[left..from].fill(self.body);
        row[to..right].fill(self.body);
        let fade = if self.fade > 1 { self.fade } else { 0 };
        let inner_l = (a.l.saturating_add(fade).max(0) as usize).clamp(from, to);
        let inner_r = (a.r.saturating_sub(fade).max(0) as usize).clamp(inner_l, to);
        let bottom = a.b - 1 - y;
        let edge = |x: usize, p: &mut u32| {
            let dist = (x as i32 - a.l).min(a.r - 1 - x as i32).min(bottom);
            let alpha = if fade > 0 && dist < fade {
                self.alpha * dist.max(0) as u32 / fade as u32
            } else {
                self.alpha
            };
            *p = blend_pixel(*p, self.body, alpha);
        };
        for (i, p) in row[from..inner_l].iter_mut().enumerate() {
            edge(from + i, p);
        }
        for (i, p) in row[inner_r..to].iter_mut().enumerate() {
            edge(inner_r + i, p);
        }
        let alpha = if fade > 0 && bottom < fade {
            self.alpha * bottom.max(0) as u32 / fade as u32
        } else {
            self.alpha
        };
        let middle = &mut row[inner_l..inner_r];
        if alpha == 0 {
            middle.fill(self.body);
        } else if alpha != 256 {
            let rb = (self.body & 0xff00ff) * (256 - alpha);
            let g = (self.body & 0xff00) * (256 - alpha);
            for p in middle {
                let src = *p;
                *p = ((((src & 0xff00ff) * alpha + rb) >> 8) & 0xff00ff)
                    | ((((src & 0xff00) * alpha + g) >> 8) & 0xff00);
            }
        } // alpha=256: the current source pixel including its high byte is the result.
    }
}
const SMOKE_ALPHA: u32 = 244; // 95.7%: keep dark glass dark on light windows.
fn morph_smoke_alpha(progress: f32) -> u32 {
    255 - ((255 - SMOKE_ALPHA) as f32 * progress.clamp(0., 1.)).round() as u32
}
fn smoke_pixel(p: &mut u32) {
    *p = [24, 16, 8, 0].into_iter().fold(0, |acc, s| {
        acc | ((((*p >> s) & 255) * SMOKE_ALPHA / 255) << s)
    });
}
fn smoke_panel(pixels: &mut [u32], width: i32, panel: Rect) {
    for y in panel.t.max(0)..panel.b {
        let row = y as usize * width as usize;
        for x in panel.l.max(0)..panel.r.min(width) {
            let Some(p) = pixels.get_mut(row + x as usize) else {
                return;
            };
            smoke_pixel(p);
        }
    }
}
/// Bound both base pixel vectors to at most 16 MiB total. Larger work areas retain the
/// static compatible effect rather than allocating unbounded decorative caches.
const MAX_CACHE_PIXELS: usize = 2_000_000;
pub(super) fn cache_fits((w, h): (i32, i32)) -> bool {
    w > 0
        && h > 0
        && (w as usize)
            .checked_mul(h as usize)
            .is_some_and(|len| len <= MAX_CACHE_PIXELS)
}
fn copy_pixels(pixels: &[u32]) -> Option<Vec<u32>> {
    let mut out = Vec::new();
    out.try_reserve_exact(pixels.len()).ok()?;
    out.extend_from_slice(pixels);
    Some(out)
}
/// No retained HDC, bitmap or shared resource: only the composited own-window bytes.
/// The band is intentionally conservative: the contour and halo cannot leave radius+padding.
pub(super) struct BorderCache {
    size: (i32, i32),
    shape: Shape,
    smoke: bool,
    band: i32,
    look: super::look::Look,
    behavior: super::behavior::Behavior,
    raw: Vec<u32>,
    composed: Vec<u32>,
}
impl BorderCache {
    fn matches(&self, d: &Data, r: Rect) -> bool {
        self.size == (r.r, r.b) && self.look == d.look.get() && self.behavior == d.behavior.get()
    }
    fn finish_band(&self, pixels: &mut [u32]) {
        let (w, h) = self.size;
        let band = self.band;
        for (y, row) in pixels.chunks_exact_mut(w as usize).enumerate() {
            let y = y as i32;
            let (from, to) = if y >= band && y < h - band && 2 * band < w {
                (band, w - band)
            } else {
                (0, 0)
            };
            if from < to {
                let base = y as usize * w as usize;
                row[from as usize..to as usize]
                    .copy_from_slice(&self.composed[base + from as usize..base + to as usize]);
            }
            let mut edge = |x: i32| {
                let p = &mut row[x as usize];
                premultiply_pixel(p, self.shape.cover(x, y));
                if self.smoke {
                    smoke_pixel(p);
                }
            };
            for x in 0..from {
                edge(x);
            }
            for x in to..w {
                edge(x);
            }
        }
    }
}
/// A backing may have the same physical capacity after a target or scale
/// change. Its recorded text positions are still from the former layout.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
struct PreparedLayout {
    size: (i32, i32),
    target: Rect,
    dpi: u32,
    look: super::look::Look,
}
pub(super) struct Prepared {
    layout: PreparedLayout,
    raw: Vec<u32>,
    text: Vec<super::morph_text::Patch>,
}
impl Data {
    fn can_prepare_home(&self) -> bool {
        #[cfg(feature = "gsmtc-media")]
        if self.media_enabled.get() || self.privacy.enabled() {
            return false;
        }
        self.page.get() == scene::Page::Home
            && self.clipboard_feedback().is_none()
            && !self.has_clipboard_toast_payload()
            && self.border_memory_available()
    }
    pub(super) fn shapes(&self, width: i32, height: i32) -> Vec<Shape> {
        if let Some(g) = self.frame.get() {
            if g.compact() {
                return g.row.rects().map(|r| self.shape(r, 0.)).collect();
            }
            if g.morph {
                let mut shapes = vec![self.shape(g.panel, g.progress)];
                if g.siblings() > 0. {
                    for (i, r) in super::liquid::parts(g.row).into_iter().enumerate() {
                        if g.sibling_visible(i)
                            && let Some(r) = r
                        {
                            shapes.push(self.shape(r, 0.));
                        }
                    }
                }
                return shapes;
            }
        }
        vec![Shape {
            area: scene::rect(0, 0, width, height),
            radius: self.dip(20).min(width / 2).min(height / 2) as f32,
        }]
    }
    /// True when Windows accepted the frame. With `place` the position, the size and the picture
    /// change in one step, so a moving window never shows an old frame cut to a new outline.
    pub(super) fn present(&self, w: Raw, place: Option<(super::Point, i32, i32)>) -> bool {
        self.present_frame(w, place, false)
    }
    pub(super) fn present_cached_border(&self, w: Raw) -> bool {
        self.present_frame(w, None, true)
    }
    fn present_frame(
        &self,
        w: Raw,
        place: Option<(super::Point, i32, i32)>,
        border_only: bool,
    ) -> bool {
        let mut r = Rect::default();
        if let Some((_, width, height)) = place {
            (r.r, r.b) = (width, height);
        } else if unsafe { GetClientRect(w, &mut r) } == 0 {
            return false;
        }
        if r.r <= 0 || r.b <= 0 {
            return false;
        }
        // Own the Vecs locally across UpdateLayeredWindow, which can pump window messages.
        // A reentrant input/visibility update increments the epoch and prevents restoration.
        let mut private_surface = self.private_pixel_surface();
        let epoch = self.border_cache_epoch.get();
        let mut cache = self.border_cache.borrow_mut().take();
        if border_only
            && (!self.border_cache_eligible()
                || !cache.as_ref().is_some_and(|c| c.matches(self, r)))
        {
            #[cfg(test)]
            self.border_cache_misses
                .set(self.border_cache_misses.get() + 1);
            return false;
        }
        if !border_only {
            cache = None;
        }
        let dc = unsafe { CreateCompatibleDC(null_mut()) };
        if dc.is_null() {
            return false;
        }
        // BITMAPINFOHEADER: 40 bytes, top-down, one plane, 32 bits, uncompressed.
        let prepare = self
            .frame
            .get()
            .filter(|g| g.morph && self.can_prepare_home() && !paint::home_preview(self, *g))
            .map(|g| self.dip(g.target.b).max(r.b))
            .filter(|h| cache_fits((r.r, *h)));
        let info: [i32; 11] = [
            40,
            r.r,
            -prepare.unwrap_or(r.b),
            1 | (32 << 16),
            0,
            0,
            0,
            0,
            0,
            0,
            0,
        ];
        let mut bits: Raw = null_mut();
        let bitmap =
            unsafe { CreateDIBSection(dc, info.as_ptr().cast(), 0, &mut bits, null_mut(), 0) };
        let mut ok = false;
        if !bitmap.is_null() && !bits.is_null() {
            let old = unsafe { SelectObject(dc, bitmap) };
            if !old.is_null() && old as isize != -1 {
                let shapes = self.shapes(r.r, r.b);
                let shape = shapes[0];
                let curve = self.curve.get();
                let now = Instant::now();
                let smoke = self.look.get().opacity == 100
                    && self.look.get().theme != 4
                    && !super::high_contrast()
                    && self.frame.get().is_some_and(|g| !g.compact());
                // SAFETY: the section owns width*height 32-bit pixels until DeleteObject below.
                // Do not hold a Rust slice while GDI paints that same section.
                let ptr = bits.cast::<u32>();
                let len = r.r as usize * r.b as usize;
                if let Some(base) = cache.as_ref() {
                    unsafe { std::slice::from_raw_parts_mut(ptr, len) }.copy_from_slice(&base.raw);
                    paint::draw_border(dc, r, self, now);
                    unsafe { GdiFlush() };
                    let pixels = unsafe { std::slice::from_raw_parts_mut(ptr, len) };
                    #[cfg(test)]
                    let mut expected = pixels.to_vec();
                    base.finish_band(pixels);
                    #[cfg(test)]
                    {
                        cut(&mut expected, r.r, &shapes);
                        if smoke {
                            smoke_panel(&mut expected, r.r, shape.area);
                        }
                        assert!(
                            pixels.iter().zip(&expected).all(|(a, b)| a == b),
                            "actual contour-only pixels differ from full alpha conversion"
                        );
                    }
                } else {
                    private_surface |= self.private_pixel_surface();
                    let cache_enabled = self.frame.get().is_some_and(|g| !g.morph && !g.compact())
                        && shapes.len() == 1
                        && !private_surface
                        && place.is_none()
                        && !curve.animating(now)
                        && self.light_since.get().is_none()
                        && self.border_cache_eligible()
                        && cache_fits((r.r, r.b));
                    if cache_enabled {
                        paint::draw_scene_base(dc, r, self);
                        unsafe { GdiFlush() };
                        let pixels = unsafe { std::slice::from_raw_parts_mut(ptr, len) };
                        private_surface |= self.private_pixel_surface();
                        // Reentrant page changes can invalidate a frame between
                        // paint and cache capture. Never duplicate a stale/private scene.
                        let capture_allowed = !private_surface
                            && epoch == self.border_cache_epoch.get()
                            && self.border_cache_eligible();
                        if capture_allowed && let Some(raw) = copy_pixels(pixels) {
                            cut(pixels, r.r, &shapes);
                            if smoke {
                                smoke_panel(pixels, r.r, shape.area);
                            }
                            let composed = copy_pixels(pixels);
                            pixels.copy_from_slice(&raw);
                            if let Some(composed) = composed {
                                let band = (shape.radius.ceil() as i32 + self.dip(9)).max(1);
                                cache = Some(BorderCache {
                                    size: (r.r, r.b),
                                    shape,
                                    smoke,
                                    band,
                                    look: self.look.get(),
                                    behavior: self.behavior.get(),
                                    raw,
                                    composed,
                                });
                            }
                        }
                        // A bounded allocation failure leaves the static full frame in charge.
                        if capture_allowed && cache.is_none() {
                            self.border_cache_blocked.set(true);
                            self.sync_border();
                        }
                        paint::draw_border(dc, r, self, Instant::now());
                    } else {
                        if let Some(g) = self.frame.get().filter(|g| g.morph) {
                            // The target layout is never scaled. Its rows are clipped by the moving rim.
                            let target = self.shape(g.target, 1.).area;
                            let page = scene::rect(0, 0, target.r - target.l, target.b);
                            let offset =
                                (shape.area.r - page.r).max(0).min(r.r - page.r.min(r.r)) as usize;
                            let gate = super::morph_text::Gate {
                                shape,
                                offset: offset as i32,
                                ramp: self.dip(12),
                            };
                            let layout = prepare.map(|h| PreparedLayout {
                                size: (r.r, h),
                                target: g.target,
                                dpi: self.dpi(),
                                look: self.look.get(),
                            });
                            let base = self.prepared.borrow_mut().take();
                            if let Some(base) = base.filter(|b| Some(b.layout) == layout) {
                                let pixels = unsafe { std::slice::from_raw_parts_mut(ptr, len) };
                                pixels.copy_from_slice(&base.raw[..len]);
                                for run in &base.text {
                                    run.reveal(pixels, gate);
                                }
                                self.prepared.replace(Some(base));
                            } else {
                                let backing = prepare.map(|h| (ptr.cast_const(), r.r, h));
                                // The painter's recording scope ends before selecting another bitmap.
                                let (text, complete) = unsafe {
                                    super::morph_text::paint(dc, gate, backing, || {
                                        paint::draw_scene_base(dc, page, self)
                                    })
                                };
                                unsafe { GdiFlush() };
                                let saved = layout
                                    .filter(|_| {
                                        complete
                                            && self.can_prepare_home()
                                            && epoch == self.border_cache_epoch.get()
                                    })
                                    .and_then(|layout| {
                                        copy_pixels(unsafe {
                                            std::slice::from_raw_parts(
                                                ptr,
                                                (layout.size.1 * r.r) as usize,
                                            )
                                        })
                                        .map(|raw| (layout, raw))
                                    });
                                let pixels = unsafe { std::slice::from_raw_parts_mut(ptr, len) };
                                for run in &text {
                                    run.reveal(pixels, gate);
                                }
                                if let Some((layout, raw)) = saved {
                                    self.prepared.replace(Some(Prepared { layout, raw, text }));
                                }
                            }
                            let band = self.dip(44).min(r.b) as usize;
                            let stride = r.r as usize;
                            let pixels = unsafe { std::slice::from_raw_parts_mut(ptr, len) };
                            let span = (page.r as usize).min(stride.saturating_sub(offset));
                            if offset > 0 && span > 0 {
                                for row in pixels.chunks_exact_mut(stride) {
                                    row.copy_within(..span, offset);
                                }
                            }
                            // Only the top strip overlaps compact neighbours. No private frame cache.
                            let strip = if g.siblings() > 0. {
                                let strip = pixels[..band * stride].to_vec();
                                paint::draw_scene_base(
                                    dc,
                                    scene::rect(0, 0, r.r, self.dip(36)),
                                    self,
                                );
                                paint::draw_neighbour_borders(dc, self, g, now);
                                unsafe { GdiFlush() };
                                strip
                            } else {
                                Vec::new()
                            };
                            let pixels = unsafe { std::slice::from_raw_parts_mut(ptr, len) };
                            let shown = ((g.progress - 0.04) / 0.74).clamp(0., 1.);
                            let alpha = (256. * shown * (2. - shown)) as u32;
                            let body = if self.look.get().theme == 4 {
                                paint::panel_color(self)
                            } else {
                                0x09090e
                            };
                            let a = shape.area;
                            // Material only: do not vignette glyphs inside the five-DIP reveal inset.
                            let fade = (self.dip(5) as f32 * (1. - g.progress).min(0.65)) as i32;
                            let material = MaterialRow {
                                panel: a,
                                offset,
                                span,
                                alpha,
                                body,
                                fade,
                            };
                            for (y, row) in pixels
                                .chunks_exact_mut(stride)
                                .enumerate()
                                .take(a.b.max(0) as usize)
                                .skip(a.t.max(0) as usize)
                            {
                                if y >= band || strip.is_empty() {
                                    material.paint(row, y as i32);
                                    continue;
                                }
                                for (x, p) in row
                                    .iter_mut()
                                    .enumerate()
                                    .take(a.r.max(0) as usize)
                                    .skip(a.l.max(0) as usize)
                                {
                                    if shape.cover(x as i32, y as i32) == 0 {
                                        continue;
                                    }
                                    let src = if x < offset || x >= offset + span {
                                        body
                                    } else {
                                        strip.get(y * stride + x).copied().unwrap_or(*p)
                                    };
                                    let distance = (x as i32 - a.l)
                                        .min(a.r - 1 - x as i32)
                                        .min(a.b - 1 - y as i32);
                                    let opacity = if fade > 1 && distance < fade {
                                        alpha * distance.max(0) as u32 / fade as u32
                                    } else {
                                        alpha
                                    };
                                    *p = blend_pixel(src, body, opacity);
                                }
                            }
                            paint::moving_header(dc, self, g);
                            paint::draw_border(dc, r, self, now);
                        } else {
                            paint::draw_scene(dc, r, self);
                        }
                    }
                    unsafe { GdiFlush() };
                    private_surface |= self.private_pixel_surface();
                    let pixels = unsafe { std::slice::from_raw_parts_mut(ptr, len) };
                    if let Some(base) = cache.as_ref() {
                        #[cfg(test)]
                        let mut expected = pixels.to_vec();
                        base.finish_band(pixels);
                        #[cfg(test)]
                        {
                            cut(&mut expected, r.r, &shapes);
                            if smoke {
                                smoke_panel(&mut expected, r.r, shape.area);
                            }
                            assert!(
                                pixels.iter().zip(&expected).all(|(a, b)| a == b),
                                "cached base initial contour differs from full alpha conversion"
                            );
                        }
                    } else {
                        cut(pixels, r.r, &shapes);
                        if let Some(g) = self.frame.get().filter(|g| g.compact()) {
                            for (slot, side) in [g.row.media, g.row.activity]
                                .into_iter()
                                .zip(self.sides.get())
                            {
                                if let Some(part) = slot
                                    && side.alpha < 255
                                {
                                    let l = self.dip(part.l).clamp(0, r.r) as usize;
                                    let end = self.dip(part.r).clamp(l as i32, r.r) as usize;
                                    for row in pixels.chunks_exact_mut(r.r as usize) {
                                        for p in &mut row[l..end] {
                                            *p = [24, 16, 8, 0].into_iter().fold(0, |acc, s| {
                                                acc | ((((*p >> s) & 255) * side.alpha / 255) << s)
                                            });
                                        }
                                    }
                                }
                            }
                        }
                        if let Some(g) = self.frame.get().filter(|g| g.morph) {
                            let k = (255. * g.siblings()) as u32;
                            if shapes.len() > 1 {
                                for (y, row) in pixels
                                    .chunks_exact_mut(r.r as usize)
                                    .take(self.dip(44) as usize)
                                    .enumerate()
                                {
                                    for (x, p) in row.iter_mut().enumerate() {
                                        if *p != 0 && shape.cover(x as i32, y as i32) == 0 {
                                            *p = [24, 16, 8, 0].into_iter().fold(0, |acc, s| {
                                                acc | ((((*p >> s) & 255) * k / 255) << s)
                                            });
                                        }
                                    }
                                }
                            }
                        }
                        if smoke {
                            if let Some(g) = self.frame.get().filter(|g| g.morph) {
                                let level = morph_smoke_alpha(g.progress);
                                for p in pixels {
                                    *p = [24, 16, 8, 0].into_iter().fold(0, |acc, s| {
                                        acc | ((((*p >> s) & 255) * level / 255) << s)
                                    });
                                }
                            } else {
                                smoke_panel(pixels, r.r, shape.area);
                            }
                        }
                    }
                }
                let size = Size { x: r.r, y: r.b };
                let origin = super::Point::default();
                let at = place
                    .as_ref()
                    .map_or(null(), |(at, _, _)| at as *const super::Point);
                let blend = [0, 0, self.look.get().alpha(), 1];
                private_surface |= self.private_pixel_surface();
                if !private_surface || epoch == self.border_cache_epoch.get() {
                    ok = unsafe {
                        UpdateLayeredWindow(w, null_mut(), at, &size, dc, &origin, 0, &blend, 2)
                    } != 0;
                }
                #[cfg(all(test, feature = "gsmtc-media"))]
                let perf_only = ok
                    && !private_surface
                    && super::perf_qa::presented(
                        w,
                        self.frame.get().map(|g| g.progress),
                        border_only,
                    );
                #[cfg(all(test, feature = "gsmtc-media"))]
                if ok && !perf_only && self.reference_scene() && !private_surface {
                    super::liquid_qa::presented(self, r, unsafe {
                        std::slice::from_raw_parts(ptr, len)
                    });
                }
                // Private Clipboard and capture metadata are never RGB cached. Clear the local
                // DIB after the compositor call (best-effort local pixels,
                // not a guarantee about OS compositor or allocator memory).
                if private_surface {
                    unsafe {
                        std::slice::from_raw_parts_mut(
                            ptr,
                            r.r as usize * prepare.unwrap_or(r.b) as usize,
                        )
                    }
                    .fill(0);
                }
                unsafe { SelectObject(dc, old) };
            }
        }
        unsafe {
            if !bitmap.is_null() {
                DeleteObject(bitmap);
            }
            DeleteDC(dc);
        }
        if ok && epoch == self.border_cache_epoch.get() && self.border_cache_eligible() {
            let mut slot = self.border_cache.borrow_mut();
            if slot.is_none() {
                *slot = cache;
            }
            #[cfg(test)]
            if border_only {
                self.border_cache_hits.set(self.border_cache_hits.get() + 1);
            }
        }
        ok
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn prepared_home_pixels_are_not_reused_for_another_layout_of_equal_capacity() {
        let layout = PreparedLayout {
            size: (640, 552),
            target: scene::rect(0, 0, 640, 552),
            dpi: 96,
            look: Default::default(),
        };
        assert_ne!(
            layout,
            PreparedLayout {
                target: scene::rect(132, 0, 472, 552),
                ..layout
            }
        );
        assert_ne!(
            layout,
            PreparedLayout {
                target: scene::rect(0, 0, 640, 410),
                ..layout
            }
        );
        assert_ne!(layout, PreparedLayout { dpi: 120, ..layout });
        assert_ne!(
            layout,
            PreparedLayout {
                size: (640, 551),
                ..layout
            }
        );
        let look = super::super::look::Look {
            theme: 1,
            ..layout.look
        };
        assert_ne!(layout, PreparedLayout { look, ..layout });
    }
    #[test]
    fn morph_material_row_matches_original_exactly() {
        // Include nonzero unused DIB bytes, bounded source spans, out-of-viewport panels,
        // fractional rim thicknesses, bottom fades, and all integer blend weights.
        let seed: Vec<u32> = (0..73u32)
            .map(|x| x.wrapping_mul(0x9e37_79b9) ^ 0xdae9_87ac)
            .collect();
        for (l, r, offset, span) in [
            (-9, 61, 4, 43),
            (2, 70, 0, 73),
            (3, 82, 8, 70),
            (9, 39, 50, 7),
            (1, 4, 1, 2),
            (19, 28, 0, 0),
            (6, 11, 8, 1),
            (-12, 94, 0, 73),
        ] {
            let panel = scene::rect(l, 0, r, 31);
            for (fade, y) in [
                (0, 1),
                (1, 29),
                (2, 29),
                (3, 30),
                (3, 15),
                (5, 28),
                (12, 19),
            ] {
                for alpha in 0..=256 {
                    let body = if alpha % 2 == 0 { 0x09090e } else { 0xf1a4bc };
                    let mut expected = seed.clone();
                    let mut actual = seed.clone();
                    for (x, p) in expected
                        .iter_mut()
                        .enumerate()
                        .take(r.max(0) as usize)
                        .skip(l.max(0) as usize)
                    {
                        let src = if x < offset || x >= offset + span {
                            body
                        } else {
                            *p
                        };
                        let distance = (x as i32 - l).min(r - 1 - x as i32).min(panel.b - 1 - y);
                        let opacity = if fade > 1 && distance < fade {
                            alpha * distance.max(0) as u32 / fade as u32
                        } else {
                            alpha
                        };
                        *p = blend_pixel(src, body, opacity);
                    }
                    MaterialRow {
                        panel,
                        offset,
                        span,
                        alpha,
                        body,
                        fade,
                    }
                    .paint(&mut actual, y);
                    assert_eq!(
                        actual, expected,
                        "l={l} r={r} y={y} fade={fade} alpha={alpha}"
                    );
                }
            }
        }
    }
    #[test]
    fn perimeter_cache_bound_and_alpha_equivalence() {
        assert!(cache_fits((850, 486)) && cache_fits((2000, 1000)));
        assert!(!cache_fits((2001, 1000)) && !cache_fits((0, 20)) && !cache_fits((-1, 20)));
        for (w, h, smoke) in [(232, 40, false), (850, 486, true), (340, 132, true)] {
            let shape = Shape {
                area: scene::rect(0, 0, w, h),
                radius: 20.,
            };
            let raw = (0..w * h)
                .map(|i| ((i as u32).wrapping_mul(1234567)) & 0x00ff_ffff)
                .collect::<Vec<_>>();
            let mut composed = raw.clone();
            cut(&mut composed, w, &[shape]);
            if smoke {
                smoke_panel(&mut composed, w, shape.area);
            }
            let cache = BorderCache {
                size: (w, h),
                shape,
                smoke,
                band: 29,
                look: Default::default(),
                behavior: Default::default(),
                raw: raw.clone(),
                composed,
            };
            let mut overlay = raw;
            for y in 0..h {
                for x in 0..w {
                    if x < 29 || x >= w - 29 || y < 29 || y >= h - 29 {
                        overlay[(y * w + x) as usize] ^= 0x0000_fefe;
                    }
                }
            }
            let mut expected = overlay.clone();
            cut(&mut expected, w, &[shape]);
            if smoke {
                smoke_panel(&mut expected, w, shape.area);
            }
            cache.finish_band(&mut overlay);
            assert!(overlay == expected, "perimeter and full conversion differ");
        }
    }
    #[test]
    fn the_fast_fill_matches_the_coverage_of_every_pixel() {
        for (radius, pill) in [(10., 20), (12.5, 25), (7.3, 31)] {
            let shapes = [
                Shape {
                    area: scene::rect(21, 0, 82, pill),
                    radius,
                },
                Shape {
                    area: scene::rect(-1, 35, 101, 79),
                    radius: radius + 3.,
                },
            ];
            let mut pixels = vec![0x00ff_ffff_u32; 100 * 80];
            cut(&mut pixels, 100, &shapes);
            for (i, p) in pixels.iter().enumerate() {
                let (x, y) = ((i % 100) as i32, (i / 100) as i32);
                let a = shapes.iter().map(|s| s.cover(x, y)).max().unwrap_or(0);
                assert_eq!(p >> 24, a, "{x},{y} radius {radius}");
            }
        }
    }
    #[test]
    fn smoke_alpha_reaches_the_exact_settled_material_without_a_jump() {
        assert_eq!(morph_smoke_alpha(0.), 255);
        assert_eq!(morph_smoke_alpha(1.), SMOKE_ALPHA);
        let mut previous = 255;
        for step in 1..=100 {
            let now = morph_smoke_alpha(step as f32 / 100.);
            assert!(now <= previous && previous - now <= 1);
            previous = now;
        }
        assert_eq!(morph_smoke_alpha(0.999), SMOKE_ALPHA);
    }
    #[test]
    fn smoked_glass_composites_over_two_backgrounds_without_leaking_the_gap() {
        let panel = Shape {
            area: scene::rect(0, 30, 100, 80),
            radius: 12.,
        };
        let pill = Shape {
            area: scene::rect(20, 0, 80, 20),
            radius: 10.,
        };
        let mut pixels = vec![0x0020_3040; 100 * 80];
        cut(&mut pixels, 100, &[pill, panel]);
        smoke_panel(&mut pixels, 100, panel.area);
        let body = pixels[50 * 100 + 50];
        assert_eq!(body >> 24, SMOKE_ALPHA);
        assert_eq!(pixels[25 * 100 + 50], 0);
        assert_eq!(pixels[10 * 100 + 50] >> 24, 255);
        for shift in [0, 8, 16] {
            let dark = (body >> shift) & 255;
            let light = dark + (255 - (body >> 24));
            assert!(light > dark && light <= 255);
        }
        assert!(
            pixels
                .iter()
                .all(|p| [16, 8, 0].iter().all(|s| (p >> s) & 255 <= p >> 24))
        );
        // Conservative luminous panel swatch against white and black backing;
        // preserve 4.5:1 for secondary text at nominal shell opacity.
        let luminance = |v: [u32; 3]| -> f64 {
            v.into_iter()
                .zip([0.2126, 0.7152, 0.0722])
                .map(|(c, weight)| {
                    let x = f64::from(c) / 255.;
                    weight
                        * if x <= 0.04045 {
                            x / 12.92
                        } else {
                            ((x + 0.055) / 1.055).powf(2.4)
                        }
                })
                .sum()
        };
        for bg in [0, 255] {
            let composite =
                |rgb: [u32; 3]| rgb.map(|c| (c * SMOKE_ALPHA + bg * (255 - SMOKE_ALPHA)) / 255);
            let ink = luminance(composite([211, 200, 245]));
            let panel = luminance(composite([78, 52, 130]));
            assert!((ink + 0.05) / (panel + 0.05) >= 4.5);
        }
    }
    #[test]
    fn edges_are_smooth_and_the_gap_is_empty() {
        let shapes = [
            Shape {
                area: scene::rect(20, 0, 80, 20),
                radius: 10.,
            },
            Shape {
                area: scene::rect(0, 30, 100, 80),
                radius: 12.,
            },
        ];
        let mut pixels = vec![0x00c0_8040_u32; 100 * 80];
        cut(&mut pixels, 100, &shapes);
        let at = |x: usize, y: usize| pixels[y * 100 + x];
        assert_eq!(at(50, 10), 0xffc0_8040);
        assert_eq!(at(50, 25), 0, "the gap belongs to the desktop");
        assert_eq!(at(0, 30), 0, "corner");
        assert_eq!(at(0, 55), 0xffc0_8040);
        let partial = pixels
            .iter()
            .filter(|p| !matches!(**p >> 24, 0 | 255))
            .count();
        assert!(partial > 16, "corners carry partial coverage");
        assert!(
            pixels
                .iter()
                .all(|p| [16, 8, 0].iter().all(|s| (p >> s) & 255 <= p >> 24)),
            "premultiplied"
        );
    }
}
