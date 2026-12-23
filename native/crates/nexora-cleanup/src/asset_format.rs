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
        #[cfg(windows)]
        crate::PlanRule::FirefoxHttp | crate::PlanRule::ChromiumHttp => {
            crate::windows::http_cache::matches(rule, leaf, file_length, input)
        }
        crate::PlanRule::Dump => minidump_fields(file_length, at),
        crate::PlanRule::NexoraLogArchive => {
            crate::rotated_log::complete_archive(file_length, input)
        }
        crate::PlanRule::NexoraImportStaging if (64..=12 * MIB as u64).contains(&file_length) => {
            let mut data = vec![0; file_length as usize];
            at(0, &mut data)?;
            Ok(inspect_wallpaper_png(&data).is_some())
        }
        crate::PlanRule::FirefoxThumb => {
            if rule.leaf(leaf).is_none() {
                return Ok(false);
            }
            firefox_thumbnail_chunks(file_length, input)
        }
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

pub(crate) fn firefox_thumbnail_name(name: &str) -> bool {
    name.strip_suffix(".png").is_some_and(|stem| {
        stem.len() == 32 && stem.bytes().all(|n| matches!(n, b'a'..=b'f' | b'0'..=b'9'))
    })
}

/// The existing Firefox thumbnail cleanup predicate is narrower than
/// WallpaperLibrary's general PNG preflight. Keep its file-name and chunk rules separate.
pub fn validate_firefox_thumbnail_png(name: &str, data: &[u8]) -> bool {
    firefox_thumbnail_name(name)
        && firefox_thumbnail_chunks(data.len() as u64, data).unwrap_or(false)
}

fn firefox_thumbnail_chunks(length: u64, mut input: impl std::io::Read) -> std::io::Result<bool> {
    if !(64..=(2 * MIB) as u64).contains(&length) {
        return Ok(false);
    }
    let mut header = [0; 8];
    input.read_exact(&mut header)?;
    if &header != b"\x89PNG\r\n\x1A\n" {
        return Ok(false);
    }
    let mut offset = 8;
    let mut buffer = [0; 8192];
    let mut seen_data = false;
    for chunk in 0..128 {
        if length - offset < 12 {
            return Ok(false);
        }
        input.read_exact(&mut header)?;
        let len = be_u32(&header) as usize;
        let kind = &header[4..];
        if len as u64 > length - offset - 12 {
            return Ok(false);
        }
        let allowed = if chunk == 0 {
            kind == b"IHDR" && len == 13
        } else {
            match kind {
                b"IDAT" => len > 0,
                b"IEND" => len == 0 && seen_data && offset + 12 == length,
                _ => {
                    !seen_data
                        && matches!(
                            (kind, len),
                            (b"sRGB", 1) | (b"gAMA", 4) | (b"cHRM", 32) | (b"pHYs", 9)
                        )
                }
            }
        };
        if !allowed {
            return Ok(false);
        }
        let mut crc = update_crc(u32::MAX, kind);
        let mut left = len;
        while left > 0 {
            let count = left.min(buffer.len());
            input.read_exact(&mut buffer[..count])?;
            crc = update_crc(crc, &buffer[..count]);
            left -= count;
        }
        if chunk == 0
            && (!(16..=2048).contains(&be_u32(&buffer[..13]))
                || !(16..=2048).contains(&be_u32(&buffer[4..13]))
                || buffer[8] != 8
                || !matches!(buffer[9], 2 | 6)
                || buffer[10..13] != [0, 0, 0])
        {
            return Ok(false);
        }
        let ends = kind == b"IEND";
        seen_data |= kind == b"IDAT";
        input.read_exact(&mut header[..4])?;
        if !crc != be_u32(&header) {
            return Ok(false);
        }
        offset += 12 + len as u64;
        if ends {
            return Ok(true);
        }
    }
    Ok(false)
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
    !update_crc(u32::MAX, bytes)
}

fn update_crc(mut crc: u32, bytes: &[u8]) -> u32 {
    for &byte in bytes {
        crc = (crc >> 8) ^ CRC_TABLE[((crc ^ u32::from(byte)) & 0xFF) as usize];
    }
    crc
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
    fn unfinished_wallpaper_import_plan_accepts_only_exact_name_and_complete_png() {
        let rule = crate::PlanRule::NexoraImportStaging;
        let leaf: Vec<u16> = ".import-00000000000000000000000000000001.tmp"
            .encode_utf16()
            .collect();
        assert!(rule.leaf(&leaf).is_some());
        for excluded in [
            ".import-0000000000000000000000000000000G.tmp",
            "wall-test.png",
            ".pending-123.tmp",
        ] {
            assert!(
                rule.leaf(&excluded.encode_utf16().collect::<Vec<_>>())
                    .is_none()
            );
        }
        let mut png = Vec::new();
        const FIXTURE: [u8; 83] = [
            137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82, 0, 0, 0, 32, 0, 0, 0, 32,
            8, 6, 0, 0, 0, 115, 122, 122, 244, 0, 0, 0, 26, 73, 68, 65, 84, 120, 156, 237, 193, 1,
            1, 0, 0, 0, 130, 32, 255, 175, 110, 72, 64, 1, 0, 0, 0, 239, 6, 16, 32, 0, 1, 25, 67,
            52, 238, 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130,
        ];
        png.extend_from_slice(&FIXTURE);
        let probe = |data: &[u8]| {
            check_plan_payload(rule, &leaf, data.len() as u64, std::io::Cursor::new(data)).unwrap()
        };
        assert!(probe(&png));
        png[70] ^= 1;
        assert!(!probe(&png));
        assert!(!probe(&png[..48]));
    }

    #[test]
    fn firefox_thumbnail_slices_validate_bounded_chunks_and_final_crc() {
        const NAME: &str = "0123456789abcdef0123456789abcdef.png";
        fn append(out: &mut Vec<u8>, kind: &[u8; 4], bytes: &[u8]) {
            out.extend_from_slice(&(bytes.len() as u32).to_be_bytes());
            let start = out.len();
            out.extend_from_slice(kind);
            out.extend_from_slice(bytes);
            out.extend_from_slice(&crc32(&out[start..]).to_be_bytes());
        }
        let mut image = b"\x89PNG\r\n\x1a\n".to_vec();
        append(
            &mut image,
            b"IHDR",
            &[0, 0, 0, 32, 0, 0, 0, 32, 8, 6, 0, 0, 0],
        );
        append(&mut image, b"IDAT", &[17; 8221]); // Structural fixture; pixels are never decoded.
        append(&mut image, b"IEND", &[]);
        let leaf: Vec<u16> = NAME.encode_utf16().collect();
        let probe = |data: &[u8]| {
            check_plan_payload(
                crate::PlanRule::FirefoxThumb,
                &leaf,
                data.len() as u64,
                std::io::Cursor::new(data),
            )
            .unwrap()
        };
        assert!(probe(&image));
        assert!(validate_firefox_thumbnail_png(NAME, &image));
        image[400] ^= 1;
        assert!(!probe(&image));
        image[400] ^= 1;
        image.push(0);
        assert!(!probe(&image));
        assert!(!validate_firefox_thumbnail_png("ordinary.png", &image));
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
