//! Antialiased glass surfaces through the GDI+ that ships with Windows. No new package, capture,
//! blur or render loop: every call fills one bounded shape inside an existing paint.
//! A `false` result leaves the caller's flat GDI fallback in charge.
use super::{Raw, Rect};
use std::ptr::null_mut;
use std::sync::OnceLock;

#[repr(C)]
struct Startup {
    version: u32,
    callback: Raw,
    no_background_thread: i32,
    no_external_codecs: i32,
}
#[repr(C)]
#[derive(Clone, Copy)]
pub(super) struct PointF {
    pub x: f32,
    pub y: f32,
}
#[link(name = "gdiplus")]
unsafe extern "system" {
    fn GdiplusStartup(token: *mut usize, input: *const Startup, output: Raw) -> i32;
    fn GdipCreateFromHDC(dc: Raw, graphics: *mut Raw) -> i32;
    fn GdipDeleteGraphics(graphics: Raw) -> i32;
    fn GdipSetSmoothingMode(graphics: Raw, mode: i32) -> i32;
    fn GdipSetPixelOffsetMode(graphics: Raw, mode: i32) -> i32;
    fn GdipSetInterpolationMode(graphics: Raw, mode: i32) -> i32;
    fn GdipCreatePath(fill: i32, path: *mut Raw) -> i32;
    fn GdipDeletePath(path: Raw) -> i32;
    fn GdipAddPathArc(
        path: Raw,
        x: f32,
        y: f32,
        width: f32,
        height: f32,
        start: f32,
        sweep: f32,
    ) -> i32;
    fn GdipClosePathFigure(path: Raw) -> i32;
    fn GdipAddPathEllipse(path: Raw, x: f32, y: f32, width: f32, height: f32) -> i32;
    fn GdipCreatePathGradientFromPath(path: Raw, brush: *mut Raw) -> i32;
    fn GdipSetPathGradientCenterColor(brush: Raw, color: u32) -> i32;
    fn GdipSetPathGradientSurroundColorsWithCount(
        brush: Raw,
        colors: *const u32,
        count: *mut i32,
    ) -> i32;
    fn GdipCreateLineBrush(
        from: *const PointF,
        to: *const PointF,
        first: u32,
        last: u32,
        wrap: i32,
        brush: *mut Raw,
    ) -> i32;
    fn GdipSetLinePresetBlend(
        brush: Raw,
        colors: *const u32,
        positions: *const f32,
        count: i32,
    ) -> i32;
    fn GdipDeleteBrush(brush: Raw) -> i32;
    fn GdipFillPath(graphics: Raw, brush: Raw, path: Raw) -> i32;
    fn GdipFillRectangle(graphics: Raw, brush: Raw, x: f32, y: f32, width: f32, height: f32)
    -> i32;
    fn GdipCreatePen1(color: u32, width: f32, unit: i32, pen: *mut Raw) -> i32;
    fn GdipCreatePen2(brush: Raw, width: f32, unit: i32, pen: *mut Raw) -> i32;
    fn GdipSetPenColor(pen: Raw, color: u32) -> i32;
    fn GdipSetPenLineCap197819(pen: Raw, start: i32, end: i32, dash: i32) -> i32;
    fn GdipSetPenLineJoin(pen: Raw, join: i32) -> i32;
    fn GdipDeletePen(pen: Raw) -> i32;
    fn GdipDrawPath(graphics: Raw, pen: Raw, path: Raw) -> i32;
    fn GdipDrawLines(graphics: Raw, pen: Raw, points: *const PointF, count: i32) -> i32;
    fn GdipFillPolygon(
        graphics: Raw,
        brush: Raw,
        points: *const PointF,
        count: i32,
        mode: i32,
    ) -> i32;
    fn GdipCreateBitmapFromScan0(
        width: i32,
        height: i32,
        stride: i32,
        format: i32,
        pixels: *const u8,
        bitmap: *mut Raw,
    ) -> i32;
    fn GdipDrawImageRectI(
        graphics: Raw,
        image: Raw,
        x: i32,
        y: i32,
        width: i32,
        height: i32,
    ) -> i32;
    fn GdipDisposeImage(image: Raw) -> i32;
}

struct Graphics(Raw);
impl Drop for Graphics {
    fn drop(&mut self) {
        unsafe { GdipDeleteGraphics(self.0) };
    }
}
impl Graphics {
    fn new(dc: Raw) -> Option<Self> {
        static READY: OnceLock<bool> = OnceLock::new();
        // The process keeps GDI+ until exit, so no window can outlive its token.
        let ready = *READY.get_or_init(|| {
            let mut token = 0;
            let input = Startup {
                version: 1,
                callback: null_mut(),
                no_background_thread: 0,
                no_external_codecs: 0,
            };
            unsafe { GdiplusStartup(&mut token, &input, null_mut()) == 0 }
        });
        let mut raw = null_mut();
        if !ready || unsafe { GdipCreateFromHDC(dc, &mut raw) } != 0 || raw.is_null() {
            return None;
        }
        unsafe {
            GdipSetSmoothingMode(raw, 4);
            GdipSetPixelOffsetMode(raw, 4);
        }
        Some(Self(raw))
    }
}

/// A preview-only process has no earlier island paint. Initialize the same GDI+ engine
/// before allocating any gradient brush; do not rely on a preceding production frame.
pub(super) fn prepare_preview(dc: Raw) -> bool {
    Graphics::new(dc).is_some()
}

struct Path(Raw);
impl Drop for Path {
    fn drop(&mut self) {
        unsafe { GdipDeletePath(self.0) };
    }
}
fn round_path(r: Rect, inset: f32, radius: f32) -> Option<Path> {
    let (l, t) = (r.l as f32 + inset, r.t as f32 + inset);
    let (w, h) = (
        (r.r - r.l) as f32 - 2. * inset,
        (r.b - r.t) as f32 - 2. * inset,
    );
    if w <= 0. || h <= 0. {
        return None;
    }
    let d = (2. * (radius - inset)).clamp(0.5, w.min(h));
    let mut raw = null_mut();
    if unsafe { GdipCreatePath(0, &mut raw) } != 0 || raw.is_null() {
        return None;
    }
    let path = Path(raw);
    for (x, y, start) in [
        (l, t, 180.),
        (l + w - d, t, 270.),
        (l + w - d, t + h - d, 0.),
        (l, t + h - d, 90.),
    ] {
        if unsafe { GdipAddPathArc(raw, x, y, d, d, start, 90.) } != 0 {
            return None;
        }
    }
    (unsafe { GdipClosePathFigure(raw) } == 0).then_some(path)
}

struct Brush(Raw);
impl Drop for Brush {
    fn drop(&mut self) {
        unsafe { GdipDeleteBrush(self.0) };
    }
}
/// Vertical gradient over the shape. Colors are ARGB.
fn gradient(r: Rect, first: u32, last: u32) -> Option<Brush> {
    let from = PointF {
        x: 0.,
        y: r.t as f32 - 1.,
    };
    let to = PointF {
        x: 0.,
        y: r.b as f32 + 1.,
    };
    let mut raw = null_mut();
    let ok = unsafe { GdipCreateLineBrush(&from, &to, first, last, 3, &mut raw) } == 0;
    (ok && !raw.is_null()).then_some(Brush(raw))
}

/// Diagonal reflected light over a bounded shape, never desktop readback.
fn diagonal(r: Rect, first: u32, last: u32) -> Option<Brush> {
    let from = PointF {
        x: r.l as f32 - 1.,
        y: r.t as f32 - 1.,
    };
    let to = PointF {
        x: r.r as f32 + 1.,
        y: r.b as f32 + 1.,
    };
    let mut raw = null_mut();
    let ok = unsafe { GdipCreateLineBrush(&from, &to, first, last, 3, &mut raw) } == 0;
    (ok && !raw.is_null()).then_some(Brush(raw))
}
/// COLORREF to opaque ARGB.
fn argb(c: u32) -> u32 {
    0xff00_0000 | ((c & 255) << 16) | (c & 0xff00) | ((c >> 16) & 255)
}
fn mix(a: u32, b: u32, part: u32) -> u32 {
    [16, 8, 0].into_iter().fold(0xff00_0000, |acc, shift| {
        let x = (a >> shift) & 255;
        let y = (b >> shift) & 255;
        acc | (((x * (100 - part) + y * part) / 100) << shift)
    })
}

/// A single flat antialiased shape.
pub(super) fn solid(dc: Raw, r: Rect, radius: f32, color: u32) -> bool {
    let c = argb(color);
    let (Some(g), Some(path), Some(brush)) = (
        Graphics::new(dc),
        round_path(r, 0., radius),
        gradient(r, c, c),
    ) else {
        return false;
    };
    unsafe { GdipFillPath(g.0, brush.0, path.0) == 0 }
}

/// Directional color wash without a perimeter stroke; quiet surfaces share the scene's rim.
pub(super) fn wash(dc: Raw, r: Rect, radius: f32, top: u32, foot: u32) -> bool {
    let (Some(graphics), Some(shape), Some(brush)) = (
        Graphics::new(dc),
        round_path(r, 0., radius),
        diagonal(r, mix(argb(top), 0xffff_ffff, 5), argb(foot)),
    ) else {
        return false;
    };
    if unsafe { GdipFillPath(graphics.0, brush.0, shape.0) } != 0 {
        return false;
    }
    // A hairline diffuse sheen on large content surfaces only; small controls
    // remain quiet so the layout does not revert to a stack of neon cards.
    if r.r - r.l >= 160 && r.b - r.t >= 60 {
        let y = r.t as f32 + 1.5;
        let points = [
            PointF {
                x: r.l as f32 + radius,
                y,
            },
            PointF {
                x: r.r as f32 - radius,
                y,
            },
        ];
        let mut pen = null_mut();
        if points[1].x > points[0].x && unsafe { GdipCreatePen1(0x12ff_ffff, 1., 2, &mut pen) } == 0
        {
            unsafe {
                GdipDrawLines(graphics.0, pen, points.as_ptr(), 2);
                GdipDeletePen(pen);
            }
        }
    }
    true
}

/// Use the identical material ramp when moving the shell and when resting.
/// The moving clip belongs to the layer; this fill does not introduce another rim.
fn panel_fill(r: Rect, radius: f32, color: u32, line: u32, px: f32) -> Option<Brush> {
    let (body, edge) = (argb(color), argb(line));
    let tall = (r.b - r.t) as f32 > 150. * px;
    let (top, foot) = if tall { (10, 18) } else { (8, 20) };
    // Light glass (Pure) needs a pale foot; dark glass keeps the deep one of the reference.
    let sum = (body >> 16 & 255) + (body >> 8 & 255) + (body & 255);
    let light = sum > 420;
    let foot = if light { foot / 3 } else { foot };
    let (shine, shade) = if light {
        (0xffff_ffff, 0xffb7_b3cf)
    } else {
        (mix(edge, 0xffff_ffff, 68), 0xff080a12)
    };
    if tall && !light && (18. * px..=24. * px).contains(&radius) {
        // A smoky neutral core, a visibly lit upper-left crown and a deep
        // graphite foot. Same gradient is used on the moving owned surface.
        diagonal(r, mix(body, edge, 20), mix(body, shade, 29))
    } else {
        gradient(r, mix(body, shine, top), mix(body, shade, foot))
    }
}
pub(super) fn moving_panel_body(
    dc: Raw,
    r: Rect,
    radius: f32,
    color: u32,
    line: u32,
    px: f32,
) -> bool {
    let (Some(g), Some(fill)) = (Graphics::new(dc), panel_fill(r, radius, color, line, px)) else {
        return false;
    };
    unsafe {
        GdipFillRectangle(
            g.0,
            fill.0,
            r.l as f32,
            r.t as f32,
            (r.r - r.l) as f32,
            (r.b - r.t) as f32,
        ) == 0
    }
}
/// Reference 03 body: lighter top, deeper foot, a lit lavender edge and a soft glow inside it.
pub(super) fn panel(dc: Raw, r: Rect, radius: f32, color: u32, line: u32, px: f32) -> bool {
    let (body, edge) = (argb(color), argb(line));
    let shade = if ((body >> 16) & 255) + ((body >> 8) & 255) + (body & 255) > 420 {
        0xffb7_b3cf
    } else {
        0xff080a12
    };
    // The first owned paint may be the first GDI+ use in this process.
    // Start GDI+ before creating paths or gradient brushes, including panel_fill.
    let Some(g) = Graphics::new(dc) else {
        return false;
    };
    let (Some(shape), Some(rim), Some(fill), Some(lit)) = (
        round_path(r, 0., radius),
        round_path(r, px / 2., radius),
        panel_fill(r, radius, color, line, px),
        gradient(r, mix(edge, 0xffff_ffff, 48), mix(edge, shade, 48)),
    ) else {
        return false;
    };
    if unsafe { GdipFillPath(g.0, fill.0, shape.0) } != 0 {
        return false;
    }
    let glow = edge & 0x00ff_ffff;
    // Restrained internal reflection, not a neon outline; two bounded layers.
    let halo = [(4., 0x0d, 2.6), (1.6, 0x13, 1.4)];
    for (width, alpha, inset) in halo {
        let mut pen = null_mut();
        if let Some(path) = round_path(r, inset * px, radius)
            && unsafe { GdipCreatePen1((alpha << 24) | glow, width * px, 2, &mut pen) } == 0
        {
            unsafe {
                GdipDrawPath(g.0, pen, path.0);
                GdipDeletePen(pen);
            }
        }
    }
    let mut pen = null_mut();
    if unsafe { GdipCreatePen2(lit.0, px, 2, &mut pen) } == 0 {
        unsafe {
            GdipDrawPath(g.0, pen, rim.0);
            GdipDeletePen(pen);
        }
    }
    // One short specular line under the upper edge.
    let y = r.t as f32 + 1.5 * px;
    let reach = radius.max(6. * px);
    let points = [
        PointF {
            x: r.l as f32 + reach,
            y,
        },
        PointF {
            x: r.r as f32 - reach,
            y,
        },
    ];
    let mut pen = null_mut();
    if points[1].x > points[0].x && unsafe { GdipCreatePen1(0x16ff_ffff, px, 2, &mut pen) } == 0 {
        unsafe {
            GdipDrawLines(g.0, pen, points.as_ptr(), 2);
            GdipDeletePen(pen);
        }
    }
    true
}

/// Localized, genuinely feathered ambient light painted on our own HDC.
/// The call takes an already-bounded interior ellipse and never samples a wallpaper.
pub(super) fn ambient(dc: Raw, r: Rect, color: u32, alpha: u32) {
    let w = (r.r - r.l) as f32;
    let h = (r.b - r.t) as f32;
    if w < 4. || h < 4. {
        return;
    }
    let Some(g) = Graphics::new(dc) else { return };
    let mut shape = null_mut();
    if unsafe { GdipCreatePath(0, &mut shape) } != 0 || shape.is_null() {
        return;
    }
    let shape = Path(shape);
    if unsafe { GdipAddPathEllipse(shape.0, r.l as f32, r.t as f32, w, h) } != 0 {
        return;
    }
    let mut brush = null_mut();
    if unsafe { GdipCreatePathGradientFromPath(shape.0, &mut brush) } != 0 || brush.is_null() {
        return;
    }
    let brush = Brush(brush);
    let tint = argb(color) & 0x00ff_ffff;
    let mut count = 1;
    if unsafe { GdipSetPathGradientCenterColor(brush.0, (alpha.min(255) << 24) | tint) } != 0
        || unsafe { GdipSetPathGradientSurroundColorsWithCount(brush.0, &tint, &mut count) } != 0
    {
        return;
    }
    unsafe { GdipFillPath(g.0, brush.0, shape.0) };
}

/// Tapered inner highlight on just the first part of a primary glass card.
pub(super) fn card_crown(dc: Raw, r: Rect, radius: f32, px: f32, color: u32, peak: u32) {
    if peak == 0 || r.r - r.l < 110 || r.b - r.t < 55 {
        return;
    }
    let Some(g) = Graphics::new(dc) else { return };
    let left = r.l as f32 + radius + 2. * px;
    let right = (left + (r.r - r.l) as f32 * 0.43).min(r.r as f32 - radius - 2. * px);
    if right - left < 24. * px {
        return;
    }
    let y = r.t as f32 + 2.5 * px;
    let points = [PointF { x: left, y }, PointF { x: right, y }];
    let tint = mix(argb(color), 0xffff_ffff, 48) & 0xffffff;
    for (width, alpha) in [(3., peak / 3), (1., peak)] {
        let mut raw = null_mut();
        if unsafe { GdipCreateLineBrush(&points[0], &points[1], tint, tint, 3, &mut raw) } != 0
            || raw.is_null()
        {
            continue;
        }
        let brush = Brush(raw);
        let colors = [
            tint,
            ((alpha / 2) << 24) | tint,
            (alpha << 24) | tint,
            ((alpha / 3) << 24) | tint,
            tint,
        ];
        let offsets = [0., 0.12, 0.28, 0.66, 1.];
        if unsafe { GdipSetLinePresetBlend(brush.0, colors.as_ptr(), offsets.as_ptr(), 5) } != 0 {
            continue;
        }
        let mut pen = null_mut();
        if unsafe { GdipCreatePen2(brush.0, width * px, 2, &mut pen) } == 0 {
            unsafe {
                GdipDrawLines(g.0, pen, points.as_ptr(), 2);
                GdipDeletePen(pen);
            }
        }
    }
}
/// A short specular reflection on the crown. No backdrop capture; it is an
/// emissive accent painted with the existing frame, not a live blur.
pub(super) fn reflection(dc: Raw, r: Rect, px: f32, phase: f32, color: u32) {
    let span = (r.r - r.l) as f32 - 44. * px;
    if span < 32. * px || r.b - r.t < 12 {
        return;
    }
    let Some(g) = Graphics::new(dc) else { return };
    let center = r.l as f32 + 22. * px + span * (0.08 + 0.84 * phase.clamp(0., 1.));
    let half = (span * 0.19).min(112. * px);
    let tint = argb(color) & 0x00ff_ffff;
    for (spread, width, alpha) in [(1., 11., 0x42u32), (0.85, 2.5, 0xa0)] {
        let y = r.t as f32 + 3. * px;
        let points = [
            PointF {
                x: center - half * spread,
                y,
            },
            PointF {
                x: center + half * spread,
                y,
            },
        ];
        let mut raw = null_mut();
        if unsafe { GdipCreateLineBrush(&points[0], &points[1], tint, tint, 3, &mut raw) } != 0
            || raw.is_null()
        {
            continue;
        }
        let brush = Brush(raw);
        let colors = [
            tint,
            ((alpha / 3) << 24) | tint,
            (alpha << 24) | tint,
            ((alpha / 3) << 24) | tint,
            tint,
        ];
        let positions = [0., 0.2, 0.5, 0.8, 1.];
        if unsafe { GdipSetLinePresetBlend(brush.0, colors.as_ptr(), positions.as_ptr(), 5) } != 0 {
            continue;
        }
        let mut pen = null_mut();
        if unsafe { GdipCreatePen2(brush.0, width * px, 2, &mut pen) } == 0 {
            unsafe {
                GdipDrawLines(g.0, pen, points.as_ptr(), 2);
                GdipDeletePen(pen);
            }
        }
    }
}

/// Rounded antialiased polylines for the existing icon geometry.
pub(super) fn lines(dc: Raw, paths: &[Vec<PointF>], width: f32, color: u32) -> bool {
    let Some(g) = Graphics::new(dc) else {
        return false;
    };
    let mut pen = null_mut();
    if unsafe { GdipCreatePen1(argb(color), width, 2, &mut pen) } != 0 {
        return false;
    }
    unsafe {
        GdipSetPenLineCap197819(pen, 2, 2, 2);
        GdipSetPenLineJoin(pen, 2);
    }
    let ok = paths
        .iter()
        .all(|p| unsafe { GdipDrawLines(g.0, pen, p.as_ptr(), p.len() as i32) } == 0);
    unsafe { GdipDeletePen(pen) };
    ok
}

/// A filled antialiased polygon: transport symbols and the solid Home sign.
pub(super) fn polygon(dc: Raw, points: &[PointF], color: u32) -> bool {
    let c = argb(color);
    let span = Rect {
        l: 0,
        t: 0,
        r: 1,
        b: 4096,
    };
    let (Some(g), Some(brush)) = (Graphics::new(dc), gradient(span, c, c)) else {
        return false;
    };
    unsafe { GdipFillPolygon(g.0, brush.0, points.as_ptr(), points.len() as i32, 0) == 0 }
}
/// A circle outline with a soft inner and outer falloff.
#[cfg(feature = "gsmtc-media")]
pub(super) fn ring(dc: Raw, r: Rect, width: f32, color: u32) -> bool {
    let Some(g) = Graphics::new(dc) else {
        return false;
    };
    let radius = (r.r - r.l) as f32 / 2.;
    let glow = argb(color) & 0x00ff_ffff;
    let mut ok = true;
    for (scale, alpha) in [(3.4, 0x1c_u32), (2.2, 0x38), (1., 0xff)] {
        let mut pen = null_mut();
        ok &= round_path(r, width * 1.7, radius).is_some_and(|path| unsafe {
            GdipCreatePen1((alpha << 24) | glow, width * scale, 2, &mut pen) == 0 && {
                let drawn = GdipDrawPath(g.0, pen, path.0) == 0;
                GdipDeletePen(pen);
                drawn
            }
        });
    }
    ok
}
fn words(bytes: &[u8]) -> Vec<u32> {
    bytes
        .as_chunks::<4>()
        .0
        .iter()
        .map(|p| u32::from_le_bytes(*p))
        .collect()
}
pub(super) fn picture(dc: Raw, pixels: &[u32], side: i32, x: i32, y: i32, size: i32) -> bool {
    picture_format(dc, pixels, side, x, y, size, 0x0026_200a)
}
pub(super) fn game_tile(dc: Raw, pixels: &[u32; 400], x: i32, y: i32, size: i32) -> bool {
    picture_format(dc, pixels, 20, x, y, size, 0x000e_200b) // GDI+ PixelFormat32bppPARGB.
}
fn picture_format(
    dc: Raw,
    pixels: &[u32],
    side: i32,
    x: i32,
    y: i32,
    size: i32,
    format: i32,
) -> bool {
    let Some(g) = Graphics::new(dc) else {
        return false;
    };
    let mut bitmap = null_mut();
    if pixels.len() != (side * side) as usize
        || unsafe {
            GdipCreateBitmapFromScan0(
                side,
                side,
                side * 4,
                format,
                pixels.as_ptr().cast(),
                &mut bitmap,
            )
        } != 0
    {
        return false;
    }
    unsafe {
        GdipSetInterpolationMode(g.0, 7);
        let ok = GdipDrawImageRectI(g.0, bitmap, x, y, size, size) == 0;
        GdipDisposeImage(bitmap);
        ok
    }
}
fn portrait_pixels() -> &'static [u32] {
    static PIXELS: OnceLock<Vec<u32>> = OnceLock::new();
    PIXELS.get_or_init(|| {
        words(include_bytes!(
            "../../../assets/aurora-portrait-256x336.bgra"
        ))
    })
}
/// The existing approved 900×1180 Aurora portrait, downsampled offline.
pub(super) fn portrait(dc: Raw, x: i32, y: i32, width: i32, height: i32) -> bool {
    let pixels = portrait_pixels();
    let Some(g) = Graphics::new(dc) else {
        return false;
    };
    let mut bitmap = null_mut();
    if pixels.len() != 256 * 336
        || unsafe {
            GdipCreateBitmapFromScan0(
                256,
                336,
                256 * 4,
                0x0026_200a,
                pixels.as_ptr().cast(),
                &mut bitmap,
            )
        } != 0
    {
        return false;
    }
    unsafe {
        GdipSetInterpolationMode(g.0, 7);
        let ok = GdipDrawImageRectI(g.0, bitmap, x, y, width, height) == 0;
        GdipDisposeImage(bitmap);
        ok
    }
}
#[cfg(test)]
pub(super) fn fixture_app_mark(dc: Raw, telegram: bool, x: i32, y: i32, size: i32) -> bool {
    static DISCORD: OnceLock<Vec<u32>> = OnceLock::new();
    static TELEGRAM: OnceLock<Vec<u32>> = OnceLock::new();
    let pixels = if telegram {
        TELEGRAM.get_or_init(|| {
            words(include_bytes!(
                "../../../assets/island3-fixtures/telegram-64.bgra"
            ))
        })
    } else {
        DISCORD.get_or_init(|| {
            words(include_bytes!(
                "../../../assets/island3-fixtures/discord-64.bgra"
            ))
        })
    };
    picture(dc, pixels, 64, x, y, size)
}

/// The approved ribbon mark, exported from Signature_Premium.png as 64x64 straight BGRA.
pub(super) fn mark(dc: Raw, x: i32, y: i32, size: i32) -> bool {
    static PIXELS: OnceLock<Vec<u32>> = OnceLock::new();
    let pixels =
        PIXELS.get_or_init(|| words(include_bytes!("../../../assets/nexora-mark-64.bgra")));
    picture(dc, pixels, 64, x, y, size)
}
fn avatar_pixels() -> &'static [u32] {
    static PIXELS: OnceLock<Vec<u32>> = OnceLock::new();
    PIXELS.get_or_init(|| words(include_bytes!("../../../assets/aurora-avatar-176.bgra")))
}
/// The approved Aurora portrait in its ring, 176x176 straight BGRA with a baked soft glow.
pub(super) fn avatar(dc: Raw, x: i32, y: i32, size: i32) -> bool {
    picture(dc, avatar_pixels(), 176, x, y, size)
}
/// Only an immutable public source image, never a scaled or composited frame.
/// The backing bytes are process-lifetime embedded assets. One handle is
/// owned by the tray's Data during Aurora motion and disposed at either
/// endpoint, page/visibility loss or Data drop. The native draw has exactly
/// the same interpolation/pixel-offset modes as the original render.
pub(super) struct AuroraMotionArt {
    image: Raw,
    portrait: bool,
}
impl Drop for AuroraMotionArt {
    fn drop(&mut self) {
        unsafe {
            GdipDisposeImage(self.image);
        }
    }
}
impl AuroraMotionArt {
    fn new(portrait: bool) -> Option<Self> {
        let (pixels, w, h) = if portrait {
            (portrait_pixels(), 256, 336)
        } else {
            (avatar_pixels(), 176, 176)
        };
        if pixels.len() != (w * h) as usize {
            return None;
        }
        let mut image = null_mut();
        let status = unsafe {
            GdipCreateBitmapFromScan0(w, h, w * 4, 0x0026_200a, pixels.as_ptr().cast(), &mut image)
        };
        if status != 0 || image.is_null() {
            if !image.is_null() {
                unsafe {
                    GdipDisposeImage(image);
                }
            }
            return None;
        }
        Some(Self { image, portrait })
    }
    fn draw(&self, g: &Graphics, r: Rect) -> bool {
        unsafe {
            GdipSetInterpolationMode(g.0, 7);
            GdipDrawImageRectI(g.0, self.image, r.l, r.t, r.r - r.l, r.b - r.t) == 0
        }
    }
}
pub(super) fn moving_aurora(d: &super::Data, dc: Raw, portrait: bool, r: Rect) -> bool {
    let Some(g) = Graphics::new(dc) else {
        return false;
    };
    // Never hold a slot borrow across native rendering. Failed bitmap creation
    // or draw uses the caller's original uncached path and clears this slot.
    let Some(art) = d
        .aurora_motion_art
        .borrow_mut()
        .take()
        .filter(|a| a.portrait == portrait)
        .or_else(|| AuroraMotionArt::new(portrait))
    else {
        return false;
    };
    let ok = art.draw(&g, r);
    if ok
        && d.page.get() == super::scene::Page::Aurora
        && d.frame.get().is_some_and(|f| f.morph)
        && !d.suppressed.get()
        && !d.region_failed.get()
        && !d.private_pixel_surface()
    {
        let mut slot = d.aurora_motion_art.borrow_mut();
        if slot.is_none() {
            *slot = Some(art);
        }
    }
    ok
}

#[cfg(test)]
#[test]
fn moving_aurora_source_reuse_preserves_native_interpolation_bytes() {
    let dib = super::paint::PaintTestDib::new(280, 340);
    for portrait in [false, true] {
        let g = Graphics::new(dib.dc).unwrap();
        let art = AuroraMotionArt::new(portrait).unwrap();
        drop(g);
        for (x, y, w, h, body) in [
            (7, 14, 92, 122, 0x0018_1820),
            (24, 17, 206, 272, 0x0023_2938),
            (52, 41, 136, 180, 0x00a0_a0b0),
            (24, 17, 206, 272, 0x0011_121a),
        ] {
            let h = if portrait { h } else { w };
            let r = super::scene::rect(x, y, x + w, y + h);
            dib.reset(body);
            assert!(if portrait {
                super::glass::portrait(dib.dc, x, y, w, h)
            } else {
                avatar(dib.dc, x, y, w)
            });
            let original = dib.snapshot();
            dib.reset(body);
            let g = Graphics::new(dib.dc).unwrap();
            assert!(art.draw(&g, r));
            drop(g);
            assert_eq!(
                dib.snapshot(),
                original,
                "immutable source reuse changed native raster: {portrait} {w}x{h}"
            );
        }
    }
}

// Test-only forensic isolation of the rejected V318 H experiment. This
// compiles against exact G/restored production; it does not enable clipping.
#[cfg(test)]
mod rejected_aurora_clip_diagnostic {
    use super::*;
    #[link(name = "gdiplus")]
    unsafe extern "system" {
        fn GdipSetClipRectI(
            graphics: Raw,
            x: i32,
            y: i32,
            width: i32,
            height: i32,
            combine: i32,
        ) -> i32;
    }
    fn graphics(dc: Raw, clip: Option<Rect>, primitive: Rect) -> Graphics {
        let g = Graphics::new(dc).expect("owned DIB graphics");
        if let Some(c) = clip.filter(|c| {
            primitive.l < c.l || primitive.t < c.t || primitive.r > c.r || primitive.b > c.b
        }) {
            assert_eq!(
                unsafe { GdipSetClipRectI(g.0, c.l, c.t, c.r - c.l, c.b - c.t, 1) },
                0,
                "native clip refused"
            );
        }
        g
    }
    // Test replica of the original ambient primitive. The unclipped replica
    // MUST match the actual original ambient() byte-for-byte before any clip
    // result counts, preventing a test-renderer discrepancy from masquerading
    // as a clipping defect.
    fn ambient_probe(dc: Raw, r: Rect, color: u32, alpha: u32, clip: Option<Rect>) {
        let g = graphics(dc, clip, r);
        let mut shape = null_mut();
        assert_eq!(unsafe { GdipCreatePath(0, &mut shape) }, 0);
        assert!(!shape.is_null());
        let shape = Path(shape);
        assert_eq!(
            unsafe {
                GdipAddPathEllipse(
                    shape.0,
                    r.l as f32,
                    r.t as f32,
                    (r.r - r.l) as f32,
                    (r.b - r.t) as f32,
                )
            },
            0
        );
        let mut brush = null_mut();
        assert_eq!(
            unsafe { GdipCreatePathGradientFromPath(shape.0, &mut brush) },
            0
        );
        assert!(!brush.is_null());
        let brush = Brush(brush);
        let tint = argb(color) & 0x00ff_ffff;
        let mut count = 1;
        assert_eq!(
            unsafe { GdipSetPathGradientCenterColor(brush.0, (alpha.min(255) << 24) | tint) },
            0
        );
        assert_eq!(
            unsafe { GdipSetPathGradientSurroundColorsWithCount(brush.0, &tint, &mut count) },
            0
        );
        assert_eq!(unsafe { GdipFillPath(g.0, brush.0, shape.0) }, 0);
    }
    #[derive(Default)]
    struct Delta {
        retained: usize,
        rgb: usize,
        alpha: usize,
        discarded: usize,
        first: Option<(i32, i32, u32, u32)>,
    }
    fn compare(old: &[u32], new: &[u32], w: i32, h: i32, area: Rect) -> Delta {
        assert_eq!(old.len(), (w * h) as usize);
        assert_eq!(new.len(), old.len());
        let mut d = Delta::default();
        for (i, (&a, &b)) in old.iter().zip(new).enumerate() {
            if a == b {
                continue;
            }
            let x = i as i32 % w;
            let y = i as i32 / w;
            if x >= area.l && x < area.r && y >= area.t && y < area.b {
                d.retained += 1;
                d.rgb += usize::from(a & 0x00ff_ffff != b & 0x00ff_ffff);
                d.alpha += usize::from(a >> 24 != b >> 24);
                if d.first.is_none() {
                    d.first = Some((x, y, a, b));
                }
            } else {
                d.discarded += 1;
            }
        }
        d
    }
    #[test]
    #[ignore = "explicit native owned-DIB diagnostic of rejected GDI+ clip; not a parity approval"]
    fn isolate_rejected_clip() {
        let rect = super::super::scene::rect;
        let names = [
            "broad-a",
            "broad-b",
            "local-a",
            "local-b",
            "ambient-stack",
            "art-only",
            "art-on-original-ambient",
            "all",
        ];
        let mut total = [(0usize, 0usize, 0usize, 0usize, 0usize, 0usize); 8];
        println!(
            "NX318_REJECTED_CLIP_DIAGNOSTIC_BEGIN cases=30 components=8 result=FORENSIC_ONLY production_clip=OFF"
        );
        for dpi in [96, 120, 144, 168, 192] {
            let px = |x: i32| (x * dpi + 48) / 96;
            let r = |l, t, right, bottom| rect(px(l), px(t), px(right), px(bottom));
            let (w, h) = (px(640), px(440));
            let dib = super::super::paint::PaintTestDib::new(w, h);
            let g = Graphics::new(dib.dc).unwrap();
            let portrait_art = AuroraMotionArt::new(true).unwrap();
            let avatar_art = AuroraMotionArt::new(false).unwrap();
            drop(g);
            for (id, (area, art, portrait, body)) in [
                (r(70, 0, 260, 135), r(18, 65, 224, 337), true, 0x0011_121a),
                (r(0, 12, 175, 252), r(52, 90, 258, 362), true, 0x0031_2945),
                (r(160, 0, 340, 380), r(48, 66, 254, 338), true, 0x0023_2938),
                (r(60, 0, 240, 180), r(115, 94, 239, 218), false, 0x0021_172c),
                (
                    r(80, 0, 510, 400),
                    r(155, 102, 279, 226),
                    false,
                    0x00a0_a0b0,
                ),
                (r(0, 0, 640, 440), r(18, 112, 224, 384), true, 0x0018_1820),
            ]
            .into_iter()
            .enumerate()
            {
                let clip = rect(area.l - 2, area.t - 2, area.r + 2, area.b + 2);
                let bitmap = if portrait { &portrait_art } else { &avatar_art };
                let ellipses = [
                    (r(2, 2, 480, 264), 0x008a_bdff, 120),
                    (r(256, 126, 638, 437), 0x00ff_af6a, 94),
                    (r(18, 94, 286, 323), 0x00ff_8abd, 155),
                    (r(56, 162, 326, 380), 0x00ff_af6a, 96),
                ];
                let ambient_stack = |probe: bool, c: Option<Rect>| {
                    for (bounds, color, alpha) in ellipses {
                        if probe {
                            ambient_probe(dib.dc, bounds, color, alpha, c);
                        } else {
                            ambient(dib.dc, bounds, color, alpha);
                        }
                    }
                };
                let draw_art = |c| {
                    let g = graphics(dib.dc, c, art);
                    assert!(bitmap.draw(&g, art));
                };
                for (i, name) in names.into_iter().enumerate() {
                    dib.reset(body);
                    if i < 4 {
                        let (bounds, color, alpha) = ellipses[i];
                        ambient(dib.dc, bounds, color, alpha);
                    } else {
                        if matches!(i, 4 | 6 | 7) {
                            ambient_stack(false, None);
                        }
                        if i >= 5 {
                            draw_art(None);
                        }
                    }
                    let expected = dib.snapshot();
                    // Independently validate the unmodified native probe path
                    // before measuring the clipped variant against it.
                    dib.reset(body);
                    if i < 4 {
                        let (bounds, color, alpha) = ellipses[i];
                        ambient_probe(dib.dc, bounds, color, alpha, None);
                    } else {
                        if matches!(i, 4 | 6 | 7) {
                            ambient_stack(true, None);
                        }
                        if i >= 5 {
                            draw_art(None);
                        }
                    }
                    assert_eq!(
                        dib.snapshot(),
                        expected,
                        "unclipped forensic probe changed original raster {dpi} {id} {name}"
                    );
                    dib.reset(body);
                    if i < 4 {
                        let (bounds, color, alpha) = ellipses[i];
                        ambient_probe(dib.dc, bounds, color, alpha, Some(clip));
                    } else {
                        if matches!(i, 4 | 7) {
                            ambient_stack(true, Some(clip));
                        }
                        if i == 6 {
                            ambient_stack(false, None);
                        }
                        if i >= 5 {
                            draw_art(Some(clip));
                        }
                    }
                    let d = compare(&expected, &dib.snapshot(), w, h, area);
                    let first = d.first.map_or("-".to_owned(), |(x, y, a, b)| {
                        format!("{x}:{y}:{a:08x}:{b:08x}")
                    });
                    println!(
                        "NX318_CLIP_COMPONENT dpi={dpi} case={id} portrait={} component={name} retained={} rgb={} alpha={} discarded={} first={first}",
                        u8::from(portrait),
                        d.retained,
                        d.rgb,
                        d.alpha,
                        d.discarded
                    );
                    let t = &mut total[i];
                    t.0 += 1;
                    t.1 += usize::from(d.retained > 0);
                    t.2 += d.retained;
                    t.3 += d.rgb;
                    t.4 += d.alpha;
                    t.5 += d.discarded;
                }
            }
        }
        for (name, (cases, failed, retained, rgb, alpha, discarded)) in names.into_iter().zip(total)
        {
            assert_eq!(cases, 30);
            println!(
                "NX318_CLIP_SUMMARY component={name} cases={cases} mismatch_cases={failed} retained={retained} rgb={rgb} alpha={alpha} discarded={discarded} parity={}",
                if failed > 0 {
                    "FAIL"
                } else {
                    "BYTE_EXACT_DIAGNOSTIC_ONLY"
                }
            );
        }
        let failed = total.iter().filter(|v| v.1 > 0).count();
        println!(
            "NX318_REJECTED_CLIP_DIAGNOSTIC_END components=8 comparisons=240 mismatch_components={failed} status=FORENSIC_ONLY production_clip=OFF"
        );
    }
}

/// A continuous clockwise rounded contour parameterized by real arc length; phase is not reset
/// when the body changes geometry. Subdivide corners independently of straight edges.
fn contour_points(r: Rect, radius: f32, inset: f32) -> Vec<(PointF, f32)> {
    let l = r.l as f32 + inset;
    let t = r.t as f32 + inset;
    let right = r.r as f32 - inset;
    let b = r.b as f32 - inset;
    if right <= l || b <= t {
        return Vec::new();
    }
    let a = (radius - inset)
        .max(0.5)
        .min((right - l) / 2.)
        .min((b - t) / 2.);
    let (x, y) = ((right - l - 2. * a).max(0.), (b - t - 2. * a).max(0.));
    let arc = a * std::f32::consts::FRAC_PI_2;
    let total = 2. * (x + y) + 4. * arc;
    let mut points = Vec::with_capacity(97);
    let mut len = 0.;
    let point = |x, y| PointF { x, y };
    let mut add = |p: PointF, distance: f32| points.push((p, (distance / total).clamp(0., 1.)));
    add(point(l + a, t), 0.);
    for (from, to, cx, cy, start, dist) in [
        (
            point(l + a, t),
            point(right - a, t),
            right - a,
            t + a,
            -90.,
            x,
        ),
        (
            point(right, t + a),
            point(right, b - a),
            right - a,
            b - a,
            0.,
            y,
        ),
        (point(right - a, b), point(l + a, b), l + a, b - a, 90., x),
        (point(l, b - a), point(l, t + a), l + a, t + a, 180., y),
    ] {
        let steps = (dist / total * 64.).ceil().max(1.) as u32;
        for i in 1..=steps {
            let f = i as f32 / steps as f32;
            add(
                point(from.x + (to.x - from.x) * f, from.y + (to.y - from.y) * f),
                len + dist * f,
            );
        }
        len += dist;
        for i in 1..=8 {
            let f = i as f32 / 8.;
            let angle = (start + 90. * f).to_radians();
            add(
                point(cx + a * angle.cos(), cy + a * angle.sin()),
                len + arc * f,
            );
        }
        len += arc;
    }
    points
}
// Only merge strictly collinear, same-direction runs; curved corner samples
// retain their existing antialiased flat-cap stroke path and normalized phase.
fn straight_axis(a: PointF, b: PointF) -> i8 {
    let dx = b.x - a.x;
    let dy = b.y - a.y;
    if dy.abs() < 0.001 && dx.abs() > 0.001 {
        if dx > 0. { 1 } else { -1 }
    } else if dx.abs() < 0.001 && dy.abs() > 0.001 {
        if dy > 0. { 2 } else { -2 }
    } else {
        0
    }
}
fn straight_end(path: &[(PointF, f32)], start: usize) -> usize {
    let first = straight_axis(path[start].0, path[start + 1].0);
    let mut end = start + 1;
    if first != 0 {
        while end + 1 < path.len() && straight_axis(path[end].0, path[end + 1].0) == first {
            end += 1;
        }
    }
    end
}
fn contour_color(
    behavior: super::behavior::Behavior,
    at: f32,
    phase: f32,
    album: Option<u32>,
    strength: f32,
    p: f32,
) -> u32 {
    let (rgb, opacity) = behavior.color_context(at.rem_euclid(1.), phase, album);
    let hue = if strength >= 1. {
        mix(0xff00_0000 | rgb, 0xffff_ffff, (p * 10.) as u32) & 0x00ff_ffff
    } else {
        rgb
    };
    ((opacity as f32 * strength).round() as u32) << 24 | hue
}
// A native preset-blend line is the same bounded path, with interpolation
// between existing contour samples rather than a solid color per segment.
// Keeping the existing corner path and optical layers avoids new geometry,
// surfaces or timers. One stroke for an entire collinear side replaces
// many solid strokes; if GDI+ cannot create the brush, use the old path.
fn softened_straight(
    graphics: &Graphics,
    run: &[(PointF, f32)],
    stroke: f32,
    color: impl Fn(f32) -> u32,
) -> bool {
    let (first, a) = run[0];
    let (last, b) = run[run.len() - 1];
    if b <= a || straight_axis(first, last) == 0 || run.len() < 4 || run.len() > 97 {
        return false;
    }
    let mut colors = [0u32; 97];
    let mut stops = [0f32; 97];
    for (i, &(_, at)) in run.iter().enumerate() {
        colors[i] = color(at);
        stops[i] = ((at - a) / (b - a)).clamp(0., 1.);
    }
    stops[0] = 0.;
    stops[run.len() - 1] = 1.;
    if !stops[..run.len()].windows(2).all(|p| p[0] < p[1]) {
        return false;
    }
    let mut raw = null_mut();
    if unsafe { GdipCreateLineBrush(&first, &last, colors[0], colors[run.len() - 1], 3, &mut raw) }
        != 0
        || raw.is_null()
    {
        return false;
    }
    let brush = Brush(raw);
    if unsafe { GdipSetLinePresetBlend(brush.0, colors.as_ptr(), stops.as_ptr(), run.len() as i32) }
        != 0
    {
        return false;
    }
    let mut pen = null_mut();
    if unsafe { GdipCreatePen2(brush.0, stroke, 2, &mut pen) } != 0 || pen.is_null() {
        return false;
    }
    let line = [first, last];
    unsafe {
        GdipSetPenLineCap197819(pen, 0, 0, 0);
        GdipSetPenLineJoin(pen, 2);
        let ok = GdipDrawLines(graphics.0, pen, line.as_ptr(), 2) == 0;
        GdipDeletePen(pen);
        ok
    }
}
// Stable path origin is the upper-left horizontal tangent in both shapes.
// Its physical position moves with geometry but its cyclic coordinate is 0.
// Never rotate the normalized color field separately during the morph.
/// A bounded segmented path uses exactly the same geometry and phase in each optical layer.
#[allow(clippy::too_many_arguments)]
pub(super) fn contour(
    dc: Raw,
    r: Rect,
    radius: f32,
    px: f32,
    behavior: super::behavior::Behavior,
    phase: f32,
    progress: f32,
    inner: u32,
    album: Option<u32>,
) {
    let Some(graphics) = Graphics::new(dc) else {
        return;
    };
    let width = behavior.thickness as f32 * px;
    let p = progress.clamp(0., 1.);
    let inset = (width / 2. + px).max(1.);
    let points = contour_points(r, radius, inset);
    if points.len() < 2 {
        return;
    }
    // Widen the soft spill within the existing rounded mask; do not create a
    // second window or make the transparent click-through gap visible.
    let inner_inset = inset + 5. * p * px;
    let inner_points = if p > 0. && (inner != 0 || behavior.glow != 0) {
        contour_points(r, radius, inner_inset)
    } else {
        Vec::new()
    };
    #[cfg(all(test, feature = "gsmtc-media"))]
    super::liquid_qa::rim_sample(r, radius, inset, behavior, phase, p, album);
    // Keep approved compact optics and extend only the growing body. The
    // broad 14-DIP maximum spill sits INSIDE the existing rounded clip and
    // bounded border cache band; translucent falloff, sharp independent core.
    let layers = [
        (
            &inner_points,
            inner_inset,
            width + 14. * p * px,
            p * behavior.glow as f32 / 100. * 0.30,
        ),
        (
            &inner_points,
            inner_inset,
            width + 8. * p * px,
            p * inner as f32 / 100. * 0.26,
        ),
        (
            &points,
            inset,
            width + (3. + 3. * p) * px,
            behavior.glow as f32 / 100. * (0.24 + 0.23 * p),
        ),
        (&points, inset, width + 0.5 * p * px, 1.),
    ];
    for (path, layer_inset, stroke, strength) in layers {
        if strength <= 0. || path.len() < 2 {
            continue;
        }
        let mut pen = null_mut();
        if unsafe { GdipCreatePen1(0xff00_0000, stroke, 2, &mut pen) } != 0 || pen.is_null() {
            continue;
        }
        // Flat segment caps avoid alpha accumulation at every sampled vertex.
        // Static can use one closed native stroke, with no joins between samples.
        unsafe {
            GdipSetPenLineCap197819(pen, 0, 0, 0);
            GdipSetPenLineJoin(pen, 2);
        }
        if behavior.border == 13 {
            let (rgb, opacity) = behavior.color_context(0., phase, album);
            let color = ((opacity as f32 * strength).round() as u32) << 24 | rgb;
            if let Some(outline) = round_path(r, layer_inset, radius) {
                unsafe {
                    if GdipSetPenColor(pen, color) == 0 {
                        GdipDrawPath(graphics.0, pen, outline.0);
                    }
                }
            }
            unsafe {
                GdipDeletePen(pen);
            }
            continue;
        }
        // Every layer retains the same normalized start and direction,
        // regardless of morph progress and absolute perimeter length.
        let color_at = |at| contour_color(behavior, at, phase, album, strength, p);
        let mut i = 0;
        while i + 1 < path.len() {
            // Mode 09 keeps the V316 solid-segment path; repeated hosted
            // cost increases outweigh speculative optical gain. Mode 08 alone
            // keeps the independently reviewed softened straight runs.
            if behavior.border == 8 {
                let end = straight_end(path, i);
                if end >= i + 3 {
                    if softened_straight(&graphics, &path[i..=end], stroke, color_at) {
                        i = end;
                        continue;
                    }
                    // No repeated brush attempts on this side if unsupported.
                    for edge in path[i..=end].windows(2) {
                        let color = color_at((edge[0].1 + edge[1].1) * 0.5);
                        let segment = [edge[0].0, edge[1].0];
                        unsafe {
                            if GdipSetPenColor(pen, color) == 0 {
                                GdipDrawLines(graphics.0, pen, segment.as_ptr(), 2);
                            }
                        }
                    }
                    i = end;
                    continue;
                }
            }
            let edge = &path[i..i + 2];
            let color = color_at((edge[0].1 + edge[1].1) * 0.5);
            let segment = [edge[0].0, edge[1].0];
            unsafe {
                if GdipSetPenColor(pen, color) == 0 {
                    GdipDrawLines(graphics.0, pen, segment.as_ptr(), 2);
                }
            }
            i += 1;
        }
        unsafe {
            GdipDeletePen(pen);
        }
    }
}
#[cfg(test)]
#[test]
fn comet_gradient_groups_only_straight_sides() {
    for (w, h) in [(232, 40), (640, 552), (850, 408), (340, 132), (40, 40)] {
        let path = contour_points(super::scene::rect(0, 0, w, h), 20., 2.);
        let mut i = 0;
        let mut runs = 0;
        let mut covered = 0;
        while i + 1 < path.len() {
            let end = straight_end(&path, i);
            assert!(end > i && end < path.len());
            if end >= i + 3 {
                runs += 1;
                let axis = straight_axis(path[i].0, path[i + 1].0);
                assert_ne!(axis, 0);
                assert!(
                    path[i..=end]
                        .windows(2)
                        .all(|edge| straight_axis(edge[0].0, edge[1].0) == axis
                            && edge[1].1 > edge[0].1)
                );
            }
            covered += end - i;
            i = end;
        }
        assert_eq!(covered, path.len() - 1);
        assert!(runs <= 4);
        if w >= 640 {
            assert_eq!(runs, 4);
        }
    }
}
#[cfg(test)]
#[test]
fn contour_geometry_closes_without_corner_gaps() {
    for (w, h) in [(232, 40), (850, 408), (380, 70), (340, 132)] {
        let p = contour_points(super::scene::rect(0, 0, w, h), 20., 2.);
        assert!((p.first().unwrap().0.x - p.last().unwrap().0.x).abs() < 0.01);
        assert!((p.first().unwrap().0.y - p.last().unwrap().0.y).abs() < 0.01);
        assert!(p.windows(2).all(|p| p[0].1 <= p[1].1));
        assert!(p.iter().all(|(p, _)| p.x >= 1.99
            && p.y >= 1.99
            && p.x <= w as f32 - 1.99
            && p.y <= h as f32 - 1.99));
        assert_eq!(p.first().unwrap().1, 0.);
        let tangent = 20f32.min(h as f32 / 2.);
        assert!((p[0].0.x - tangent).abs() < 0.01 && (p[0].0.y - 2.).abs() < 0.01);
        assert!((p.last().unwrap().1 - 1.).abs() < 0.001);
    }
}
pub(super) fn rim(dc: Raw, r: Rect, radius: f32, px: f32, color: u32) {
    if let (Some(g), Some(path)) = (Graphics::new(dc), round_path(r, px / 2., radius)) {
        let mut pen = null_mut();
        unsafe {
            if GdipCreatePen1((argb(color) & 0xffffff) | 0x60000000, px, 2, &mut pen) == 0 {
                GdipDrawPath(g.0, pen, path.0);
                GdipDeletePen(pen);
            }
        }
    }
}
