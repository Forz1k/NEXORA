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
/// Straight BGR from GDI becomes premultiplied BGRA inside the shapes and nothing outside them.
/// Only the corners need arithmetic; everything between them is a plain fill.
pub(super) fn cut(pixels: &mut [u32], width: i32, shapes: &[Shape]) {
    let soft = |p: &mut u32, a: u32| {
        *p = match a {
            0 => 0,
            255 => *p | 0xff00_0000,
            _ => {
                let part = |shift: u32| (((*p >> shift) & 255) * a / 255) << shift;
                (a << 24) | part(16) | part(8) | part(0)
            }
        };
    };
    for (y, row) in pixels.chunks_exact_mut(width as usize).enumerate() {
        let y = y as i32;
        let mut here = shapes.iter().filter(|s| y >= s.area.t && y < s.area.b);
        let (Some(shape), None) = (here.next(), here.next()) else {
            for (x, p) in row.iter_mut().enumerate() {
                let covers = shapes.iter().map(|s| s.cover(x as i32, y));
                soft(p, covers.max().unwrap_or(0));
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
                soft(p, shape.cover(x, y));
            }
        }
    }
}
/// Slightly translucent smoked glass only at nominal 100% user opacity.
fn smoke_panel(pixels: &mut [u32], width: i32, panel: Rect) {
    const SMOKE_ALPHA: u32 = 226;
    for y in panel.t.max(0)..panel.b {
        let row = y as usize * width as usize;
        for x in panel.l.max(0)..panel.r.min(width) {
            let Some(p) = pixels.get_mut(row + x as usize) else { return };
            *p = [24, 16, 8, 0].into_iter().fold(0, |acc, s| {
                acc | ((((*p >> s) & 255) * SMOKE_ALPHA / 255) << s)
            });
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

/// Part of the opening movement after which the page contents start to arrive.
pub(super) const REVEAL: f64 = 0.72;

impl Data {
    pub(super) fn shapes(&self, width: i32, height: i32) -> Vec<Shape> {
        let pill = scene::pill(self.logical(width), self.pill_width());
        let (l, r) = (self.dip(pill.l), self.dip(pill.r).min(width));
        let foot = self.dip(scene::COMPACT_H).min(height);
        let mut shapes = vec![Shape {
            area: scene::rect(l, 0, r, foot),
            radius: foot as f32 / 2.,
        }];
        let top = self.dip(scene::PANEL_Y);
        if height > top {
            shapes.push(Shape {
                area: scene::rect(0, top, width, height),
                radius: (self.dip(20) as f32).min((height - top) as f32 / 2.),
            });
        }
        shapes
    }
    /// True when Windows accepted the frame. With `place` the position, the size and the picture
    /// change in one step, so a moving window never shows an old frame cut to a new outline.
    pub(super) fn present(&self, w: Raw, place: Option<(super::Point, i32, i32)>) -> bool {
        let mut r = Rect::default();
        if let Some((_, width, height)) = place {
            (r.r, r.b) = (width, height);
        } else if unsafe { GetClientRect(w, &mut r) } == 0 {
            return false;
        }
        if r.r <= 0 || r.b <= 0 {
            return false;
        }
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
                paint::draw_scene(dc, r, self);
                unsafe { GdiFlush() };
                // SAFETY: the section owns width*height 32-bit pixels until DeleteObject below.
                let pixels = unsafe {
                    std::slice::from_raw_parts_mut(bits.cast::<u32>(), r.r as usize * r.b as usize)
                };
                let shapes = self.shapes(r.r, r.b);
                let curve = self.curve.get();
                let now = Instant::now();
                if let (true, Some(panel)) = (curve.animating(now), shapes.get(1)) {
                    let shown = ((curve.value(now) - REVEAL) / (1. - REVEAL)) as f32;
                    let body = paint::panel_color(self);
                    veil(pixels, r.r, panel.area, self.dip(9), body, shown);
                }
                cut(pixels, r.r, &shapes);
                if self.look.get().opacity == 100 && self.look.get().theme != 4 && !super::high_contrast()
                    && let Some(panel) = shapes.get(1) {
                    smoke_panel(pixels, r.r, panel.area);
                }
                let size = Size { x: r.r, y: r.b };
                let origin = super::Point::default();
                let at = place
                    .as_ref()
                    .map_or(null(), |(at, _, _)| at as *const super::Point);
                let blend = [0, 0, self.look.get().alpha(), 1];
                ok = unsafe {
                    UpdateLayeredWindow(w, null_mut(), at, &size, dc, &origin, 0, &blend, 2)
                } != 0;
                unsafe { SelectObject(dc, old) };
            }
        }
        unsafe {
            if !bitmap.is_null() {
                DeleteObject(bitmap);
            }
            DeleteDC(dc);
        }
        ok
    }
}

#[cfg(test)]
mod tests {
    use super::*;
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
