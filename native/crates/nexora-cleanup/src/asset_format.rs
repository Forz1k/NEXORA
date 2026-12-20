//! Pure ports of the existing managed format probes; no path or deletion policy.

const MIB: usize = 1024 * 1024;
const MSI_SAMPLE: usize = 4096;

/// Recognize the completed English-language MSI verbose log accepted by
/// WindowsDiagnosticFiles.IsCompletedMsiLog. The report's provenance is not inferred.
pub fn validate_completed_msi_log(data: &[u8]) -> bool {
    if !(64..=2 * MIB).contains(&data.len()) {
        return false;
    }
    let unicode = data.starts_with(&[0xFF, 0xFE]);
    if unicode && !data.len().is_multiple_of(2) {
        return false;
    }
    let sample = data.len().min(MSI_SAMPLE);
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
    let head = decode(&data[..sample], unicode);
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
    let tail = decode(
        &data[data.len() - sample..],
        unicode && sample == data.len(),
    );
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
    const HEADER: u64 = 32;
    const ITEM: u64 = 12;
    if !(64..=32 * MIB).contains(&data.len()) || !data.starts_with(b"MDMP") {
        return false;
    }
    let header = &data[..HEADER as usize];
    let version = u16::from_le_bytes([header[4], header[5]]);
    let count = u64::from(le_u32(&header[8..]));
    let directory = u64::from(le_u32(&header[12..]));
    let flags = u64::from_le_bytes(header[24..32].try_into().unwrap());
    if version != 0xA793 || !(3..=256).contains(&count) || directory < HEADER || flags & !0x121 != 0
    {
        return false;
    }
    let directory_end = directory + count * ITEM;
    let file_length = data.len() as u64;
    if directory_end > file_length {
        return false;
    }
    let mut system = false;
    let mut modules = false;
    let mut exception = false;
    for item in data[directory as usize..directory_end as usize]
        .as_chunks::<12>()
        .0
    {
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
            return false;
        }
        match kind {
            4 => {
                if modules || size < 112 {
                    return false;
                }
                let count = u64::from(le_u32(&data[offset as usize..]));
                if count == 0 || 4 + count * 108 > size {
                    return false;
                }
                modules = true;
            }
            6 => {
                if exception || size < 168 {
                    return false;
                }
                exception = true;
            }
            7 => {
                if system || size < 56 {
                    return false;
                }
                system = true;
            }
            _ => {}
        }
    }
    system && modules && exception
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
                    0
                }
                "minidump" => {
                    assert_eq!(validate_application_minidump(&data), want_accept, "{name}");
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
