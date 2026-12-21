//! Read-only probes for two ordinary browser HTTP cache formats. Uses only the
//! original pinned file; cache keys and response metadata never leave this scope.
use crate::PlanRule;
use std::io::{self, Read, Seek, SeekFrom};
use std::ptr;

#[link(name = "bcrypt")]
unsafe extern "system" {
    fn BCryptOpenAlgorithmProvider(
        h: *mut *mut std::ffi::c_void,
        id: *const u16,
        implementation: *const u16,
        flags: u32,
    ) -> i32;
    fn BCryptHash(
        h: *mut std::ffi::c_void,
        secret: *const u8,
        ns: u32,
        data: *const u8,
        n: u32,
        out: *mut u8,
        len: u32,
    ) -> i32;
    fn BCryptCloseAlgorithmProvider(h: *mut std::ffi::c_void, flags: u32) -> i32;
}

// Cache-key fingerprints only, not a publisher signature or an authorization.
fn digest<const N: usize>(id: &[u16], key: &[u8]) -> io::Result<[u8; N]> {
    let n = u32::try_from(key.len()).map_err(|_| io::Error::other("key length"))?;
    let mut handle = ptr::null_mut();
    // SAFETY: algorithm strings below are static and NUL terminated; handle is a writable slot.
    if unsafe { BCryptOpenAlgorithmProvider(&mut handle, id.as_ptr(), ptr::null(), 0) } < 0
        || handle.is_null()
    {
        return Err(io::Error::other("CNG unavailable"));
    }
    let mut out = [0; N];
    // SAFETY: provider returned a valid owned handle, input and fixed-size output are disjoint.
    let result = unsafe {
        BCryptHash(
            handle,
            ptr::null(),
            0,
            key.as_ptr(),
            n,
            out.as_mut_ptr(),
            N as u32,
        )
    };
    // SAFETY: this synchronous call is over; release our live provider exactly once.
    let closed = unsafe { BCryptCloseAlgorithmProvider(handle, 0) };
    if result < 0 || closed < 0 {
        Err(io::Error::other("CNG fingerprint unavailable"))
    } else {
        Ok(out)
    }
}

const SHA1: &[u16] = &[83, 72, 65, 49, 0];
const SHA256: &[u16] = &[83, 72, 65, 50, 53, 54, 0];
fn be(b: &[u8]) -> u32 {
    u32::from_be_bytes(b[..4].try_into().unwrap())
}
fn le(b: &[u8]) -> u32 {
    u32::from_le_bytes(b[..4].try_into().unwrap())
}
fn le64(b: &[u8]) -> u64 {
    u64::from_le_bytes(b[..8].try_into().unwrap())
}

fn ordinary_url(url: &[u8], origin: bool) -> bool {
    let Some(rest) = url
        .strip_prefix(b"https://")
        .or_else(|| url.strip_prefix(b"http://"))
    else {
        return false;
    };
    let slash = rest.iter().position(|c| *c == b'/').unwrap_or(rest.len());
    if (!origin && slash == rest.len()) || (origin && slash != rest.len()) {
        return false;
    }
    let authority = &rest[..slash];
    let mut parts = authority.split(|c| *c == b':');
    let host = parts.next().unwrap_or_default();
    if let Some(port) = parts.next()
        && (parts.next().is_some()
            || port.is_empty()
            || port.len() > 5
            || !port.iter().all(u8::is_ascii_digit)
            || std::str::from_utf8(port)
                .ok()
                .and_then(|v| v.parse::<u16>().ok())
                .is_none_or(|v| v == 0))
    {
        return false;
    }
    (1..=253).contains(&host.len())
        && host.split(|c| *c == b'.').all(|label| {
            (1..=63).contains(&label.len())
                && label[0] != b'-'
                && label[label.len() - 1] != b'-'
                && label
                    .iter()
                    .all(|c| c.is_ascii_alphanumeric() || *c == b'-')
        })
        && rest[slash..]
            .iter()
            .all(|c| (33..=126).contains(c) && !matches!(c, b'\\' | b'#'))
}

fn simple_key(key: &[u8], rule: PlanRule) -> bool {
    let prefix: &[u8] = if rule == PlanRule::FirefoxHttp {
        b":"
    } else {
        b"1/0/"
    };
    let Some(url) = key.strip_prefix(prefix) else {
        return false;
    };
    // Ordinary unpartitioned key or exactly one/two HTTP origins in the
    // documented Chromium _dk_ field. Never accept arbitrary namespace strings.
    if rule == PlanRule::ChromiumHttp
        && let Some(partition) = url.strip_prefix(b"_dk_")
    {
        let fields: Vec<_> = partition.split(|v| *v == b' ').take(4).collect();
        return matches!(fields.len(), 2 | 3)
            && ordinary_url(fields.last().copied().unwrap_or_default(), false)
            && fields[..fields.len() - 1]
                .iter()
                .all(|f| ordinary_url(f, true));
    }
    ordinary_url(url, false)
}

pub(crate) fn matches(
    rule: PlanRule,
    leaf: &[u16],
    length: u64,
    mut f: impl Read + Seek,
) -> io::Result<bool> {
    if !(100..=32 * 1024 * 1024).contains(&length) {
        return Ok(false);
    }
    let Some(name) = rule.leaf(leaf) else {
        return Ok(false);
    };
    let name = &name[..leaf.len()];
    let mut b = [0u8; 32];
    if rule == PlanRule::FirefoxHttp {
        f.seek(SeekFrom::Start(length - 4))?;
        f.read_exact(&mut b[..4])?;
        let offset = u64::from(be(&b));
        let header = offset + 4 + 2 * offset.div_ceil(262144);
        if header + 33 >= length - 4 || length - offset > 1024 * 1024 {
            return Ok(false);
        }
        f.seek(SeekFrom::Start(header))?;
        f.read_exact(&mut b)?;
        let n = be(&b[24..]) as usize;
        if be(&b) != 3
            || be(&b[28..]) != 0
            || !(8..=4096).contains(&n)
            || header + 33 + n as u64 >= length - 4
        {
            return Ok(false);
        }
        let mut key = vec![0; n];
        f.read_exact(&mut key)?;
        f.read_exact(&mut b[..1])?;
        if b[0] != 0 || !simple_key(&key, rule) {
            return Ok(false);
        }
        let hash = digest::<20>(SHA1, &key)?;
        if !hash
            .iter()
            .zip(name.as_chunks::<2>().0)
            .all(|(byte, pair)| {
                u8::from_str_radix(std::str::from_utf8(pair).unwrap_or(""), 16).ok() == Some(*byte)
            })
        {
            return Ok(false);
        }
        let mut meta = vec![0; (length - 4 - header - 33 - n as u64) as usize];
        f.read_exact(&mut meta)?;
        let marker = b"response-head\0HTTP/";
        return Ok(meta.windows(marker.len()).any(|x| x == marker));
    }
    if rule != PlanRule::ChromiumHttp {
        return Ok(false);
    }
    f.read_exact(&mut b[..24])?;
    let n = le(&b[12..]) as usize;
    if le64(&b) != 0xfcfb6d1ba7725c30
        || le(&b[8..]) != 5
        || le(&b[20..]) != 0
        || !(8..=4096).contains(&n)
        || (104 + n) as u64 > length
    {
        return Ok(false);
    }
    let mut key = vec![0; n];
    f.read_exact(&mut key)?;
    if !simple_key(&key, rule) {
        return Ok(false);
    }
    let hash = digest::<20>(SHA1, &key)?;
    let named = std::str::from_utf8(&name[..16])
        .ok()
        .and_then(|s| u64::from_str_radix(s, 16).ok());
    if named != Some(le64(&hash)) {
        return Ok(false);
    }
    f.seek(SeekFrom::Start(length - 24))?;
    f.read_exact(&mut b[..24])?;
    let size = u64::from(le(&b[16..]));
    if le64(&b) != 0xf4fa6f45970d41d8
        || !matches!(le(&b[8..]), 2 | 3)
        || le(&b[20..]) != 0
        || !(1..=1048576).contains(&size)
        || 104 + n as u64 + size > length
    {
        return Ok(false);
    }
    f.seek(SeekFrom::Start(length - 56))?;
    f.read_exact(&mut b)?;
    if b != digest::<32>(SHA256, &key)? {
        return Ok(false);
    }
    f.seek(SeekFrom::Start(length - 80 - size))?;
    f.read_exact(&mut b[..24])?;
    Ok(le64(&b) == 0xf4fa6f45970d41d8 && le(&b[8..]) <= 1 && le(&b[20..]) == 0)
}
