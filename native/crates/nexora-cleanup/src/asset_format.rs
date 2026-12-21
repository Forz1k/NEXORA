//! Pure ports of the existing managed format probes; no path or deletion policy.

const MIB: usize = 1024 * 1024;
const MSI_SAMPLE: usize = 4096;

/// Recognize the completed English-language MSI verbose log accepted by
/// WindowsDiagnosticFiles.IsCompletedMsiLog. The report's provenance is not inferred.
pub fn validate_completed_msi_log(data: &[u8]) -> bool {
    if !(64..=2 * MIB).contains(&data.len()) {
        return false;
    }
    let sample = data.len().min(MSI_SAMPLE);
    msi_samples(&data[..sample], &data[data.len() - sample..], data.len())
}

fn msi_samples(first_sample: &[u8], last_sample: &[u8], length: usize) -> bool {
    let unicode = first_sample.starts_with(&[0xFF, 0xFE]);
    if unicode && !length.is_multiple_of(2) {
        return false;
    }
    let decode = |bytes: &[u8], strip_bom: bool| -> String {
        if unicode {
            let bytes = if strip_bom { &bytes[2..] } else { bytes };
            char::decode_utf16(
                bytes
                    .as_chunks::<2>()
                    .0
                    .iter()
                    .copied()
                    .map(u16::from_le_bytes),
            )
            .map(|c| c.unwrap_or(char::REPLACEMENT_CHARACTER))
            .collect()
        } else {
            bytes.iter().copied().map(char::from).collect()
        }
    };
    let head = decode(first_sample, unicode);
    const START: &str = "=== Verbose logging started:";
    const BUILD: &str = " Build type:";
    const CALLER: &str = " Calling process:";
    const END_SIGNATURE: &str = " ===";
    let Some((first, rest)) = head.split_once('\n') else {
        return false;
    };
    let first = first.trim_end();
    let (Some(build), Some(caller)) = (first.find(BUILD), first.find(CALLER)) else {
        return false;
    };
    if head.contains('\0')
        || !first.starts_with(START)
        || !first.ends_with(END_SIGNATURE)
        || build <= START.len()
        || caller <= build + BUILD.len()
        || caller + CALLER.len() >= first.len() - END_SIGNATURE.len()
        // The entire remainder starts immediately after a newline.
        || !(rest.starts_with("MSI (c) (")
            || rest.starts_with("MSI (s) (")
            || rest.contains("\nMSI (c) (")
            || rest.contains("\nMSI (s) ("))
    {
        return false;
    }
    let tail = decode(last_sample, unicode && first_sample.len() == length);
    if tail.contains('\0') {
        return false;
    }
    let Some((_, last)) = tail.trim_end().rsplit_once('\n') else {
        return false;
    };
    const END: &str = "=== Verbose logging stopped: ";
    last.starts_with(END)
        && last.ends_with(END_SIGNATURE)
        && last.len() > END.len() + END_SIGNATURE.len()
}

/// Parse only the directory and minimum structural fields needed by
/// WindowsDiagnosticFiles.IsApplicationMiniDump. This is not a general dump validator.
pub fn validate_application_minidump(data: &[u8]) -> bool {
    let length = data.len() as u64;
    minidump_fields(length, |offset, out| {
        let start = offset as usize;
        out.copy_from_slice(&data[start..start + out.len()]);
        Ok(())
    })
    .unwrap_or(false)
}

fn minidump_fields(
    file_length: u64,
    mut read: impl FnMut(u64, &mut [u8]) -> std::io::Result<()>,
) -> std::io::Result<bool> {
    const HEADER: u64 = 32;
    const ITEM: u64 = 12;
    if !(64..=(32 * MIB) as u64).contains(&file_length) {
        return Ok(false);
    }
    let mut header = [0; HEADER as usize];
    read(0, &mut header)?;
    if !header.starts_with(b"MDMP") {
        return Ok(false);
    }
    let version = u16::from_le_bytes([header[4], header[5]]);
    let count = u64::from(le_u32(&header[8..]));
    let directory = u64::from(le_u32(&header[12..]));
    let flags = u64::from_le_bytes(header[24..32].try_into().unwrap());
    if version != 0xA793 || !(3..=256).contains(&count) || directory < HEADER || flags & !0x121 != 0
    {
        return Ok(false);
    }
    let directory_end = directory + count * ITEM;
    if directory_end > file_length {
        return Ok(false);
    }
    let mut system = false;
    let mut modules = false;
    let mut exception = false;
    let mut table = [0u8; 256 * ITEM as usize];
    let entries = &mut table[..count as usize * ITEM as usize];
    read(directory, entries)?;
    for item in entries.as_chunks::<12>().0 {
        let kind = le_u32(item);
        let size = u64::from(le_u32(&item[4..]));
        let offset = u64::from(le_u32(&item[8..]));
        if kind == 0 && size == 0 && offset == 0 {
            continue;
        }
        let end = offset + size;
        if matches!(kind, 0 | 9)
            || size == 0
            || offset < HEADER
            || end > file_length
            || (offset < directory_end && end > directory)
        {
            return Ok(false);
        }
        match kind {
            4 => {
                if modules || size < 112 {
                    return Ok(false);
                }
                let mut n = [0; 4];
                read(offset, &mut n)?;
                let count = u64::from(le_u32(&n));
                if count == 0 || 4 + count * 108 > size {
                    return Ok(false);
                }
                modules = true;
            }
            6 => {
                if exception || size < 168 {
                    return Ok(false);
                }
                exception = true;
            }
            7 => {
                if system || size < 56 {
                    return Ok(false);
                }
                system = true;
            }
            _ => {}
        }
    }
    Ok(system && modules && exception)
}

// Read at most 8 KiB for an installer log and 3,108 bytes for a dump. The caller
// passes only a file derived from the verified exclusive handle; no payload is logged.
#[cfg(any(windows, test))]
pub(crate) fn check_plan_payload(
    rule: crate::PlanRule,
    leaf: &[u16],
    file_length: u64,
    mut input: impl std::io::Read + std::io::Seek,
) -> std::io::Result<bool> {
    let mut at = |offset, buf: &mut [u8]| {
        input.seek(std::io::SeekFrom::Start(offset))?;
        input.read_exact(buf)
    };
    match rule {
        crate::PlanRule::Msi if (64..=(2 * MIB) as u64).contains(&file_length) => {
            let len = (file_length as usize).min(MSI_SAMPLE);
            let mut first = [0; MSI_SAMPLE];
            at(0, &mut first[..len])?;
            if len as u64 == file_length {
                Ok(msi_samples(&first[..len], &first[..len], len))
            } else {
                let mut last = [0; MSI_SAMPLE];
                at(file_length - len as u64, &mut last[..len])?;
                Ok(msi_samples(
                    &first[..len],
                    &last[..len],
                    file_length as usize,
                ))
            }
        }
        crate::PlanRule::Dump => minidump_fields(file_length, at),
        crate::PlanRule::Msbuild | crate::PlanRule::Hotspot
            if (64..=4 * MIB as u64).contains(&file_length) =>
        {
            let Some(name) = rule.leaf(leaf) else {
                return Ok(false);
            };
            let Ok(name) = std::str::from_utf8(&name[..leaf.len()]) else {
                return Ok(false);
            };
            let mut first = [0; 4096];
            let mut last = [0; 96];
            let front = first.len().min(file_length as usize);
            let back = last.len().min(file_length as usize);
            at(0, &mut first[..front])?;
            at(file_length - back as u64, &mut last[..back])?;
            let format = if rule == crate::PlanRule::Msbuild {
                crate::Format::MsbuildFailure
            } else {
                crate::Format::HotspotFatal
            };
            Ok(crate::format::validate_samples(
                format,
                name,
                &first[..front],
                &last[..back],
            ))
        }
        _ => Ok(false),
    }
}

fn le_u32(bytes: &[u8]) -> u32 {
    u32::from_le_bytes(bytes[..4].try_into().unwrap())
}

fn be_u32(bytes: &[u8]) -> u32 {
    u32::from_be_bytes(bytes[..4].try_into().unwrap())
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct WallpaperPngInfo {
    pub width: u32,
    pub height: u32,
}

/// Match the current WallpaperLibrary PNG policy, including CRC and geometry checks.
/// This never decodes/decompresses IDAT or asserts that a decoder can render it.
pub fn inspect_wallpaper_png(data: &[u8]) -> Option<WallpaperPngInfo> {
    const PNG_SIGNATURE: &[u8] = b"\x89PNG\r\n\x1A\n";
    if !(57..=12 * MIB).contains(&data.len()) || !data.starts_with(PNG_SIGNATURE) {
        return None;
    }
    let mut offset = PNG_SIGNATURE.len();
    let mut dimensions = None;
    let mut idat = 0usize;
    let mut after_data = false;
    for index in 0..8192 {
        if data.len() - offset < 12 {
            return None;
        }
        let len = be_u32(&data[offset..]) as usize;
        if len > data.len() - offset - 12 {
            return None;
        }
        let kind = &data[offset + 4..offset + 8];
        let payload = &data[offset + 8..offset + 8 + len];
        let expected = be_u32(&data[offset + 8 + len..]);
        if crc32(&data[offset + 4..offset + 8 + len]) != expected {
            return None;
        }
        offset += 12 + len;
        if index == 0 {
            if kind != b"IHDR" || len != 13 {
                return None;
            }
            let width = be_u32(payload);
            let height = be_u32(&payload[4..]);
            if !(1..=8192).contains(&width)
                || !(1..=8192).contains(&height)
                || u64::from(width) * u64::from(height) > 16_777_216
                || payload[10] != 0
                || payload[11] != 0
                || payload[12] > 1
            {
                return None;
            }
            dimensions = Some(WallpaperPngInfo { width, height });
            continue;
        }
        match kind {
            b"IHDR" | b"acTL" | b"fcTL" | b"fdAT" => return None,
            b"IDAT" => {
                if after_data {
                    return None;
                }
                idat += len;
            }
            b"IEND" => {
                return if len == 0 && idat > 0 && offset == data.len() {
                    dimensions
                } else {
                    None
                };
            }
            _ if idat > 0 => after_data = true,
            _ => {}
        }
    }
    None
}

/// The existing Firefox thumbnail cleanup predicate is narrower than
/// WallpaperLibrary's general PNG preflight. Keep its file-name and chunk rules separate.
pub fn validate_firefox_thumbnail_png(name: &str, data: &[u8]) -> bool {
    let Some(stem) = name.strip_suffix(".png") else {
        return false;
    };
    if stem.len() != 32
        || !stem.bytes().all(|n| matches!(n, b'a'..=b'f' | b'0'..=b'9'))
        || !(64..=2 * MIB).contains(&data.len())
        || !data.starts_with(b"\x89PNG\r\n\x1A\n")
    {
        return false;
    }
    let mut at = 8;
    let mut image_data = false;
    for chunk in 0..128 {
        if data.len() - at < 12 {
            return false;
        }
        let len = be_u32(&data[at..]) as usize;
        if len > data.len() - at - 12 {
            return false;
        }
        let kind = &data[at + 4..at + 8];
        let payload = &data[at + 8..at + 8 + len];
        if crc32(&data[at + 4..at + 8 + len]) != be_u32(&data[at + 8 + len..]) {
            return false;
        }
        at += 12 + len;
        if chunk == 0 {
            if kind != b"IHDR"
                || len != 13
                || !(16..=2048).contains(&be_u32(payload))
                || !(16..=2048).contains(&be_u32(&payload[4..]))
                || payload[8] != 8
                || !matches!(payload[9], 2 | 6)
                || payload[10..] != [0, 0, 0]
            {
                return false;
            }
        } else if kind == b"IDAT" && len > 0 {
            image_data = true;
        } else if kind == b"IEND" {
            return len == 0 && at == data.len() && image_data;
        } else if image_data
            || !matches!(
                (kind, len),
                (b"sRGB", 1) | (b"gAMA", 4) | (b"cHRM", 32) | (b"pHYs", 9)
            )
        {
            return false;
        }
    }
    false
}

const CRC_TABLE: [u32; 256] = {
    let mut table = [0; 256];
    let mut n = 0;
    while n < table.len() {
        let mut crc = n as u32;
        let mut bit = 0;
        while bit < 8 {
            crc = (crc >> 1) ^ if crc & 1 == 0 { 0 } else { 0xEDB8_8320 };
            bit += 1;
        }
        table[n] = crc;
        n += 1;
    }
    table
};

fn crc32(bytes: &[u8]) -> u32 {
    let mut crc = u32::MAX;
    for &byte in bytes {
        crc = (crc >> 8) ^ CRC_TABLE[((crc ^ u32::from(byte)) & 0xFF) as usize];
    }
    !crc
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn compares_against_managed_release_outputs() {
        let mut counts = [[0u32; 2]; 3];
        for line in include_str!("../fixtures/asset-format-parity-v11.tsv")
            .lines()
            .skip(1)
        {
            let fields: Vec<_> = line.split('\t').collect();
            assert_eq!(fields.len(), 6);
            let name = fields[0];
            let want_accept = fields[2] == "1";
            let data = (0..fields[5].len())
                .step_by(2)
                .map(|p| u8::from_str_radix(&fields[5][p..p + 2], 16).unwrap())
                .collect::<Vec<_>>();
            let format_index = match fields[1] {
                "msi" => {
                    assert_eq!(validate_completed_msi_log(&data), want_accept, "{name}");
                    assert_eq!(
                        check_plan_payload(
                            crate::PlanRule::Msi,
                            &[],
                            data.len() as u64,
                            std::io::Cursor::new(&data)
                        )
                        .unwrap(),
                        want_accept,
                        "{name}"
                    );
                    0
                }
                "minidump" => {
                    assert_eq!(validate_application_minidump(&data), want_accept, "{name}");
                    assert_eq!(
                        check_plan_payload(
                            crate::PlanRule::Dump,
                            &[],
                            data.len() as u64,
                            std::io::Cursor::new(&data)
                        )
                        .unwrap(),
                        want_accept,
                        "{name}"
                    );
                    1
                }
                "png" => {
                    let actual = inspect_wallpaper_png(&data);
                    let want_width = fields[3].parse().unwrap();
                    let want_height = fields[4].parse().unwrap();
                    assert_eq!(
                        actual,
                        want_accept.then_some(WallpaperPngInfo {
                            width: want_width,
                            height: want_height,
                        }),
                        "{name}"
                    );
                    2
                }
                kind => panic!("unknown format: {kind}"),
            };
            counts[format_index][usize::from(want_accept)] += 1;
        }
        assert!(counts.iter().all(|c| c[0] > 0 && c[1] > 0));
    }

    #[test]
    fn crc_checksum_known_value_and_short_inputs_are_total() {
        assert_eq!(crc32(b"123456789"), 0xcbf4_3926);
        for size in 0..57 {
            let bytes = vec![0xff; size];
            assert!(!validate_completed_msi_log(&bytes));
            assert!(!validate_application_minidump(&bytes));
            assert_eq!(inspect_wallpaper_png(&bytes), None);
        }
    }

    #[test]
    fn msi_samples_can_span_file_limit_without_reading_whole_body() {
        let mut bytes = b"=== Verbose logging started: date Build type: SHIP UNICODE Calling process: app ===\nMSI (c) (00:00) data\n".to_vec();
        let end = b"\n=== Verbose logging stopped: date ===\n";
        bytes.resize(2 * MIB - end.len(), b'X');
        bytes.extend_from_slice(end);
        assert!(validate_completed_msi_log(&bytes));
        bytes.push(b'\n');
        assert!(!validate_completed_msi_log(&bytes));
    }
}
