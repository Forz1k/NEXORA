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
    })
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
