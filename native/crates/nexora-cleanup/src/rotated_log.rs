//! Published NEXORA LocalLog archive shape; no event values leave the scanner.
use std::io::{self, Read};

pub(crate) const MIN_BYTES: u64 = 128 * 1024;
pub(crate) const MAX_BYTES: u64 = 256 * 1024;

// No CR, partial line, XML, expandable links, non-ASCII text, or duplicate format accepted.
// Bound each event independently. The source of a file is still its pinned owned path.
pub(crate) fn complete_archive(length: u64, mut input: impl Read) -> io::Result<bool> {
    if !(MIN_BYTES..=MAX_BYTES).contains(&length) {
        return Ok(false);
    }
    let mut left = length as usize;
    let mut block = [0; 4096];
    let mut line = [0; 512];
    let mut used = 0;
    let mut known = false;
    while left != 0 {
        let n = left.min(block.len());
        input.read_exact(&mut block[..n])?;
        left -= n;
        for &byte in &block[..n] {
            if byte == b'\n' {
                let Some(recognized) = event_line(&line[..used]) else {
                    return Ok(false);
                };
                known |= recognized;
                used = 0;
            } else {
                if used == line.len() {
                    return Ok(false);
                }
                line[used] = byte;
                used += 1;
            }
        }
    }
    Ok(known && used == 0)
}

fn event_line(line: &[u8]) -> Option<bool> {
    if line.len() < 35 || line[33] != b' ' || !timestamp(&line[..33]) {
        return None;
    }
    let token = &line[34..];
    if !token[0].is_ascii_alphabetic()
        || !token
            .iter()
            .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'_' | b'.' | b'-'))
    {
        return None;
    }
    Some(
        [
            b"settings_".as_slice(),
            b"wallpaper_",
            b"preview_cache_clean_",
            b"gaming_",
        ]
        .iter()
        .any(|prefix| token.starts_with(prefix) && token.len() > prefix.len()),
    )
}

fn timestamp(s: &[u8]) -> bool {
    if [4, 7, 10, 13, 16, 19]
        .into_iter()
        .zip(*b"--T::.")
        .any(|(i, b)| s[i] != b)
        || &s[27..] != b"+00:00"
        || [0..4, 5..7, 8..10, 11..13, 14..16, 17..19, 20..27]
            .into_iter()
            .any(|r| !s[r].iter().all(u8::is_ascii_digit))
    {
        return false;
    }
    let number = |a, b| {
        s[a..b]
            .iter()
            .fold(0u32, |n, d| n * 10 + u32::from(d - b'0'))
    };
    let (year, month, day) = (number(0, 4), number(5, 7), number(8, 10));
    let days = match month {
        2 if year.is_multiple_of(4) && (!year.is_multiple_of(100) || year.is_multiple_of(400)) => {
            29
        }
        2 => 28,
        4 | 6 | 9 | 11 => 30,
        1 | 3 | 5 | 7 | 8 | 10 | 12 => 31,
        _ => return false,
    };
    year != 0
        && (1..=days).contains(&day)
        && number(11, 13) < 24
        && number(14, 16) < 60
        && number(17, 19) < 60
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn exact_closed_owned_log_shape_has_bounded_fragments() {
        let line = b"2024-02-29T23:59:58.1234567+00:00 settings_Loaded\n";
        let data = line.repeat((MIN_BYTES as usize).div_ceil(line.len()));
        let valid = |d: &[u8]| complete_archive(d.len() as u64, d).unwrap();
        assert!(valid(&data));
        assert!(!valid(&data[..data.len() - 1]));
        let mut bad = data.clone();
        bad[3] = b'3';
        assert!(!valid(&bad));
        let bad = b"2024-02-29T23:59:58.1234567+00:00 unrelated_event\n".repeat(3000);
        assert!(!valid(&bad));
        let mut bad = data.clone();
        bad[35] = b'/';
        assert!(!valid(&bad));
        assert!(!complete_archive(MAX_BYTES + 1, data.as_slice()).unwrap());
        assert!(complete_archive(data.len() as u64, &data[..4096]).is_err());
    }
}
