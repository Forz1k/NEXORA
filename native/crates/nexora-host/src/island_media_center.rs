//! Offline, dependency-free media values. No paths, network, audio samples or global state.
const TICKS_PER_MS: i64 = 10_000;
const MAX_TICKS: i64 = 7 * 24 * 3600 * 1000 * TICKS_PER_MS;

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct Timeline {
    start: i64,
    end: i64,
    position: i64,
    seek: Option<(i64, i64)>,
}
impl Timeline {
    /// Data is sampled from Windows, not extrapolated from paint timer frames.
    pub fn from_ticks(
        start: i64,
        end: i64,
        position: i64,
        window: Option<(i64, i64)>,
    ) -> Option<Self> {
        if start < 0 || end <= start || end > MAX_TICKS || !(start..=end).contains(&position) {
            return None;
        }
        let seek = window.filter(|&(a, b)| start <= a && a < b && b <= end);
        Some(Self {
            start,
            end,
            position,
            seek,
        })
    }
    pub fn elapsed_ms(&self) -> i64 {
        (self.position - self.start) / TICKS_PER_MS
    }
    pub fn duration_ms(&self) -> i64 {
        (self.end - self.start) / TICKS_PER_MS
    }
    pub fn remaining_ms(&self) -> i64 {
        (self.end - self.position) / TICKS_PER_MS
    }
    pub fn seek_window_ms(&self) -> Option<(i64, i64)> {
        let (a, b) = self.seek?;
        let min = (a - self.start + TICKS_PER_MS - 1) / TICKS_PER_MS;
        let max = (b - self.start) / TICKS_PER_MS;
        (min <= max).then_some((min, max))
    }
    /// elapsed_ms is item-relative, not an absolute WinRT timeline tick.
    /// Refuse instead of silently clamping stale/out-of-range intentions.
    pub fn seek_ticks(&self, elapsed_ms: i64) -> Option<i64> {
        let (a, b) = self.seek_window_ms()?;
        if !(a..=b).contains(&elapsed_ms) {
            return None;
        }
        self.start
            .checked_add(elapsed_ms.checked_mul(TICKS_PER_MS)?)
    }
    pub fn same_item_extent(&self, other: &Self) -> bool {
        self.start == other.start && self.end == other.end
    }
}

pub const MAX_LYRICS_BYTES: usize = 64 * 1024;
const MAX_ROWS: usize = 512;
const MAX_LINE_CHARS: usize = 384;
const MAX_OFFSET_MS: i64 = 60_000;
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Format {
    Plain,
    Lrc,
}
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Line {
    pub at_ms: Option<i64>,
    pub text: String,
}
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Lyrics {
    pub lines: Vec<Line>,
    pub offset_ms: i64,
    timed: bool,
}
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum LyricsError {
    Size,
    Encoding,
    UnsafeText,
    Syntax,
    DuplicateTime,
    NoLines,
}
impl Lyrics {
    /// Explicit owner-selected UTF-8 bytes only. Markup/URLs are never interpreted.
    /// In LRC, positive [offset] advances the displayed text; manual offset adds to it.
    pub fn parse(bytes: &[u8], format: Format) -> Result<Self, LyricsError> {
        if bytes.is_empty() || bytes.len() > MAX_LYRICS_BYTES {
            return Err(LyricsError::Size);
        }
        let input = std::str::from_utf8(bytes)
            .map_err(|_| LyricsError::Encoding)?
            .trim_start_matches('\u{feff}');
        let mut lines = Vec::new();
        let mut offset = None;
        for (index, raw) in input.lines().enumerate() {
            if index >= MAX_ROWS || raw.chars().take(MAX_LINE_CHARS + 1).count() > MAX_LINE_CHARS {
                return Err(LyricsError::Size);
            }
            if raw.chars().any(|c| c.is_control() && c!='\t' || matches!(c,'\u{061c}'|'\u{200e}'|'\u{200f}'|'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}')){
                return Err(LyricsError::UnsafeText)
            }
            let text = raw.trim();
            if text.is_empty() {
                continue;
            }
            if format == Format::Plain {
                lines.push(Line {
                    at_ms: None,
                    text: text.to_owned(),
                });
                continue;
            }
            if let Some(v) = text
                .strip_prefix("[offset:")
                .and_then(|t| t.strip_suffix(']'))
            {
                if offset.is_some() {
                    return Err(LyricsError::Syntax);
                }
                let n = v.trim().parse::<i64>().map_err(|_| LyricsError::Syntax)?;
                if !(-MAX_OFFSET_MS..=MAX_OFFSET_MS).contains(&n) {
                    return Err(LyricsError::Syntax);
                }
                offset = Some(n);
                continue;
            }
            if ["[ar:", "[al:", "[ti:", "[by:", "[re:", "[ve:", "[length:"]
                .iter()
                .any(|tag| text.starts_with(tag))
                && text.ends_with(']')
                && !text[1..text.len() - 1].contains(['[', ']'])
            {
                continue;
            }
            let mut rest = text;
            let mut times = Vec::new();
            while let Some(body) = rest.strip_prefix('[') {
                let (clock, tail) = body.split_once(']').ok_or(LyricsError::Syntax)?;
                times.push(parse_clock(clock).ok_or(LyricsError::Syntax)?);
                if times.len() > 16 {
                    return Err(LyricsError::Size);
                }
                rest = tail;
            }
            if times.is_empty() {
                return Err(LyricsError::Syntax);
            }
            if lines.len() + times.len() > MAX_ROWS {
                return Err(LyricsError::Size);
            }
            // An empty timestamped line explicitly clears the current line during an interlude.
            for at in times {
                lines.push(Line {
                    at_ms: Some(at),
                    text: rest.trim().to_owned(),
                })
            }
        }
        if !lines.iter().any(|line| !line.text.is_empty()) {
            return Err(LyricsError::NoLines);
        }
        if format == Format::Lrc {
            lines.sort_by_key(|line| line.at_ms);
            if lines.windows(2).any(|p| p[0].at_ms == p[1].at_ms) {
                return Err(LyricsError::DuplicateTime);
            }
        }
        Ok(Self {
            lines,
            offset_ms: offset.unwrap_or(0),
            timed: format == Format::Lrc,
        })
    }
    pub fn active_line(&self, elapsed_ms: i64, manual_offset_ms: i64) -> Option<usize> {
        if !self.timed
            || elapsed_ms < 0
            || !(-MAX_OFFSET_MS..=MAX_OFFSET_MS).contains(&manual_offset_ms)
        {
            return None;
        }
        let p = elapsed_ms
            .saturating_add(self.offset_ms)
            .saturating_add(manual_offset_ms);
        self.lines
            .partition_point(|line| line.at_ms.is_some_and(|at| at <= p))
            .checked_sub(1)
    }
}
fn parse_clock(s: &str) -> Option<i64> {
    let (minute, rest) = s.split_once(':')?;
    let (sec, frac) = match rest.split_once('.') {
        Some((sec, frac)) if !frac.is_empty() && frac.len() <= 3 => (sec, frac),
        Some(_) => return None,
        None => (rest, ""),
    };
    if minute.is_empty()
        || minute.len() > 3
        || sec.len() != 2
        || ![minute, sec, frac]
            .iter()
            .all(|v| v.bytes().all(|b| b.is_ascii_digit()))
    {
        return None;
    }
    let m = minute.parse::<i64>().ok()?;
    let s = sec.parse::<i64>().ok()?;
    if s >= 60 {
        return None;
    }
    let fraction = if frac.is_empty() {
        0
    } else {
        frac.parse::<i64>().ok()? * 10_i64.pow(3 - frac.len() as u32)
    };
    Some((m * 60 + s) * 1000 + fraction)
}
#[derive(Debug, Clone, Copy, Eq, PartialEq)]
pub struct Seek {
    pub generation: u64,
    pub elapsed_ms: i64,
}
/// Ephemeral only. cookie is the active, opt-in client instance, not an OS media id.
#[derive(Debug, Clone, Copy, Eq, PartialEq)]
pub struct TrackKey {
    pub client_cookie: usize,
    pub track_revision: u64,
}
#[derive(Default)]
pub struct LocalLyrics {
    attached: Option<(TrackKey, Lyrics)>,
}
impl LocalLyrics {
    /// The caller opened the exact owner-selected local file on a background thread.
    /// Only bounded bytes cross into this module; no paths, discovery, persistence or provider calls.
    pub fn load<R: std::io::Read>(reader: R, format: Format) -> Result<Lyrics, LyricsError> {
        let mut bytes = Vec::new();
        use std::io::Read;
        reader
            .take((MAX_LYRICS_BYTES + 1) as u64)
            .read_to_end(&mut bytes)
            .map_err(|_| LyricsError::Encoding)?;
        Lyrics::parse(&bytes, format)
    }
    pub fn attach(
        &mut self,
        requested: TrackKey,
        current: Option<TrackKey>,
        lyrics: Lyrics,
    ) -> bool {
        if Some(requested) != current
            || requested.client_cookie == 0
            || requested.track_revision == 0
        {
            return false;
        }
        self.attached = Some((requested, lyrics));
        true
    }
    /// Call on every published snapshot, disable, session close, or change of client.
    pub fn reconcile(&mut self, current: Option<TrackKey>) -> Option<&Lyrics> {
        if self
            .attached
            .as_ref()
            .is_some_and(|(key, _)| Some(*key) != current)
        {
            self.attached = None;
        }
        self.attached.as_ref().map(|(_, l)| l)
    }
}

#[derive(Debug, Default, Clone, Copy, PartialEq, Eq)]
pub enum MediaLayout {
    CoverOnly,
    #[default]
    Split,
    LyricsOnly,
}
#[derive(Debug, Default)]
pub struct LyricViewport {
    key: Option<TrackKey>,
    first_manual: Option<usize>,
    pub layout: MediaLayout,
}
#[derive(Debug, Eq, PartialEq)]
pub enum LyricFrame {
    Hidden,
    NoSource,
    Rows {
        range: std::ops::Range<usize>,
        active: Option<usize>,
        following: bool,
    },
}
impl LyricViewport {
    /// New track / consent revocation discards the participant's former scroll position.
    fn check_key(&mut self, key: Option<TrackKey>) {
        if self.key != key {
            self.key = key;
            self.first_manual = None;
        }
    }
    pub fn follow(&mut self) {
        self.first_manual = None;
    }
    pub fn frame(
        &mut self,
        key: Option<TrackKey>,
        doc: Option<&Lyrics>,
        elapsed_ms: Option<i64>,
        offset_ms: i64,
        rows: usize,
    ) -> LyricFrame {
        self.check_key(key);
        if self.layout == MediaLayout::CoverOnly {
            return LyricFrame::Hidden;
        }
        let Some(doc) = doc.filter(|d| key.is_some() && !d.lines.is_empty()) else {
            self.first_manual = None;
            return LyricFrame::NoSource;
        };
        let rows = rows.clamp(1, 24).min(doc.lines.len());
        let active = elapsed_ms.and_then(|p| doc.active_line(p, offset_ms));
        let anchor = self
            .first_manual
            .unwrap_or_else(|| active.unwrap_or(0).saturating_sub(rows / 2));
        let first = anchor.min(doc.lines.len() - rows);
        LyricFrame::Rows {
            range: first..first + rows,
            active,
            following: self.first_manual.is_none(),
        }
    }
    /// A native wheel/keyboard event moves only this viewport; no seek, audio or provider actions.
    pub fn scroll(
        &mut self,
        key: Option<TrackKey>,
        doc: Option<&Lyrics>,
        elapsed_ms: Option<i64>,
        offset_ms: i64,
        rows: usize,
        delta: isize,
    ) {
        if delta == 0 {
            return;
        }
        if let LyricFrame::Rows { range, .. } = self.frame(key, doc, elapsed_ms, offset_ms, rows) {
            let max = doc.map_or(0, |d| d.lines.len().saturating_sub(range.len()));
            self.first_manual = Some(range.start.saturating_add_signed(delta).min(max));
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn real_ranges_not_fabricated() {
        let t = Timeline::from_ticks(20_000, 70_000, 41_000, Some((30_001, 60_999))).unwrap();
        assert_eq!(
            (t.elapsed_ms(), t.duration_ms(), t.remaining_ms()),
            (2, 5, 2)
        );
        assert_eq!(t.seek_window_ms(), Some((2, 4)));
        assert_eq!(t.seek_ticks(2), Some(40_000));
        assert_eq!(t.seek_ticks(1), None);
        assert_eq!(t.seek_ticks(i64::MAX), None);
        assert!(Timeline::from_ticks(0, 0, 0, None).is_none());
        assert!(Timeline::from_ticks(0, 12, 13, None).is_none());
        assert_eq!(
            Timeline::from_ticks(0, 500, 400, Some((600, 700)))
                .unwrap()
                .seek_ticks(0),
            None
        );
    }
    #[test]
    fn owner_text_stays_plain() {
        let l = Lyrics::parse(
            "Строка для локальной проверки\n[00:01] обычный текст".as_bytes(),
            Format::Plain,
        )
        .unwrap();
        assert_eq!(l.lines.len(), 2);
        assert!(l.active_line(5000, 0).is_none());
        assert!(Lyrics::parse(b"\xff", Format::Plain).is_err());
        assert!(Lyrics::parse("a\u{202e}b".as_bytes(), Format::Plain).is_err());
        assert!(Lyrics::parse(&vec![b'x'; MAX_LYRICS_BYTES + 1], Format::Plain).is_err());
    }
    #[test]
    fn synced_multitag_sorted_offset_and_blank_interval() {
        let t=Lyrics::parse(b"[ti:Silent test]\n[00:05.25]Second test marker\n[00:01][00:12.100]First test marker\n[00:10.0]\n[offset:+250]",Format::Lrc).unwrap();
        assert_eq!(t.active_line(749, 0), None);
        assert_eq!(t.active_line(750, 0), Some(0));
        assert_eq!(t.active_line(4999, 0), Some(0));
        assert_eq!(t.active_line(5000, 0), Some(1));
        assert_eq!(t.active_line(10000, -250), Some(2));
        assert!(t.lines[2].text.is_empty());
        assert_eq!(t.active_line(12200, -250), Some(3));
        assert_eq!(t.active_line(12000, 65000), None);
    }
    #[test]
    fn owner_import_bounded_and_revocable() {
        let a = TrackKey {
            client_cookie: 3,
            track_revision: 1,
        };
        let b = TrackKey {
            client_cookie: 3,
            track_revision: 2,
        };
        let c = TrackKey {
            client_cookie: 4,
            track_revision: 1,
        };
        let read = || LocalLyrics::load(&b"Independent silent test"[..], Format::Plain).unwrap();
        let mut l = LocalLyrics::default();
        assert!(!l.attach(a, Some(b), read()));
        assert!(l.reconcile(Some(b)).is_none());
        assert!(l.attach(a, Some(a), read()));
        assert!(l.reconcile(Some(a)).is_some());
        assert!(l.reconcile(Some(c)).is_none());
        assert!(l.reconcile(Some(a)).is_none());
        assert!(LocalLyrics::load(std::io::repeat(65), Format::Plain).is_err());
    }
    #[test]
    fn bad_time_and_bounds_declined() {
        for x in [
            "[00:60]bad",
            "[00:06.]bad",
            "[00:07.5555]bad",
            "[00:01]a\n[00:01.000]b",
            "[offset:4]\n[offset:4]\n[00:00]x",
            "[offset:-60001]\n[00:00]x",
            "[01:x]bad",
            "x",
        ] {
            assert!(Lyrics::parse(x.as_bytes(), Format::Lrc).is_err(), "{x}");
        }
        assert!(Lyrics::parse(("a".repeat(385)).as_bytes(), Format::Plain).is_err());
        assert!(Lyrics::parse("[00:01]".repeat(17).as_bytes(), Format::Lrc).is_err());
    }

    #[test]
    fn lyric_window_follows_manually_scrolls_returns_and_resets() {
        let track = Some(TrackKey {
            client_cookie: 1,
            track_revision: 4,
        });
        let doc = Lyrics::parse(
            b"[00:01]a\n[00:02]b\n[00:03]c\n[00:04]d\n[00:05]e",
            Format::Lrc,
        )
        .unwrap();
        let mut view = LyricViewport::default();
        assert_eq!(
            view.frame(track, Some(&doc), Some(4000), 0, 3),
            LyricFrame::Rows {
                range: 2..5,
                active: Some(3),
                following: true
            }
        );
        view.scroll(track, Some(&doc), Some(4000), 0, 3, -9);
        assert_eq!(
            view.frame(track, Some(&doc), Some(5000), 0, 3),
            LyricFrame::Rows {
                range: 0..3,
                active: Some(4),
                following: false
            }
        );
        view.follow();
        assert_eq!(
            view.frame(track, Some(&doc), Some(5000), 0, 3),
            LyricFrame::Rows {
                range: 2..5,
                active: Some(4),
                following: true
            }
        );
        view.layout = MediaLayout::CoverOnly;
        assert_eq!(
            view.frame(track, Some(&doc), None, 0, 3),
            LyricFrame::Hidden
        );
        view.layout = MediaLayout::LyricsOnly;
        assert_eq!(view.frame(None, None, None, 0, 3), LyricFrame::NoSource);
        assert_eq!(
            view.frame(track, Some(&doc), None, 0, 3),
            LyricFrame::Rows {
                range: 0..3,
                active: None,
                following: true
            }
        );
    }
}
