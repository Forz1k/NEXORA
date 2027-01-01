//! Future private clipboard worker protocol fence. Pure, no process launch / I/O.
//! Intended for a one-request broker, with a private owned job and exact process
//! generation validated outside this module. No named/public protocol routes.
#![allow(dead_code)]
use std::time::{Duration, Instant};
pub(crate) const HEADER: usize = 40;
pub(crate) const MAX_PATH: usize = 1024;
pub(crate) const MAX_TEXT: usize = 4096 * 3;
pub(crate) const MAX_REPLY: usize = HEADER + 2 + MAX_PATH + MAX_TEXT;
const READ: u8 = 1;
const COPY: u8 = 2;
const RESPONSE: u8 = 0x81;
const COPY_RESPONSE: u8 = 0x82;
const IMAGE_RESPONSE: u8 = 0x83;
const LIMIT: Duration = Duration::from_millis(500);
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Identity {
    pub(crate) generation: u64,
    pub(crate) epoch: u64,
    pub(crate) sequence: u32,
    pub(crate) id: u64,
}
impl Identity {
    fn header(self, op: u8, result: u8, len: usize) -> [u8; HEADER] {
        let mut h = [0; HEADER];
        h[..4].copy_from_slice(b"NXCB");
        h[4] = 1;
        h[5] = op;
        h[6] = result;
        h[8..16].copy_from_slice(&self.generation.to_le_bytes());
        h[16..24].copy_from_slice(&self.epoch.to_le_bytes());
        h[24..28].copy_from_slice(&self.sequence.to_le_bytes());
        h[28..36].copy_from_slice(&self.id.to_le_bytes());
        h[36..40].copy_from_slice(&(len as u32).to_le_bytes());
        h
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum RejectCode {
    Source = 1,
    Private = 2,
    Unsupported = 3,
    Busy = 4,
    Size = 5,
    Sensitive = 6,
}
fn rejected(code: u8) -> Option<RejectCode> {
    Some(match code {
        1 => RejectCode::Source,
        2 => RejectCode::Private,
        3 => RejectCode::Unsupported,
        4 => RejectCode::Busy,
        5 => RejectCode::Size,
        6 => RejectCode::Sensitive,
        _ => return None,
    })
}
pub(crate) fn parse_read(
    frame: &[u8; HEADER],
    generation: u64,
    epoch: u64,
    next: u64,
) -> Option<Identity> {
    let id = Identity {
        generation,
        epoch,
        sequence: u32::from_le_bytes(frame[24..28].try_into().ok()?),
        id: next,
    };
    (generation != 0
        && epoch != 0
        && id.sequence != 0
        && next != 0
        && *frame == id.header(READ, 0, 0))
    .then_some(id)
}
pub(crate) fn rejection_frame(id: Identity, why: RejectCode) -> Vec<u8> {
    id.header(RESPONSE, why as u8, 0).to_vec()
}
pub(crate) fn accepted_frame(id: Identity, path: &str, text: &str) -> Option<Vec<u8>> {
    if path.is_empty()
        || path.len() > MAX_PATH
        || path.contains('\0')
        || text.is_empty()
        || text.len() > MAX_TEXT
        || text.contains('\0')
        || text.encode_utf16().count() > 4096
    {
        return None;
    }
    let len = 2 + path.len() + text.len();
    let mut b = Vec::with_capacity(HEADER + len);
    b.extend(id.header(RESPONSE, 0, len));
    b.extend((path.len() as u16).to_le_bytes());
    b.extend(path.as_bytes());
    b.extend(text.as_bytes());
    Some(b)
}
/// A bounded image result is never an accepted history text result. Exact
/// private read-response operation, same request identity, no image filename.
pub(crate) fn image_frame(
    id: Identity,
    path: &str,
    thumbnail: Option<&super::clipboard::Thumbnail>,
) -> Option<Vec<u8>> {
    if path.is_empty() || path.len() > MAX_PATH || path.contains('\0') {
        return None;
    }
    let bytes = thumbnail.map_or(0, |_| super::clipboard::THUMB_BYTES);
    let len = 2 + path.len() + bytes;
    let mut out = id.header(IMAGE_RESPONSE, 0, len).to_vec();
    out.extend((path.len() as u16).to_le_bytes());
    out.extend(path.as_bytes());
    if let Some(t) = thumbnail {
        for pixel in t.pixels() {
            out.extend(pixel.to_le_bytes());
        }
    }
    Some(out)
}
/// Separate exact op; no clipboard write can be interpreted as a read.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum CopyStatus {
    Copied = 1,
    Unavailable = 2,
    ClearedAfterFailure = 3,
}
pub(crate) fn parse_copy_header(
    frame: &[u8; HEADER],
    generation: u64,
    epoch: u64,
    next: u64,
) -> Option<(Identity, usize)> {
    let len = u32::from_le_bytes(frame[36..40].try_into().ok()?) as usize;
    let id = Identity {
        generation,
        epoch,
        sequence: 0,
        id: next,
    };
    (generation != 0
        && epoch != 0
        && next != 0
        && (9..=8 + MAX_TEXT).contains(&len)
        && *frame == id.header(COPY, 0, len))
    .then_some((id, len))
}
pub(crate) fn copy_payload(data: &[u8]) -> Option<(u64, &str)> {
    if !(9..=8 + MAX_TEXT).contains(&data.len()) {
        return None;
    }
    let entry = u64::from_le_bytes(data[..8].try_into().ok()?);
    let text = std::str::from_utf8(&data[8..]).ok()?;
    (entry != 0 && !text.contains('\0') && super::clipboard::valid_explicit_copy_text(text))
        .then_some((entry, text))
}
pub(crate) fn copy_response(id: Identity, status: CopyStatus) -> [u8; HEADER] {
    id.header(COPY_RESPONSE, status as u8, 0)
}
/// Intentionally lacks Debug; accepted text must not enter diagnostics.
/// Parent still revalidates text, current epoch, source/path policy, and
/// original event age before the History model receives it.
pub(crate) enum Reply<'a> {
    Accepted { path: &'a str, text: &'a str },
    Image { path: &'a str, thumbnail: &'a [u8] },
    Rejected(RejectCode),
    Retire,
}
#[derive(Clone, Copy)]
struct Pending {
    id: Identity,
    start: Instant,
    copy: bool,
}
pub(crate) struct Fence {
    generation: u64,
    epoch: u64,
    next: u64,
    pending: Option<Pending>,
    retired: bool,
}
impl Fence {
    /// Must be bound to an already assigned owned Job + exact process creation identity.
    pub(crate) fn new(generation: u64, epoch: u64) -> Option<Self> {
        if generation == 0 || epoch == 0 {
            return None;
        }
        Some(Self {
            generation,
            epoch,
            next: 1,
            pending: None,
            retired: false,
        })
    }
    pub(crate) fn retired(&self) -> bool {
        self.retired
    }
    pub(crate) fn deadline(&self) -> Option<Instant> {
        self.pending.and_then(|p| p.start.checked_add(LIMIT))
    }
    pub(crate) fn retire(&mut self) {
        self.pending = None;
        self.retired = true
    }
    /// Caller uses nonblocking single-slot send; if send fails, retire.
    pub(crate) fn issue(
        &mut self,
        epoch: u64,
        sequence: u32,
        now: Instant,
    ) -> Option<[u8; HEADER]> {
        if self.retired {
            return None;
        }
        if epoch != self.epoch || sequence == 0 {
            self.retire();
            return None;
        }
        if self.pending.is_some() {
            self.expire(epoch, now);
            return None;
        }
        let Some(next) = self.next.checked_add(1) else {
            self.retire();
            return None;
        };
        if now.checked_add(LIMIT).is_none() {
            self.retire();
            return None;
        }
        let id = Identity {
            generation: self.generation,
            epoch,
            sequence,
            id: self.next,
        };
        self.next = next;
        self.pending = Some(Pending {
            id,
            start: now,
            copy: false,
        });
        Some(id.header(READ, 0, 0))
    }
    pub(crate) fn issue_copy(
        &mut self,
        epoch: u64,
        entry: u64,
        text: &str,
        now: Instant,
    ) -> Option<Vec<u8>> {
        if self.retired {
            return None;
        }
        if epoch != self.epoch || entry == 0 || !super::clipboard::valid_explicit_copy_text(text) {
            self.retire();
            return None;
        }
        if self.pending.is_some() {
            self.expire(epoch, now);
            return None;
        }
        let Some(next) = self.next.checked_add(1) else {
            self.retire();
            return None;
        };
        if now.checked_add(LIMIT).is_none() {
            self.retire();
            return None;
        }
        let id = Identity {
            generation: self.generation,
            epoch,
            sequence: 0,
            id: self.next,
        };
        self.next = next;
        self.pending = Some(Pending {
            id,
            start: now,
            copy: true,
        });
        let mut data = id.header(COPY, 0, 8 + text.len()).to_vec();
        data.extend(entry.to_le_bytes());
        data.extend(text.as_bytes());
        Some(data)
    }
    pub(crate) fn accept_copy(
        &mut self,
        epoch: u64,
        now: Instant,
        frame: &[u8],
    ) -> Option<CopyStatus> {
        if self.expire(epoch, now) {
            return None;
        }
        let Some(p) = self.pending.take() else {
            self.retire();
            return None;
        };
        let status = match frame.get(6) {
            Some(1) => CopyStatus::Copied,
            Some(2) => CopyStatus::Unavailable,
            Some(3) => CopyStatus::ClearedAfterFailure,
            _ => {
                self.retire();
                return None;
            }
        };
        if !p.copy || frame != copy_response(p.id, status) {
            self.retire();
            return None;
        }
        Some(status)
    }
    pub(crate) fn expire(&mut self, epoch: u64, now: Instant) -> bool {
        if epoch != self.epoch
            || self.pending.is_some_and(|p| {
                now.checked_duration_since(p.start)
                    .is_none_or(|age| age >= LIMIT)
            })
        {
            self.retire()
        }
        self.retired
    }
    pub(crate) fn accept<'a>(&mut self, epoch: u64, now: Instant, frame: &'a [u8]) -> Reply<'a> {
        if self.expire(epoch, now) {
            return Reply::Retire;
        }
        let Some(p) = self.pending.take() else {
            self.retire();
            return Reply::Retire;
        };
        if p.copy {
            self.retire();
            return Reply::Retire;
        }
        let result = Self::validate(p.id, frame);
        if matches!(result, Reply::Retire) {
            self.retire()
        }
        result
    }
    fn validate(id: Identity, f: &[u8]) -> Reply<'_> {
        if !(HEADER..=MAX_REPLY).contains(&f.len()) {
            return Reply::Retire;
        }
        let data = &f[HEADER..];
        if f[5] == IMAGE_RESPONSE {
            if f[..HEADER] != id.header(IMAGE_RESPONSE, 0, data.len()) || data.len() < 3 {
                return Reply::Retire;
            }
            let n = u16::from_le_bytes([data[0], data[1]]) as usize;
            if !(1..=MAX_PATH).contains(&n) || data.len() < 2 + n {
                return Reply::Retire;
            }
            let raw = &data[2..2 + n];
            let thumbnail = &data[2 + n..];
            if raw.contains(&0)
                || (!thumbnail.is_empty() && thumbnail.len() != super::clipboard::THUMB_BYTES)
            {
                return Reply::Retire;
            }
            if thumbnail.as_chunks::<4>().0.iter().any(|p| p[3] != 255) {
                return Reply::Retire;
            }
            return std::str::from_utf8(raw)
                .map_or(Reply::Retire, |path| Reply::Image { path, thumbnail });
        }
        if f[..HEADER] != id.header(RESPONSE, f[6], data.len()) {
            return Reply::Retire;
        }
        if f[6] != 0 {
            if !data.is_empty() {
                return Reply::Retire;
            }
            return rejected(f[6]).map_or(Reply::Retire, Reply::Rejected);
        }
        if data.len() < 3 {
            return Reply::Retire;
        }
        let path_len = u16::from_le_bytes([data[0], data[1]]) as usize;
        if !(1..=MAX_PATH).contains(&path_len) || data.len() < 2 + path_len {
            return Reply::Retire;
        }
        let path = &data[2..2 + path_len];
        let text = &data[2 + path_len..];
        if text.is_empty() || text.len() > MAX_TEXT || path.contains(&0) || text.contains(&0) {
            return Reply::Retire;
        }
        let (Ok(path), Ok(text)) = (std::str::from_utf8(path), std::str::from_utf8(text)) else {
            return Reply::Retire;
        };
        if text.encode_utf16().count() > 4096 {
            return Reply::Retire;
        }
        Reply::Accepted { path, text }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn fixture() -> Fence {
        Fence::new(123, 7).unwrap()
    }
    fn reply(mut req: [u8; HEADER], code: u8, body: &[u8]) -> Vec<u8> {
        req[5] = RESPONSE;
        req[6] = code;
        req[36..40].copy_from_slice(&(body.len() as u32).to_le_bytes());
        req.into_iter().chain(body.iter().copied()).collect()
    }
    #[test]
    fn single_inflight_and_valid_borrowed_payload() {
        let mut f = fixture();
        let n = Instant::now();
        let req = f.issue(7, 9, n).unwrap();
        assert!(f.issue(7, 10, n).is_none());
        assert_eq!(f.deadline(), Some(n + LIMIT));
        let mut body = vec![3, 0, b'x', b'.', b'e'];
        body.extend(b"synthetic words");
        let reply = reply(req, 0, &body);
        assert!(matches!(
            f.accept(7, n, &reply),
            Reply::Accepted {
                path: "x.e",
                text: "synthetic words"
            }
        ));
        assert!(!f.retired());
        assert!(f.deadline().is_none());
        assert!(f.issue(7, 10, n).is_some());
    }
    #[test]
    fn deadline_cancels_late_replies() {
        let mut f = fixture();
        let n = Instant::now();
        let req = f.issue(7, 9, n).unwrap();
        assert!(f.expire(7, n + LIMIT));
        assert!(matches!(
            f.accept(7, n + LIMIT, &reply(req, 1, &[])),
            Reply::Retire
        ));
        assert!(f.issue(7, 10, n + LIMIT).is_none());
    }
    #[test]
    fn stale_epoch_generation_sequence_request_rejected() {
        for i in [8, 16, 24, 28] {
            let mut f = fixture();
            let n = Instant::now();
            let req = f.issue(7, 9, n).unwrap();
            let mut r = reply(req, 1, &[]);
            r[i] ^= 1;
            assert!(matches!(f.accept(7, n, &r), Reply::Retire));
            assert!(f.retired());
        }
        let mut f = fixture();
        let n = Instant::now();
        let req = f.issue(7, 9, n).unwrap();
        assert!(matches!(f.accept(8, n, &reply(req, 1, &[])), Reply::Retire));
    }
    #[test]
    fn rejection_no_payload_and_duplicate_reply_ends_session() {
        let mut f = fixture();
        let n = Instant::now();
        let req = f.issue(7, 9, n).unwrap();
        let r = reply(req, 2, &[]);
        assert!(matches!(
            f.accept(7, n, &r),
            Reply::Rejected(RejectCode::Private)
        ));
        assert!(matches!(f.accept(7, n, &r), Reply::Retire));
        let mut f = fixture();
        let req = f.issue(7, 9, n).unwrap();
        assert!(matches!(
            f.accept(7, n, &reply(req, 2, b"unexpected")),
            Reply::Retire
        ));
    }
    #[test]
    fn malformed_bounds_reserved_and_clock_fail_closed() {
        let n = Instant::now();
        for body in [
            vec![],
            vec![255, 255, b'x'],
            vec![1, 0, b'x', 255],
            vec![1, 0, b'x', 0],
            vec![0, 0, b'x'],
        ] {
            let mut f = fixture();
            let req = f.issue(7, 9, n).unwrap();
            assert!(matches!(
                f.accept(7, n, &reply(req, 0, &body)),
                Reply::Retire
            ));
        }
        for i in [0, 4, 5, 7, 36] {
            let mut f = fixture();
            let req = f.issue(7, 9, n).unwrap();
            let mut r = reply(req, 1, &[]);
            r[i] ^= 1;
            assert!(matches!(f.accept(7, n, &r), Reply::Retire));
        }
        let mut f = fixture();
        let req = f.issue(7, 9, n).unwrap();
        let r = reply(req, 0, &vec![0; MAX_REPLY]);
        assert!(matches!(f.accept(7, n, &r), Reply::Retire));
        let mut f = fixture();
        let req = f.issue(7, 9, n).unwrap();
        assert!(matches!(
            f.accept(7, n - Duration::from_millis(1), &reply(req, 1, &[])),
            Reply::Retire
        ));
    }

    #[test]
    fn bounded_image_reply_has_exact_request_and_separate_operation() {
        use super::super::clipboard::{THUMB_BYTES, Thumbnail};
        let n = Instant::now();
        let mut f = fixture();
        let request = f.issue(7, 9, n).unwrap();
        let id = parse_read(&request, 123, 7, 1).unwrap();
        let t = Thumbnail::from_wire(&vec![0xff; THUMB_BYTES]).unwrap();
        let bytes = image_frame(id, r"C:\Tools\Editor.exe", Some(&t)).unwrap();
        assert!(
            matches!(f.accept(7,n,&bytes),Reply::Image{path:r"C:\Tools\Editor.exe",thumbnail} if thumbnail.len()==THUMB_BYTES)
        );
        assert!(matches!(f.accept(7, n, &bytes), Reply::Retire));
        let mut f = fixture();
        let req = f.issue(7, 9, n).unwrap();
        let id = parse_read(&req, 123, 7, 1).unwrap();
        let label = image_frame(id, r"C:\Tools\Editor.exe", None).unwrap();
        assert!(matches!(f.accept(7,n,&label),Reply::Image{thumbnail,..} if thumbnail.is_empty()));
        let mut f = fixture();
        let req = f.issue(7, 9, n).unwrap();
        let id = parse_read(&req, 123, 7, 1).unwrap();
        let mut invalid = image_frame(id, "x", Some(&t)).unwrap();
        *invalid.last_mut().unwrap() = 0;
        assert!(matches!(f.accept(7, n, &invalid), Reply::Retire));
        let mut f = fixture();
        let _ = f.issue(7, 10, n).unwrap();
        assert!(matches!(f.accept(7, n, &bytes), Reply::Retire));
    }
    #[test]
    fn copy_op_uses_one_exact_entry_and_never_accepts_read_reply() {
        let now = Instant::now();
        let mut f = fixture();
        let req = f
            .issue_copy(7, 42, "NEXORA synthetic copy words", now)
            .unwrap();
        let header = req[..HEADER].try_into().unwrap();
        let (id, len) = parse_copy_header(header, 123, 7, 1).unwrap();
        assert_eq!(len, req.len() - HEADER);
        assert_eq!(
            copy_payload(&req[HEADER..]),
            Some((42, "NEXORA synthetic copy words"))
        );
        assert!(parse_read(header, 123, 7, 1).is_none());
        assert!(f.issue(7, 9, now).is_none());
        assert_eq!(
            f.accept_copy(7, now, &copy_response(id, CopyStatus::Copied)),
            Some(CopyStatus::Copied)
        );
        assert!(
            f.accept_copy(7, now, &copy_response(id, CopyStatus::Copied))
                .is_none()
        );
        assert!(f.retired());
    }
    #[test]
    fn copy_malformed_sensitive_epoch_and_timeout_fail_closed() {
        let now = Instant::now();
        let mut f = fixture();
        assert!(f.issue_copy(7, 1, "password=secret", now).is_none());
        assert!(f.retired());
        let mut f = fixture();
        let req = f.issue_copy(7, 42, "safe synthetic text", now).unwrap();
        let (id, _) = parse_copy_header(req[..HEADER].try_into().unwrap(), 123, 7, 1).unwrap();
        assert_eq!(
            f.accept_copy(7, now + LIMIT, &copy_response(id, CopyStatus::Copied)),
            None
        );
        let mut f = fixture();
        let req = f.issue_copy(7, 4, "safe synthetic text", now).unwrap();
        let (id, _) = parse_copy_header(req[..HEADER].try_into().unwrap(), 123, 7, 1).unwrap();
        assert!(
            f.accept_copy(8, now, &copy_response(id, CopyStatus::Copied))
                .is_none()
        );
        for bytes in [vec![0; 9], vec![255; 12], vec![1, 2, 3]] {
            assert!(copy_payload(&bytes).is_none());
        }
        assert!(parse_copy_header(req[..HEADER].try_into().unwrap(), 456, 7, 1).is_none());
    }
}
