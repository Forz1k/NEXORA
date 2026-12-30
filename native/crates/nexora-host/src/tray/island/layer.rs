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
    fn cover(self, x: i32, y: i32) -> u32 {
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
fn smoke_pixel(p: &mut u32) {
    const SMOKE_ALPHA: u32 = 226;
    *p = [24, 16, 8, 0].into_iter().fold(0, |acc, s| {
        acc | ((((*p >> s) & 255) * SMOKE_ALPHA / 255) << s)
    });
}
fn smoke_panel(pixels: &mut [u32], width: i32, panel: Rect) {
    for y in panel.t.max(0)..panel.b {
        let row = y as usize * width as usize;
        for x in panel.l.max(0)..panel.r.min(width) {
            let Some(p) = pixels.get_mut(row + x as usize) else { return };
            smoke_pixel(p);
        }
    }
}
/// While the panel is still growing its contents reflow. Keep them hidden in the glass body and
/// let them arrive during the last part of the movement.
fn veil(pixels: &mut [u32], width: i32, panel: Rect, inset: i32, body: u32, shown: f32) {
    let part = (shown.clamp(0., 1.) * 256.) as u32;
    if part >= 256 {
        return;
    }
    for y in (panel.t + inset).max(0)..(panel.b - inset) {
        let row = (y * width) as usize;
        for x in (panel.l + inset)..(panel.r - inset) {
            let Some(p) = pixels.get_mut(row + x as usize) else {
                return;
            };
            *p = [16, 8, 0].into_iter().fold(0, |acc, shift| {
                let (a, b) = ((*p >> shift) & 255, (body >> shift) & 255);
                acc | (((a * part + b * (256 - part)) / 256) << shift)
            });
        }
    }
}

/// Bound both base pixel vectors to at most 16 MiB total. Larger work areas retain the
/// static compatible effect rather than allocating unbounded decorative caches.
const MAX_CACHE_PIXELS: usize = 2_000_000;
pub(super) fn cache_fits((w,h): (i32,i32)) -> bool {
    w > 0 && h > 0 && (w as usize).checked_mul(h as usize).is_some_and(|len|len <= MAX_CACHE_PIXELS)
}
fn copy_pixels(pixels: &[u32]) -> Option<Vec<u32>> {
    let mut out=Vec::new();
    out.try_reserve_exact(pixels.len()).ok()?;
    out.extend_from_slice(pixels);
    Some(out)
}
/// No retained HDC, bitmap or shared resource: only the composited own-window bytes.
/// The band is intentionally conservative: the contour and halo cannot leave radius+padding.
pub(super) struct BorderCache {
    size: (i32,i32),
    shape: Shape,
    smoke: bool,
    band: i32,
    look: super::look::Look,
    behavior: super::behavior::Behavior,
    raw: Vec<u32>,
    composed: Vec<u32>,
}
impl BorderCache {
    fn matches(&self, d:&Data, r:Rect) -> bool {
        self.size == (r.r,r.b) && self.look == d.look.get() && self.behavior == d.behavior.get()
    }
    fn finish_band(&self, pixels:&mut [u32]) {
        let (w,h)=self.size;
        let band=self.band;
        for (y,row) in pixels.chunks_exact_mut(w as usize).enumerate() {
            let y=y as i32;
            let (from,to)=if y >= band && y < h-band && 2*band < w {(band,w-band)}else{(0,0)};
            if from < to {
                let base=y as usize*w as usize;
                row[from as usize..to as usize].copy_from_slice(&self.composed[base+from as usize..base+to as usize]);
            }
            let mut edge=|x:i32| {
                let p=&mut row[x as usize];
                premultiply_pixel(p,self.shape.cover(x,y));
                if self.smoke { smoke_pixel(p); }
            };
            for x in 0..from { edge(x); }
            for x in to..w { edge(x); }
        }
    }
}
/// Part of the opening movement after which the page contents start to arrive.
pub(super) const REVEAL: f64 = 0.72;

impl Data {
    pub(super) fn shapes(&self, width: i32, height: i32) -> Vec<Shape> {
        if self.logical(height)<=scene::COMPACT_H+3 {
            return self.compact_layout(self.logical(width)).rects().map(|r| {
                let area=scene::rect(self.dip(r.l),0,self.dip(r.r).min(width),height);
                Shape{area,radius:(height/2).min((area.r-area.l)/2) as f32}
            }).collect();
        }
        vec![Shape { area: scene::rect(0, 0, width, height), radius: self.dip(20).min(width / 2).min(height / 2) as f32 }]
    }
    /// True when Windows accepted the frame. With `place` the position, the size and the picture
    /// change in one step, so a moving window never shows an old frame cut to a new outline.
    pub(super) fn present(&self, w: Raw, place: Option<(super::Point, i32, i32)>) -> bool {
        self.present_frame(w, place, false)
    }
    pub(super) fn present_cached_border(&self, w: Raw) -> bool {
        self.present_frame(w, None, true)
    }
    fn present_frame(&self, w: Raw, place: Option<(super::Point, i32, i32)>, border_only:bool) -> bool {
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
        let mut private_clipboard=self.page.get()==scene::Page::Clipboard;
        let epoch=self.border_cache_epoch.get();
        let mut cache=self.border_cache.borrow_mut().take();
        if border_only && (!self.border_motion() || !cache.as_ref().is_some_and(|c|c.matches(self,r))) {
            #[cfg(test)]
            self.border_cache_misses.set(self.border_cache_misses.get()+1);
            return false;
        }
        if !border_only { cache=None; }
        let dc = unsafe { CreateCompatibleDC(null_mut()) };
        if dc.is_null() {
            return false;
        }
        // BITMAPINFOHEADER: 40 bytes, top-down, one plane, 32 bits, uncompressed.
        let info: [i32; 11] = [40, r.r, -r.b, 1 | (32 << 16), 0, 0, 0, 0, 0, 0, 0];
        let mut bits: Raw = null_mut();
        let bitmap =
            unsafe { CreateDIBSection(dc, info.as_ptr().cast(), 0, &mut bits, null_mut(), 0) };
        let mut ok = false;
        if !bitmap.is_null() && !bits.is_null() {
            let old = unsafe { SelectObject(dc, bitmap) };
            if !old.is_null() && old as isize != -1 {
                let shapes = self.shapes(r.r, r.b);
                let shape=shapes[0];
                let curve = self.curve.get();
                let now = Instant::now();
                let smoke=self.look.get().opacity == 100 && self.look.get().theme != 4 && !super::high_contrast()
                    && self.logical(r.b) > scene::COMPACT_H + 3;
                // SAFETY: the section owns width*height 32-bit pixels until DeleteObject below.
                // Do not hold a Rust slice while GDI paints that same section.
                let ptr=bits.cast::<u32>();
                let len=r.r as usize*r.b as usize;
                if let Some(base)=cache.as_ref() {
                    unsafe { std::slice::from_raw_parts_mut(ptr,len) }.copy_from_slice(&base.raw);
                    paint::draw_border(dc,r,self,now);
                    unsafe { GdiFlush() };
                    let pixels=unsafe { std::slice::from_raw_parts_mut(ptr,len) };
                    #[cfg(test)]
                    let mut expected=pixels.to_vec();
                    base.finish_band(pixels);
                    #[cfg(test)]
                    { cut(&mut expected,r.r,&shapes);if smoke { smoke_panel(&mut expected,r.r,shape.area); }
                        assert!(pixels.iter().zip(&expected).all(|(a,b)|a==b),"actual contour-only pixels differ from full alpha conversion"); }
                } else {
                    private_clipboard|=self.page.get()==scene::Page::Clipboard;
                    let cache_enabled=self.logical(r.b)>scene::COMPACT_H+3 && shapes.len()==1 && !private_clipboard && place.is_none() && !curve.animating(now) && self.light_since.get().is_none()
                        && self.border_motion() && cache_fits((r.r,r.b));
                    if cache_enabled {
                        paint::draw_scene_base(dc,r,self);
                        unsafe { GdiFlush() };
                        let pixels=unsafe { std::slice::from_raw_parts_mut(ptr,len) };
                        private_clipboard|=self.page.get()==scene::Page::Clipboard;
                        // Reentrant page changes can invalidate a frame between
                        // paint and cache capture. Never duplicate a stale/private scene.
                        let capture_allowed=!private_clipboard && epoch==self.border_cache_epoch.get() && self.border_cache_safe_scene();
                        if capture_allowed && let Some(raw)=copy_pixels(pixels) {
                            cut(pixels,r.r,&shapes);
                            if smoke { smoke_panel(pixels,r.r,shape.area); }
                            let composed=copy_pixels(pixels);
                            pixels.copy_from_slice(&raw);
                            if let Some(composed)=composed {
                                let band=(shape.radius.ceil() as i32 + self.dip(9)).max(1);
                                cache=Some(BorderCache { size:(r.r,r.b),shape,smoke,band,look:self.look.get(),
                                    behavior:self.behavior.get(),raw,composed });
                            }
                        }
                        // A bounded allocation failure leaves the static full frame in charge.
                        if capture_allowed && cache.is_none() {
                            self.border_cache_blocked.set(true);
                            self.sync_border();
                        }
                        paint::draw_border(dc,r,self,Instant::now());
                    } else {
                        paint::draw_scene(dc,r,self);
                    }
                    unsafe { GdiFlush() };
                    private_clipboard|=self.page.get()==scene::Page::Clipboard;
                    let pixels=unsafe { std::slice::from_raw_parts_mut(ptr,len) };
                    if let Some(base)=cache.as_ref() {
                        #[cfg(test)]
                        let mut expected=pixels.to_vec();
                        base.finish_band(pixels);
                        #[cfg(test)]
                        { cut(&mut expected,r.r,&shapes);if smoke { smoke_panel(&mut expected,r.r,shape.area); }
                            assert!(pixels.iter().zip(&expected).all(|(a,b)|a==b),"cached base initial contour differs from full alpha conversion"); }
                    } else {
                        // Before REVEAL draw_scene paints no body controls, so applying a
                        // full-buffer veil then would only erase expensive shell material.
                        if curve.animating(now) && curve.value(now) >= REVEAL {
                            let shown=((curve.value(now)-REVEAL)/(1.-REVEAL)) as f32;
                            let body=paint::panel_color(self);
                            let content=scene::rect(shape.area.l,self.dip(scene::COMPACT_H),shape.area.r,shape.area.b);
                            veil(pixels,r.r,content,self.dip(9),body,shown);
                        }
                        cut(pixels,r.r,&shapes);
                        if smoke { smoke_panel(pixels,r.r,shape.area); }
                    }
                }
                let size = Size { x: r.r, y: r.b };
                let origin = super::Point::default();
                let at = place
                    .as_ref()
                    .map_or(null(), |(at, _, _)| at as *const super::Point);
                let blend = [0, 0, self.look.get().alpha(), 1];
                if !private_clipboard || epoch==self.border_cache_epoch.get(){
                ok = unsafe {
                    UpdateLayeredWindow(w, null_mut(), at, &size, dc, &origin, 0, &blend, 2)
                } != 0;
                }
                // Clipboard is never RGB cached. Clear its temporary local
                // DIB after the compositor call (best-effort local pixels,
                // not a guarantee about OS compositor or allocator memory).
                if private_clipboard { unsafe{std::slice::from_raw_parts_mut(ptr,len)}.fill(0); }
                unsafe { SelectObject(dc, old) };
            }
        }
        unsafe {
            if !bitmap.is_null() {
                DeleteObject(bitmap);
            }
            DeleteDC(dc);
        }
        if ok && epoch==self.border_cache_epoch.get() && self.border_motion() {
            let mut slot=self.border_cache.borrow_mut();
            if slot.is_none() { *slot=cache; }
            #[cfg(test)]
            if border_only { self.border_cache_hits.set(self.border_cache_hits.get()+1); }
        }
        ok
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn perimeter_cache_bound_and_alpha_equivalence() {
        assert!(cache_fits((850,486)) && cache_fits((2000,1000)));
        assert!(!cache_fits((2001,1000)) && !cache_fits((0,20)) && !cache_fits((-1,20)));
        for (w,h,smoke) in [(232,40,false),(850,486,true),(340,132,true)] {
            let shape=Shape { area:scene::rect(0,0,w,h),radius:20. };
            let raw=(0..w*h).map(|i| ((i as u32).wrapping_mul(1234567))&0x00ff_ffff).collect::<Vec<_>>();
            let mut composed=raw.clone();cut(&mut composed,w,&[shape]);if smoke {smoke_panel(&mut composed,w,shape.area);}
            let cache=BorderCache {size:(w,h),shape,smoke,band:29,look:Default::default(),behavior:Default::default(),raw:raw.clone(),composed};
            let mut overlay=raw;
            for y in 0..h {for x in 0..w {if x<29 || x>=w-29 || y<29 || y>=h-29 {overlay[(y*w+x) as usize]^=0x0000_fefe;}}}
            let mut expected=overlay.clone();cut(&mut expected,w,&[shape]);if smoke {smoke_panel(&mut expected,w,shape.area);}
            cache.finish_band(&mut overlay);
            assert!(overlay==expected,"perimeter and full conversion differ");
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
    fn smoked_glass_composites_over_two_backgrounds_without_leaking_the_gap() {
        let panel = Shape { area: scene::rect(0, 30, 100, 80), radius: 12. };
        let pill = Shape { area: scene::rect(20, 0, 80, 20), radius: 10. };
        let mut pixels = vec![0x0020_3040; 100 * 80];
        cut(&mut pixels, 100, &[pill, panel]);
        smoke_panel(&mut pixels, 100, panel.area);
        let body = pixels[50 * 100 + 50];
        assert_eq!(body >> 24, 226);
        assert_eq!(pixels[25 * 100 + 50], 0);
        assert_eq!(pixels[10 * 100 + 50] >> 24, 255);
        for shift in [0, 8, 16] {
            let dark = (body >> shift) & 255;
            let light = dark + (255 - (body >> 24));
            assert!(light > dark && light <= 255);
        }
        assert!(pixels.iter().all(|p| [16, 8, 0].iter().all(|s| (p >> s) & 255 <= p >> 24)));
        // Conservative luminous panel swatch against white and black backing;
        // preserve 4.5:1 for secondary text at nominal shell opacity.
        let luminance = |v: [u32; 3]| -> f64 {
            v.into_iter().zip([0.2126, 0.7152, 0.0722]).map(|(c, weight)| {
                let x = f64::from(c) / 255.;
                weight * if x <= 0.04045 { x / 12.92 } else { ((x + 0.055) / 1.055).powf(2.4) }
            }).sum()
        };
        for bg in [0, 255] {
            let composite = |rgb: [u32; 3]| rgb.map(|c| (c * 226 + bg * 29) / 255);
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
