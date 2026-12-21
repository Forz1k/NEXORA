use super::{INVALID, OK, boundary, disjoint, region};
use nexora_cleanup::{
    Format, inspect_wallpaper_png, validate_application_minidump, validate_completed_msi_log,
    validate_firefox_thumbnail_png, validate_format,
};
use std::mem::size_of;
use std::slice;

#[repr(C)]
pub struct AssetValidationV1 {
    pub size: u32,
    pub accepted: u32,
    pub width: u32,
    pub height: u32,
}

const RESULT_SIZE: u32 = size_of::<AssetValidationV1>() as u32;
const MAX_INPUT_BYTES: usize = 32 * 1024 * 1024;
const MAX_NAME_BYTES: usize = 256;

/// Read one caller-owned file snapshot and return only a format predicate outcome.
/// IDs: MSI=1, application minidump=2, wallpaper PNG=3, Firefox thumb PNG=4,
/// MSBuild failure=5, and Java HotSpot fatal=6. Dimensions are supplied only for ID 3.
/// Existing nexora_validate_batch_v1 semantics and ABI are unchanged.
///
/// # Safety
/// Caller provides initialized immutable name/input regions and an exclusive writable
/// result for the whole call. Name and input are borrowed only; no pointer is retained.
/// Count/alignment/overlap checks cannot prove an arbitrary foreign address is live.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nexora_validate_asset_v1(
    kind: u32,
    name: *const u8,
    name_len: u32,
    input: *const u8,
    input_len: u32,
    output: *mut AssetValidationV1,
    result_size: u32,
) -> i32 {
    boundary(|| {
        let n = name_len as usize;
        let size = input_len as usize;
        if !(1..=6).contains(&kind)
            || n > MAX_NAME_BYTES
            || size > MAX_INPUT_BYTES
            || result_size != RESULT_SIZE
        {
            return INVALID;
        }
        let (Some(a), Some(b)) = (region(name, n), region(output, 1)) else {
            return INVALID;
        };
        if !disjoint(a, b) {
            return INVALID;
        }
        // SAFETY: name is a bounded initialized slice by the caller contract, disjoint from output.
        let name = unsafe { slice::from_raw_parts(name, n) };
        if name
            .iter()
            .copied()
            .any(|b| !(0x21..=0x7e).contains(&b) || matches!(b, b'/' | b'\\' | b':'))
        {
            return INVALID;
        }
        let Ok(name) = std::str::from_utf8(name) else {
            return INVALID;
        };
        // SAFETY: this wrapper verified the output and all metadata regions.
        unsafe { validate_into(kind, name, input, size, output, b) }
    })
}

/// UTF-16 counterpart to the V12 byte-name interface. A leaf may contain
/// Unicode and internal spaces but never traversal, a device name, or an ADS.
/// It is not a path and does not participate in OS file I/O.
///
/// # Safety
/// Caller provides immutable, aligned, initialized UTF-16 leaf and data buffers,
/// and an exclusive writable result. They must be valid for the whole call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nexora_validate_asset_utf16_v2(
    kind: u32,
    name: *const u16,
    name_units: u32,
    input: *const u8,
    input_len: u32,
    output: *mut AssetValidationV1,
    result_size: u32,
) -> i32 {
    boundary(|| {
        let n = name_units as usize;
        let size = input_len as usize;
        if !(1..=6).contains(&kind)
            || n == 0
            || n > 255
            || size > MAX_INPUT_BYTES
            || result_size != RESULT_SIZE
        {
            return INVALID;
        }
        let (Some(a), Some(b)) = (region(name, n), region(output, 1)) else {
            return INVALID;
        };
        if !disjoint(a, b) {
            return INVALID;
        }
        // SAFETY: caller provides aligned initialized UTF-16 units. Region and
        // aliasing were checked before the slice is formed.
        let units = unsafe { slice::from_raw_parts(name, n) };
        let Ok(leaf) = String::from_utf16(units) else {
            return INVALID;
        };
        if !safe_leaf(&leaf) {
            return INVALID;
        }
        // SAFETY: this wrapper verified the result region and all metadata.
        unsafe { validate_into(kind, &leaf, input, size, output, b) }
    })
}

fn safe_leaf(leaf: &str) -> bool {
    if leaf.is_empty()
        || leaf.starts_with(char::is_whitespace)
        || leaf.ends_with(char::is_whitespace)
        || leaf.ends_with('.') || leaf.chars().any(|c| {
        c.is_control()
            || matches!(
                c,
                '/' | '\\' | ':' | '<' | '>' | '"' | '|' | '?' | '*' | '\u{061c}'
                    | '\u{200e}' | '\u{200f}' | '\u{202a}'..='\u{202e}' | '\u{2066}'..='\u{2069}'
            )
    }) {
        return false;
    }
    let stem = leaf.split('.').next().unwrap_or("").trim_end();
    if ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$"]
        .iter()
        .any(|n| stem.eq_ignore_ascii_case(n))
    {
        return false;
    }
    let number = stem.get(3..);
    let reserved_port = matches!(
        number,
        Some("1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9" | "¹" | "²" | "³")
    ) && stem
        .get(..3)
        .is_some_and(|p| p.eq_ignore_ascii_case("COM") || p.eq_ignore_ascii_case("LPT"));
    !reserved_port
}

// The public wrappers own the shared contract checks; this function checks the
// input data region against the result before constructing an input slice.
unsafe fn validate_into(
    kind: u32,
    name: &str,
    input: *const u8,
    size: usize,
    output: *mut AssetValidationV1,
    b: (usize, usize),
) -> i32 {
    let input = if size == 0 {
        &[]
    } else {
        let Some(c) = region(input, size) else {
            return INVALID;
        };
        if !disjoint(c, b) {
            return INVALID;
        }
        // SAFETY: caller provides a bounded initialized slice, not aliasing output.
        unsafe { slice::from_raw_parts(input, size) }
    };
    let mut horizontal = 0;
    let mut vertical = 0;
    let accepted = match kind {
        1 => validate_completed_msi_log(input),
        2 => validate_application_minidump(input),
        3 => inspect_wallpaper_png(input).is_some_and(|image| {
            horizontal = image.width;
            vertical = image.height;
            true
        }),
        4 => validate_firefox_thumbnail_png(name, input),
        5 => validate_format(Format::MsbuildFailure, name, input),
        6 => validate_format(Format::HotspotFatal, name, input),
        _ => return INVALID,
    };
    // SAFETY: Caller owns an aligned writable result not overlapping either input.
    unsafe {
        output.write(AssetValidationV1 {
            size: RESULT_SIZE,
            accepted: u32::from(accepted),
            width: horizontal,
            height: vertical,
        })
    };
    OK
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ptr;

    #[test]
    fn rejects_bad_contract_without_overwriting_output() {
        let name = b"fixture.bin";
        let input = [0; 128];
        let mut result = AssetValidationV1 {
            size: 77,
            accepted: 77,
            width: 77,
            height: 77,
        };
        let out: *mut AssetValidationV1 = &mut result;
        for (kind, bytes, declared, layout) in [
            (0, input.as_ptr(), 128, RESULT_SIZE),
            (1, ptr::null(), 128, RESULT_SIZE),
            (2, input.as_ptr(), u32::MAX, RESULT_SIZE),
            (3, input.as_ptr(), 128, RESULT_SIZE - 1),
            (4, out.cast(), RESULT_SIZE, RESULT_SIZE),
        ] {
            // SAFETY: pointers use owned buffers where lengths are valid; null/large
            // and overlapping arguments are expected to be rejected before access.
            assert_eq!(
                unsafe {
                    nexora_validate_asset_v1(
                        kind,
                        name.as_ptr(),
                        name.len() as u32,
                        bytes,
                        declared,
                        out,
                        layout,
                    )
                },
                INVALID
            );
            assert_eq!(
                (result.size, result.accepted, result.width, result.height),
                (77, 77, 77, 77)
            );
        }
    }

    #[test]
    fn all_types_accept_empty_buffer_as_rejected_content() {
        let name = b"fixture.bin";
        let mut out = AssetValidationV1 {
            size: 0,
            accepted: 1,
            width: 1,
            height: 1,
        };
        for kind in 1..=6 {
            // SAFETY: name/output are live and disjoint; input size zero explicitly accepts null.
            assert_eq!(
                unsafe {
                    nexora_validate_asset_v1(
                        kind,
                        name.as_ptr(),
                        name.len() as u32,
                        ptr::null(),
                        0,
                        &mut out,
                        RESULT_SIZE,
                    )
                },
                OK
            );
            assert_eq!(
                (out.size, out.accepted, out.width, out.height),
                (RESULT_SIZE, 0, 0, 0)
            );
        }
    }
}

#[cfg(test)]
mod unicode_tests {
    use super::*;
    use std::ptr;

    fn run(leaf: &[u16], output: &mut AssetValidationV1) -> i32 {
        // SAFETY: correctly aligned allocated UTF-16 slice and separate result, empty input.
        unsafe {
            nexora_validate_asset_utf16_v2(
                2,
                leaf.as_ptr(),
                leaf.len() as u32,
                ptr::null(),
                0,
                output,
                RESULT_SIZE,
            )
        }
    }

    #[test]
    fn unicode_leaf_contract_preserves_internal_spaces_cyrillic_and_supplementary_characters() {
        let mut result = AssetValidationV1 {
            size: 77,
            accepted: 77,
            width: 77,
            height: 77,
        };
        for leaf in [
            "Сбой журнала 12.exe.7.dmp",
            "ж🌱 журнал.png",
            "отчёт (64).png",
        ] {
            let units = leaf.encode_utf16().collect::<Vec<_>>();
            assert_eq!(run(&units, &mut result), OK);
            assert_eq!(
                (result.size, result.accepted, result.width, result.height),
                (RESULT_SIZE, 0, 0, 0)
            );
        }
        let leaf = format!("{}.dmp", "я".repeat(251));
        assert_eq!(leaf.encode_utf16().count(), 255);
        assert_eq!(
            run(&leaf.encode_utf16().collect::<Vec<_>>(), &mut result),
            OK
        );
    }

    #[test]
    fn rejects_malformed_and_unsafe_names_without_touching_result() {
        let mut result = AssetValidationV1 {
            size: 77,
            accepted: 77,
            width: 77,
            height: 77,
        };
        for leaf in [
            "",
            ".",
            "..",
            "NUL.dmp",
            "Com¹.exe.7.dmp",
            "a. ",
            "a.",
            " C.dmp",
            "x:y.dmp",
            "a/b.dmp",
            "a\\b.dmp",
            "a?.dmp",
            "a\u{202e}b.dmp",
            "a\u{0}b",
        ] {
            let units = leaf.encode_utf16().collect::<Vec<_>>();
            assert_eq!(run(&units, &mut result), INVALID, "{leaf:?}");
        }
        assert_eq!(run(&[0xD800], &mut result), INVALID);
        assert_eq!(run(&[0xDC00], &mut result), INVALID);
        assert_eq!(run(&[b'x' as u16; 256], &mut result), INVALID);
        assert_eq!(
            (result.size, result.accepted, result.width, result.height),
            (77, 77, 77, 77)
        );
    }
}
