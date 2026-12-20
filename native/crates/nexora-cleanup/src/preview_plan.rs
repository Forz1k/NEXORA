//! Metadata observations for one owned preview-cache rule. Never grants deletion.
pub const PREVIEW_PLAN_BATCH: u32 = 128;
pub const PREVIEW_NAME_LEN: usize = 109;
#[cfg(any(windows, test))]
const MAX_SIZE: u64 = 256 * 1024 * 1024;

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct PreviewMeta {
    pub volume: u32,
    pub file_id: u64,
    pub modified_100ns: u64,
    pub logical_bytes: u64,
}

#[derive(Clone, Debug, Eq, PartialEq)]
pub struct PreviewRow {
    pub name: [u8; PREVIEW_NAME_LEN],
    pub meta: PreviewMeta,
}

#[cfg(any(windows, test))]
pub(super) fn normalized(name: &[u16], meta: PreviewMeta, cutoff: u64) -> Option<PreviewRow> {
    if meta.modified_100ns == 0
        || meta.modified_100ns >= cutoff
        || !(64..=MAX_SIZE).contains(&meta.logical_bytes)
    {
        return None;
    }
    Some(PreviewRow {
        name: preview_leaf(name)?,
        meta,
    })
}

#[cfg(any(windows, test))]
pub(super) fn preview_leaf(name: &[u16]) -> Option<[u8; PREVIEW_NAME_LEN]> {
    if name.len() != PREVIEW_NAME_LEN {
        return None;
    }
    let mut ascii = [0u8; PREVIEW_NAME_LEN];
    for (&unit, byte) in name.iter().zip(&mut ascii) {
        *byte = u8::try_from(unit).ok()?;
    }
    if !ascii.starts_with(b"preview-")
        || !ascii.ends_with(b".mp4")
        || ascii[40] != b'-'
        || !ascii[8..40]
            .iter()
            .chain(&ascii[41..105])
            .all(u8::is_ascii_hexdigit)
    {
        return None;
    }
    Some(ascii)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_preview_name_size_cutoff_and_identity_are_preserved() {
        let good = format!("preview-{}-{}.mp4", "A".repeat(32), "b".repeat(64));
        let name = good.encode_utf16().collect::<Vec<_>>();
        let mut meta = PreviewMeta {
            volume: 5,
            file_id: u64::MAX,
            modified_100ns: 100,
            logical_bytes: 64,
        };
        assert_eq!(normalized(&name, meta, 101).unwrap().meta, meta);
        assert!(normalized(&name, meta, 100).is_none());
        let mut invalid = name.clone();
        invalid[8] = 0x0416;
        assert!(normalized(&invalid, meta, 101).is_none());
        let mut invalid = name.clone();
        invalid[40] = b':' as u16;
        assert!(normalized(&invalid, meta, 101).is_none());
        meta.logical_bytes = MAX_SIZE + 1;
        assert!(normalized(&name, meta, 101).is_none());
    }
}
