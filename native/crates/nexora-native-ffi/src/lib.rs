#![deny(unsafe_op_in_unsafe_fn)]
//! Experimental caller-owned ABI. Native results never authorize deletion.

use nexora_cleanup::{Format, ScanError, ScanOptions, scan_files, validate_format};
use std::mem::{align_of, size_of};
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::path::Path;
use std::slice;

mod asset_validation;
mod cursor;
mod game_observation;

// Deliberately absent from normal release builds. No paths or externally supplied
// file data. Negative status distinguishes unconfirmed work from a successful empty run.
#[cfg(all(windows, feature = "owned-lab"))]
#[unsafe(no_mangle)]
pub extern "C" fn nexora_owned_diagnostics_lab_v19(confirmation: u32) -> i32 {
    if confirmation != 0x1903 {
        return -1;
    }
    catch_unwind(AssertUnwindSafe(|| {
        nexora_cleanup::run_owned_diagnostics()
            .map(|n| n as i32)
            .unwrap_or(-2)
    }))
    .unwrap_or(-3)
}

const ABI: u32 = 0x0001_0000;
const OK: i32 = 0;
const INVALID: i32 = 1;
const UNSUPPORTED: i32 = 2;
const UNAVAILABLE: i32 = 3;
const PANIC: i32 = 4;
const MAX_BATCH_BYTES: usize = 8 * 1024 * 1024;
const MAX_BATCH_ROWS: usize = 128;

fn boundary(action: impl FnOnce() -> i32) -> i32 {
    catch_unwind(AssertUnwindSafe(action)).unwrap_or(PANIC)
}

fn region<T>(p: *const T, n: usize) -> Option<(usize, usize)> {
    let a = p.addr();
    if a == 0 || !a.is_multiple_of(align_of::<T>()) || n == 0 {
        return None;
    }
    let bytes = n.checked_mul(size_of::<T>())?;
    if bytes > isize::MAX as usize {
        return None;
    }
    Some((a, a.checked_add(bytes)?))
}

fn disjoint(a: (usize, usize), b: (usize, usize)) -> bool {
    a.1 <= b.0 || b.1 <= a.0
}

fn read_u32(payload: &[u8], at: usize) -> Option<u32> {
    Some(u32::from_le_bytes(
        payload.get(at..at.checked_add(4)?)?.try_into().ok()?,
    ))
}

fn classify(payload: &[u8], rows: &mut [u8]) -> Option<usize> {
    let count = read_u32(payload, 0)? as usize;
    if count == 0 || count > rows.len() || count > MAX_BATCH_ROWS {
        return None;
    }
    let mut at = 4usize;
    for target in &mut rows[..count] {
        let kind = match *payload.get(at)? {
            1 => Format::MsbuildFailure,
            2 => Format::HotspotFatal,
            _ => return None,
        };
        let name_len = read_u32(payload, at.checked_add(1)?)? as usize;
        let data_len = read_u32(payload, at.checked_add(5)?)? as usize;
        if name_len == 0 || name_len > 256 || data_len > 4 * 1024 * 1024 {
            return None;
        }
        let name_start = at.checked_add(9)?;
        let data_start = name_start.checked_add(name_len)?;
        let end = data_start.checked_add(data_len)?;
        let name = std::str::from_utf8(payload.get(name_start..data_start)?).ok()?;
        if name
            .bytes()
            .any(|b| !(0x21..=0x7e).contains(&b) || matches!(b, b'/' | b'\\' | b':'))
        {
            return None;
        }
        let input = payload.get(data_start..end)?;
        *target = u8::from(validate_format(kind, name, input));
        at = end;
    }
    (at == payload.len()).then_some(count)
}

#[repr(C)]
#[derive(Default)]
pub struct ScanV1 {
    pub size: u32,
    pub flags: u32,
    pub visited: u32,
    pub eligible_files: u32,
    pub skipped: u32,
    pub reserved0: u32,
    pub logical_bytes: u64,
}

#[repr(C)]
#[derive(Default)]
pub struct TelemetryV1 {
    pub size: u32,
    pub valid: u32,
    pub monotonic_100ns: u64,
    pub logical_cpus: u32,
    pub reserved0: u32,
    pub idle_100ns: u64,
    pub kernel_100ns: u64,
    pub user_100ns: u64,
    pub physical_total_bytes: u64,
    pub physical_available_bytes: u64,
    pub process_cpu_100ns: u64,
    pub process_working_set_bytes: u64,
    pub process_private_bytes: u64,
    pub process_read_transfer_bytes: u64,
    pub process_write_transfer_bytes: u64,
}

#[unsafe(no_mangle)]
pub extern "C" fn nexora_abi_version() -> u32 {
    ABI
}

/// Decode a bounded batch of diagnostic records into an array of 0/1 results.
///
/// # Safety
/// Caller provides live immutable packet memory and separate exclusive result
/// memory of the declared lengths for this call only. Arbitrary invalid non-null
/// pointers are not made safe by numeric checks. No supplied address is retained.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nexora_validate_batch_v1(
    packet: *const u8,
    packet_bytes: u32,
    results: *mut u8,
    slots: u32,
) -> i32 {
    boundary(|| {
        let n = packet_bytes as usize;
        let k = slots as usize;
        if n > MAX_BATCH_BYTES || k > MAX_BATCH_ROWS {
            return INVALID;
        }
        let (Some(a), Some(b)) = (region(packet, n), region(results, k)) else {
            return INVALID;
        };
        if !disjoint(a, b) {
            return INVALID;
        }
        // SAFETY: bounded by numeric checks; packet lifetime/initialization are caller obligations.
        let input = unsafe { slice::from_raw_parts(packet, n) };
        let mut out = [0u8; MAX_BATCH_ROWS];
        if classify(input, &mut out[..k]) != Some(k) {
            return INVALID;
        }
        // SAFETY: disjoint caller-owned output is writable for exactly k bytes; out is a local array.
        unsafe { std::ptr::copy_nonoverlapping(out.as_ptr(), results, k) };
        OK
    })
}

/// Requests a bounded, single-directory metadata-only view.
///
/// # Safety
/// Caller supplies live initialized UTF-16 storage and a disjoint live exclusive
/// output allocation of exactly size_of::<ScanV1>() bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nexora_scan_v1(
    path: *const u16,
    path_units: u32,
    max_entries: u32,
    output: *mut ScanV1,
    output_size: u32,
) -> i32 {
    boundary(|| {
        let n = path_units as usize;
        if n > 4096
            || !(1..=4096).contains(&max_entries)
            || output_size as usize != size_of::<ScanV1>()
        {
            return INVALID;
        }
        let (Some(a), Some(b)) = (region(path, n), region(output, 1)) else {
            return INVALID;
        };
        if !disjoint(a, b) {
            return INVALID;
        }
        // SAFETY: the caller provides n initialized aligned units, validated numerically above.
        let input = unsafe { slice::from_raw_parts(path, n) };
        if input.contains(&0) {
            return INVALID;
        }
        let Ok(text) = String::from_utf16(input) else {
            return INVALID;
        };
        let summary = match scan_files(Path::new(&text), ScanOptions { max_entries }) {
            Ok(x) => x,
            Err(ScanError::Unsupported) => return UNSUPPORTED,
            Err(ScanError::InvalidOptions | ScanError::InvalidPath) => return INVALID,
            Err(ScanError::Inaccessible) => return UNAVAILABLE,
        };
        // SAFETY: exclusive output is caller-owned, aligned, and sized as ScanV1.
        unsafe {
            output.write(ScanV1 {
                size: size_of::<ScanV1>() as u32,
                flags: u32::from(summary.truncated),
                visited: summary.visited,
                eligible_files: summary.eligible_files,
                skipped: summary.skipped,
                reserved0: 0,
                logical_bytes: summary.logical_bytes,
            })
        };
        OK
    })
}

/// Takes one telemetry snapshot. No background thread, network request, or timer.
///
/// # Safety
/// Caller provides live aligned exclusive storage of size_of::<TelemetryV1>().
#[unsafe(no_mangle)]
pub unsafe extern "C" fn nexora_telemetry_v1(output: *mut TelemetryV1, output_size: u32) -> i32 {
    boundary(|| {
        if output_size as usize != size_of::<TelemetryV1>() || region(output, 1).is_none() {
            return INVALID;
        }
        if !cfg!(windows) {
            return UNSUPPORTED;
        }
        let value = nexora_telemetry::sample();
        let mut result = TelemetryV1 {
            size: size_of::<TelemetryV1>() as u32,
            monotonic_100ns: value.monotonic_100ns,
            logical_cpus: value.logical_processors,
            ..TelemetryV1::default()
        };
        if let Some(v) = value.system_cpu {
            result.valid |= 1;
            result.idle_100ns = v.idle_100ns;
            result.kernel_100ns = v.kernel_100ns;
            result.user_100ns = v.user_100ns;
        }
        if let Some(v) = value.memory {
            result.valid |= 2;
            result.physical_total_bytes = v.physical_total_bytes;
            result.physical_available_bytes = v.physical_available_bytes;
        }
        for (index, (target, field)) in [
            (&mut result.process_cpu_100ns, value.process.cpu_100ns),
            (
                &mut result.process_working_set_bytes,
                value.process.working_set_bytes,
            ),
            (
                &mut result.process_private_bytes,
                value.process.private_bytes,
            ),
            (
                &mut result.process_read_transfer_bytes,
                value.process.read_transfer_bytes,
            ),
            (
                &mut result.process_write_transfer_bytes,
                value.process.write_transfer_bytes,
            ),
        ]
        .into_iter()
        .enumerate()
        {
            if let Some(v) = field {
                result.valid |= 1 << (index + 2);
                *target = v;
            }
        }
        if result.valid == 0 {
            return UNAVAILABLE;
        }
        // SAFETY: live exclusive output storage is provided by contract and numerically checked above.
        unsafe { output.write(result) };
        OK
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn layout_is_stable() {
        assert_eq!(size_of::<ScanV1>(), 32);
        assert_eq!(std::mem::offset_of!(ScanV1, logical_bytes), 24);
        assert_eq!(size_of::<TelemetryV1>(), 104);
        assert_eq!(std::mem::offset_of!(TelemetryV1, physical_total_bytes), 48);
        assert_eq!(nexora_abi_version(), 0x10000);
    }

    #[test]
    fn malformed_packet_never_changes_output() {
        let input = [1u8, 0, 0, 0, 100];
        let mut out = [0xa5u8; 1];
        // SAFETY: both arrays are live, distinct and correctly sized.
        let r = unsafe { nexora_validate_batch_v1(input.as_ptr(), 5, out.as_mut_ptr(), 1) };
        assert_eq!(r, INVALID);
        assert_eq!(out, [0xa5]);
    }

    #[test]
    fn null_misaligned_and_overlapping_regions_are_rejected() {
        let mut input = [0u8; 8];
        let p = input.as_mut_ptr();
        // SAFETY: overlap is detected before dereference; the pointers come from a live array.
        assert_eq!(unsafe { nexora_validate_batch_v1(p, 8, p, 1) }, INVALID);
        // SAFETY: null is rejected before use.
        assert_eq!(
            unsafe { nexora_telemetry_v1(std::ptr::null_mut(), 104) },
            INVALID
        );
        assert_eq!(region::<u16>(std::ptr::dangling::<u8>().cast(), 1), None);
    }

    #[test]
    fn empty_payload_reaches_real_validator_and_returns_rejected() {
        let mut packet = vec![1u8, 0, 0, 0, 2];
        let name = b"hs_err_pid123.log";
        packet.extend_from_slice(&(name.len() as u32).to_le_bytes());
        packet.extend_from_slice(&0u32.to_le_bytes());
        packet.extend_from_slice(name);
        let mut out = 0xa5;
        // SAFETY: live immutable Vec and an independent writable byte.
        assert_eq!(
            unsafe { nexora_validate_batch_v1(packet.as_ptr(), packet.len() as u32, &mut out, 1) },
            OK
        );
        assert_eq!(out, 0);
    }
}
