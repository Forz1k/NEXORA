//! A single optional GSMTC thumbnail: copied once into bounded memory, decoded with the OS
//! PNG/JPEG codec only. No filenames, URLs, directories, disk cache or audio API.
use super::{AsyncStatus, IAsyncOperation, RuntimeType};
use std::{
    thread,
    time::{Duration, Instant},
};
use windows::{
    Graphics::Imaging::{
        BitmapAlphaMode, BitmapDecoder, BitmapPixelFormat, BitmapTransform, ColorManagementMode,
        ExifOrientationMode,
    },
    Storage::Streams::{
        DataReader, DataWriter, IRandomAccessStreamReference, InMemoryRandomAccessStream,
    },
    core::Interface,
};

pub(super) const SIDE: usize = 128;
const MAX_BYTES: u64 = 1024 * 1024;
const MAX_DIM: u32 = 2048;
struct Budget<'a> {
    expires: Instant,
    live: &'a dyn Fn() -> bool,
}
impl Budget<'_> {
    fn current(&self) -> bool {
        (self.live)() && Instant::now() < self.expires
    }
    fn wait<T: RuntimeType + 'static>(&self, op: IAsyncOperation<T>) -> Option<T> {
        loop {
            if !self.current() {
                let _ = op.Cancel();
                return None;
            }
            match op.Status().ok()? {
                AsyncStatus::Completed => {
                    let result = op.GetResults().ok();
                    let _ = op.Close();
                    return result.filter(|_| self.current());
                }
                AsyncStatus::Started => thread::sleep(Duration::from_millis(5)),
                _ => {
                    let _ = op.Close();
                    return None;
                }
            }
        }
    }
}
pub(crate) struct Art {
    pixels: Box<[u32]>,
    pub(crate) tint: u32,
}
impl Art {
    pub(crate) fn draw(&self, dc: super::Raw, x: i32, y: i32, size: i32) -> bool {
        size > 0 && super::super::glass::picture(dc, &self.pixels, SIDE as i32, x, y, size)
    }
}
fn dims_ok(w: u32, h: u32) -> bool {
    (1..=MAX_DIM).contains(&w) && (1..=MAX_DIM).contains(&h) && w.max(h) <= w.min(h) * 8
}
fn thumbnail_dimensions(buf: &[u8]) -> Option<(bool, u32, u32)> {
    if buf.starts_with(b"\x89PNG\r\n\x1a\n\x00\x00\x00\x0dIHDR") {
        let w = u32::from_be_bytes(buf.get(16..20)?.try_into().ok()?);
        let h = u32::from_be_bytes(buf.get(20..24)?.try_into().ok()?);
        return dims_ok(w, h).then_some((true, w, h));
    }
    if !buf.starts_with(&[0xff, 0xd8]) {
        return None;
    }
    let mut at = 2;
    while buf.get(at) == Some(&0xff) {
        while buf.get(at) == Some(&0xff) {
            at += 1;
        }
        let code = *buf.get(at)?;
        at += 1;
        if matches!(code, 0x00 | 0x01 | 0xd0..=0xda) {
            return None;
        }
        let n = u16::from_be_bytes(buf.get(at..at + 2)?.try_into().ok()?) as usize;
        if n < 2 || n > buf.len() - at {
            return None;
        }
        if matches!(code, 0xc0 | 0xc2) {
            if n < 8 || buf[at + 2] != 8 {
                return None;
            }
            let h = u16::from_be_bytes([buf[at + 3], buf[at + 4]]) as u32;
            let w = u16::from_be_bytes([buf[at + 5], buf[at + 6]]) as u32;
            return dims_ok(w, h).then_some((false, w, h));
        }
        at += n;
    }
    None
}
fn from_pixels(raw: &[u8], w: usize, h: usize) -> Option<Art> {
    if w == 0 || h == 0 || w > SIDE || h > SIDE || raw.len() != 4 * w * h {
        return None;
    }
    // Pick a dominant opaque colour bin, not the average of opposing colours.
    let mut bins = [[0u32; 4]; 64];
    for p in raw.as_chunks::<4>().0.iter().filter(|p| p[3] > 128) {
        let (r, g, b) = (p[2] as u32, p[1] as u32, p[0] as u32);
        let bucket = (((r >> 6) << 4) | ((g >> 6) << 2) | (b >> 6)) as usize;
        let v = &mut bins[bucket];
        v[0] += 1;
        v[1] += r;
        v[2] += g;
        v[3] += b;
    }
    let a = bins.iter().max_by_key(|v| v[0])?;
    if a[0] == 0 {
        return None;
    }
    let tint = ((a[1] / a[0]) << 16) | ((a[2] / a[0]) << 8) | (a[3] / a[0]);
    // Centre the entire image (do not stretch rectangular covers). A dark neutral mat is
    // visible only outside the image or under transparent pixels. Rounded mask is sampled
    // once here, never allocating or querying Windows on the render thread.
    let (ox, oy) = ((SIDE - w) / 2, (SIDE - h) / 2);
    let mut pixels = Vec::with_capacity(SIDE * SIDE);
    for y in 0..SIDE {
        for x in 0..SIDE {
            let mut c = 0x181720u32;
            if x >= ox && x < ox + w && y >= oy && y < oy + h {
                let i = 4 * ((y - oy) * w + x - ox);
                let alpha = raw[i + 3] as u32;
                let ch = |k: usize, back: u32| {
                    (raw[i + k] as u32 * alpha + back * (255 - alpha) + 127) / 255
                };
                c = ch(2, 24) << 16 | ch(1, 23) << 8 | ch(0, 32);
            }
            let dx = (12.0 - (x.min(SIDE - 1 - x) as f32 + 0.5)).max(0.);
            let dy = (12.0 - (y.min(SIDE - 1 - y) as f32 + 0.5)).max(0.);
            let alpha = ((12.5 - dx.hypot(dy)).clamp(0., 1.) * 255.).round() as u32;
            pixels.push((alpha << 24) | c);
        }
    }
    Some(Art {
        pixels: pixels.into_boxed_slice(),
        tint,
    })
}
fn owned_stream(bytes: &[u8], b: &Budget<'_>) -> Option<InMemoryRandomAccessStream> {
    if bytes.is_empty() || bytes.len() as u64 > MAX_BYTES || !b.current() {
        return None;
    }
    let copy = InMemoryRandomAccessStream::new().ok()?;
    let writer = DataWriter::CreateDataWriter(&copy.GetOutputStreamAt(0).ok()?).ok()?;
    writer.WriteBytes(bytes).ok()?;
    let n = b.wait(
        writer
            .StoreAsync()
            .ok()?
            .cast::<IAsyncOperation<u32>>()
            .ok()?,
    )?;
    if n as usize != bytes.len() || copy.Size().ok()? != n as u64 {
        return None;
    }
    writer.DetachStream().ok()?;
    copy.Seek(0).ok()?;
    Some(copy)
}
pub(super) fn read(
    reference: &IRandomAccessStreamReference,
    live: &dyn Fn() -> bool,
) -> Option<Art> {
    let b = Budget {
        expires: Instant::now() + Duration::from_millis(850),
        live,
    };
    if !b.current() {
        return None;
    }
    let stream = b.wait(reference.OpenReadAsync().ok()?)?;
    let n = stream.Size().ok()?;
    if !(16..=MAX_BYTES).contains(&n) {
        return None;
    }
    let reader = DataReader::CreateDataReader(&stream.GetInputStreamAt(0).ok()?).ok()?;
    let got = b.wait(
        reader
            .LoadAsync(n as u32)
            .ok()?
            .cast::<IAsyncOperation<u32>>()
            .ok()?,
    )?;
    if got != n as u32 || stream.Size().ok()? != n {
        return None;
    }
    let mut raw = vec![0; got as usize];
    reader.ReadBytes(&mut raw).ok()?;
    let (png, w, h) = thumbnail_dimensions(&raw)?;
    // Decode only our immutable copy; never let a codec seek in a changing provider stream.
    let copy = owned_stream(&raw, &b)?;
    let id = if png {
        BitmapDecoder::PngDecoderId()
    } else {
        BitmapDecoder::JpegDecoderId()
    }
    .ok()?;
    let decoder = b.wait(BitmapDecoder::CreateWithIdAsync(id, &copy).ok()?)?;
    if decoder.FrameCount().ok()? != 1
        || decoder.PixelWidth().ok()? != w
        || decoder.PixelHeight().ok()? != h
    {
        return None;
    }
    let longest = w.max(h);
    let thumb = |v: u32| ((v * SIDE as u32 + longest / 2) / longest).max(1);
    let (tw, th) = (thumb(w), thumb(h));
    let transform = BitmapTransform::new().ok()?;
    transform.SetScaledWidth(tw).ok()?;
    transform.SetScaledHeight(th).ok()?;
    let data = b
        .wait(
            decoder
                .GetPixelDataTransformedAsync(
                    BitmapPixelFormat::Bgra8,
                    BitmapAlphaMode::Straight,
                    &transform,
                    ExifOrientationMode::IgnoreExifOrientation,
                    ColorManagementMode::DoNotColorManage,
                )
                .ok()?,
        )?
        .DetachPixelData()
        .ok()?;
    from_pixels(&data, tw as usize, th as usize).filter(|_| b.current())
}
#[cfg(test)]
pub(super) fn fixture_reference() -> Option<windows::Storage::Streams::RandomAccessStreamReference>
{
    // An original 32x24 geometric test image, not commercial cover art.
    let b = Budget {
        expires: Instant::now() + Duration::from_secs(3),
        live: &|| true,
    };
    let copy = owned_stream(include_bytes!("art-fixture.png"), &b)?;
    windows::Storage::Streams::RandomAccessStreamReference::CreateFromStream(&copy).ok()
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn actual_fixture_dimensions_and_rejections() {
        let good = include_bytes!("art-fixture.png");
        assert_eq!(thumbnail_dimensions(good), Some((true, 32, 24)));
        let mut bad = *good;
        bad[16..20].copy_from_slice(&4096u32.to_be_bytes());
        assert_eq!(thumbnail_dimensions(&bad), None);
        let jpeg = [
            0xff, 0xd8, 0xff, 0xc0, 0, 11, 8, 0, 24, 0, 32, 1, 1, 0x11, 0,
        ];
        assert_eq!(thumbnail_dimensions(&jpeg), Some((false, 32, 24)));
        assert_eq!(thumbnail_dimensions(&jpeg[..10]), None);
        assert_eq!(
            thumbnail_dimensions(&[0xff, 0xd8, 0xff, 0xe0, 0xff, 0xff]),
            None
        );
    }
    #[test]
    fn transparent_art_is_unavailable_and_rounded_tiles_keep_colour() {
        assert!(from_pixels(&[9, 9, 9, 0], 1, 1).is_none());
        let a = from_pixels(&[11, 22, 205, 255], 1, 1).unwrap();
        assert_eq!(a.tint, 0xcd160b);
        assert_eq!(a.pixels[0] >> 24, 0);
        assert_eq!(a.pixels[(SIDE / 2 - 1) * SIDE + SIDE / 2 - 1], 0xffcd160b);
    }
}
