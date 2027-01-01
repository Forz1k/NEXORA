//! Owner-local typography: pinned, original Inter static resources, no font
//! installation/registry or runtime network. One all-or-nothing process-private
//! registration. The GDI mapper must select exact pinned tables for every face.
use super::{Raw, high_contrast, wide};
use std::ptr::null_mut;
use std::sync::OnceLock;

#[link(name = "gdi32")]
unsafe extern "system" {
    fn AddFontMemResourceEx(bytes: Raw, size: u32, reserved: Raw, count: *mut u32) -> Raw;
    fn RemoveFontMemResourceEx(handle: Raw) -> i32;
    fn CreateCompatibleDC(dc: Raw) -> Raw;
    fn DeleteDC(dc: Raw) -> i32;
    fn SelectObject(dc: Raw, object: Raw) -> Raw;
    fn DeleteObject(object: Raw) -> i32;
    fn GetTextFaceW(dc: Raw, size: i32, name: *mut u16) -> i32;
    fn GetFontData(dc: Raw, table: u32, offset: u32, buf: Raw, size: u32) -> u32;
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
struct Face {
    family: &'static str,
    weight: i32,
    bytes: &'static [u8],
}
const FACES: [Face; 4] = [
    Face {
        family: "Inter",
        weight: 400,
        bytes: include_bytes!("../../../assets/fonts/inter-4.1/Inter-Regular.ttf"),
    },
    Face {
        family: "Inter Medium",
        weight: 500,
        bytes: include_bytes!("../../../assets/fonts/inter-4.1/Inter-Medium.ttf"),
    },
    Face {
        family: "Inter SemiBold",
        weight: 600,
        bytes: include_bytes!("../../../assets/fonts/inter-4.1/Inter-SemiBold.ttf"),
    },
    Face {
        family: "Inter",
        weight: 700,
        bytes: include_bytes!("../../../assets/fonts/inter-4.1/Inter-Bold.ttf"),
    },
];
static READY: OnceLock<bool> = OnceLock::new();

fn create(size: i32, weight: i32, family: &str, quality: u32) -> Raw {
    unsafe {
        CreateFontW(
            -size.max(1),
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
            quality,
            0,
            wide(family).as_ptr(),
        )
    }
}
fn role(weight: i32) -> usize {
    match weight {
        ..=450 => 0,
        451..=550 => 1,
        551..=699 => 2,
        _ => 3,
    }
}
// SFNT table directory: exact bounded bytes, never trust the GDI face name alone.
fn be16(data: &[u8], at: usize) -> Option<usize> {
    Some(u16::from_be_bytes(data.get(at..at.checked_add(2)?)?.try_into().ok()?) as usize)
}
fn be32(data: &[u8], at: usize) -> Option<usize> {
    Some(u32::from_be_bytes(data.get(at..at.checked_add(4)?)?.try_into().ok()?) as usize)
}
fn table(data: &[u8], tag: [u8; 4]) -> Option<&[u8]> {
    let n = be16(data, 4)?;
    if n > 128 {
        return None;
    }
    for i in 0..n {
        let at = 12 + i * 16;
        if data.get(at..at + 4)? == &tag[..] {
            let offset = be32(data, at + 8)?;
            let size = be32(data, at + 12)?;
            return data.get(offset..offset.checked_add(size)?);
        }
    }
    None
}
fn same_table(dc: Raw, face: &Face, tag: [u8; 4]) -> bool {
    let Some(expected) = table(face.bytes, tag) else {
        return false;
    };
    if expected.is_empty() || expected.len() > 64 * 1024 {
        return false;
    }
    let id = u32::from_le_bytes(tag);
    let len = unsafe { GetFontData(dc, id, 0, null_mut(), 0) };
    if len as usize != expected.len() {
        return false;
    }
    let mut actual = vec![0u8; expected.len()];
    (unsafe { GetFontData(dc, id, 0, actual.as_mut_ptr().cast(), len) }) == len
        && actual.as_slice() == expected
}
fn probe(dc: Raw, face: &Face) -> Option<String> {
    let font = create(20, face.weight, face.family, 4);
    if font.is_null() {
        return None;
    }
    let old = unsafe { SelectObject(dc, font) };
    if old.is_null() || old as isize == -1 {
        unsafe {
            DeleteObject(font);
        }
        return None;
    }
    let mut name = [0u16; 64];
    let got = unsafe { GetTextFaceW(dc, name.len() as i32, name.as_mut_ptr()) };
    let text =
        String::from_utf16_lossy(&name[..name.iter().position(|x| *x == 0).unwrap_or(name.len())]);
    // GDI may report the legacy family or full face. Require Inter AND exact
    // name, OS/2 and head tables (separate weights/version, not a fallback font).
    let exact = got > 0
        && matches!(
            text.as_str(),
            "Inter" | "Inter Regular" | "Inter Medium" | "Inter SemiBold" | "Inter Bold"
        )
        && same_table(dc, face, *b"name")
        && same_table(dc, face, *b"OS/2")
        && same_table(dc, face, *b"head");
    unsafe {
        SelectObject(dc, old);
        DeleteObject(font);
    }
    exact.then_some(text)
}
fn unregister(handles: &[usize]) {
    for &h in handles.iter().filter(|&&h| h != 0) {
        unsafe {
            RemoveFontMemResourceEx(h as Raw);
        }
    }
}
fn register() -> bool {
    let mut handles = [0usize; 4];
    for (i, face) in FACES.iter().enumerate() {
        let mut count = 0;
        // Windows copies these static bytes into a private process resource.
        let h = unsafe {
            AddFontMemResourceEx(
                face.bytes.as_ptr() as Raw,
                face.bytes.len() as u32,
                null_mut(),
                &mut count,
            )
        };
        handles[i] = h as usize;
        if h.is_null() || count != 1 {
            unregister(&handles);
            return false;
        }
    }
    let dc = unsafe { CreateCompatibleDC(null_mut()) };
    if dc.is_null() {
        unregister(&handles);
        return false;
    }
    let good = FACES.iter().all(|face| probe(dc, face).is_some());
    unsafe {
        DeleteDC(dc);
    }
    if !good {
        unregister(&handles);
    }
    // Successful handles remain private for this process. Windows removes them
    // at process exit. No repeated registration on every paint/reopen.
    good
}
pub(super) fn prepare() -> bool {
    *READY.get_or_init(register)
}
pub(super) fn using_inter() -> bool {
    !high_contrast() && prepare()
}
pub(super) fn make_font(size: i32, weight: i32) -> Raw {
    if using_inter() {
        let f = &FACES[role(weight)];
        let font = create(size, f.weight, f.family, 4); // grayscale on the alpha surface
        if !font.is_null() {
            return font;
        }
    }
    create(size, weight, "Segoe UI", 5) // explicit existing system fallback, including HC
}

#[cfg(test)]
pub(super) fn verify_selected_faces() {
    assert!(
        prepare(),
        "private Inter registration/selection failed; production falls back to Segoe UI"
    );
    let dc = unsafe { CreateCompatibleDC(null_mut()) };
    assert!(!dc.is_null());
    for f in &FACES {
        let actual = probe(dc, f).expect("private selected face and tables must match");
        println!(
            "NX_TYPOGRAPHY_ROLE={} selected_face={} tables=EXACT source=PINNED_INTER_4_1",
            f.weight, actual
        );
    }
    unsafe {
        DeleteDC(dc);
    }
}
#[cfg(test)]
#[test]
fn embedded_inter_exact_selected_faces() {
    verify_selected_faces();
    assert_eq!([400, 500, 550, 600, 650, 700].map(role), [0, 1, 1, 2, 2, 3]);
}
