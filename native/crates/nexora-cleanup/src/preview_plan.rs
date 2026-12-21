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

/// Read-only, fixed-scope native scanner categories. All non-video rows also require structural validation.
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum PlanRule {
    Video,
    Msi,
    Dump,
    Msbuild,
    Hotspot,
    ChromiumHttp,
    FirefoxHttp,
    FirefoxThumb,
    NexoraLogArchive,
    NexoraImportStaging,
}

impl PlanRule {
    pub fn folder(self) -> &'static str {
        match self {
            Self::Video => "mp4-preview-cache",
            Self::Msi => "Temp",
            Self::Dump => "CrashDumps",
            Self::Hotspot => "Temp",
            Self::Msbuild => "MSBuildTemp",
            Self::ChromiumHttp => "Cache_Data",
            Self::FirefoxHttp => "entries",
            Self::FirefoxThumb => "thumbnails",
            Self::NexoraLogArchive => "NEXORA",
            Self::NexoraImportStaging => "wallpapers",
        }
    }
    #[cfg(any(windows, test))]
    pub(crate) fn leaf(self, units: &[u16]) -> Option<[u8; PREVIEW_NAME_LEN]> {
        if self == Self::Video {
            return preview_leaf(units);
        }
        if units.is_empty() || units.len() > PREVIEW_NAME_LEN || units.iter().any(|u| *u > 127) {
            return None;
        }
        let mut bytes = [0; PREVIEW_NAME_LEN];
        for (u, b) in units.iter().zip(&mut bytes) {
            *b = *u as u8;
        }
        let name = std::str::from_utf8(&bytes[..units.len()]).ok()?;
        let valid = match self {
            Self::Msi => {
                (11..=15).contains(&name.len())
                    && name[..3].eq_ignore_ascii_case("MSI")
                    && name[name.len() - 4..].eq_ignore_ascii_case(".log")
                    && name.as_bytes()[3..name.len() - 4]
                        .iter()
                        .all(u8::is_ascii_hexdigit)
            }
            Self::Dump => name
                .strip_suffix(".dmp")
                .and_then(|n| n.rsplit_once(".exe."))
                .is_some_and(|(stem, pid)| {
                    (1..=90).contains(&stem.len())
                        && stem
                            .bytes()
                            .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'_' | b'.' | b'-'))
                        && (1..=10).contains(&pid.len())
                        && !pid.starts_with('0')
                        && pid.bytes().all(|b| b.is_ascii_digit())
                }),
            Self::Hotspot => crate::format::report_pid(crate::Format::HotspotFatal, name).is_some(),
            Self::Msbuild => {
                crate::format::report_pid(crate::Format::MsbuildFailure, name).is_some()
            }
            Self::FirefoxHttp => {
                name.len() == 40
                    && name
                        .bytes()
                        .all(|b| b.is_ascii_digit() || (b'A'..=b'F').contains(&b))
            }
            Self::ChromiumHttp => {
                name.len() == 18
                    && name.ends_with("_0")
                    && name.as_bytes()[..16]
                        .iter()
                        .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(b))
            }
            Self::FirefoxThumb => crate::asset_format::firefox_thumbnail_name(name),
            Self::NexoraLogArchive => name == "nexora.log.1",
            Self::NexoraImportStaging => name
                .strip_prefix(".import-")
                .and_then(|s| s.strip_suffix(".tmp"))
                .is_some_and(|s| {
                    s.len() == 32
                        && s.bytes()
                            .all(|b| b.is_ascii_digit() || matches!(b, b'a'..=b'f'))
                }),
            Self::Video => false,
        };
        valid.then_some(bytes)
    }
    #[cfg(windows)]
    pub(crate) fn max_bytes(self) -> u64 {
        match self {
            Self::Video => MAX_SIZE,
            Self::Msi | Self::FirefoxThumb => 2 * 1024 * 1024,
            Self::ChromiumHttp | Self::FirefoxHttp | Self::Dump => 32 * 1024 * 1024,
            Self::NexoraLogArchive => crate::rotated_log::MAX_BYTES,
            Self::NexoraImportStaging => 12 * 1024 * 1024,
            Self::Hotspot | Self::Msbuild => 4 * 1024 * 1024,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_rule_leaves_are_narrow_and_padded() {
        for (r, good, bad) in [
            (PlanRule::Msi, "MSI001a.log", "MSI001a.log.backup"),
            (PlanRule::NexoraLogArchive, "nexora.log.1", "nexora.log"),
            (
                PlanRule::FirefoxThumb,
                "0123456789abcdef0123456789abcdef.png",
                "0123456789abcdef0123456789abcdeF.png",
            ),
            (PlanRule::Hotspot, "hs_err_pid123.log", "hs_err_pid0123.log"),
            (
                PlanRule::Msbuild,
                "MSBuild_pid-123_0123456789abcdef0123456789abcdef.failure.txt",
                "other.failure.txt",
            ),
            (
                PlanRule::Dump,
                "game.app.exe.10.dmp",
                "game.app.exe.010.dmp",
            ),
        ] {
            let units = good.encode_utf16().collect::<Vec<_>>();
            let row = r.leaf(&units).unwrap();
            assert_eq!(&row[..good.len()], good.as_bytes());
            assert!(row[good.len()..].iter().all(|n| *n == 0));
            assert!(r.leaf(&bad.encode_utf16().collect::<Vec<_>>()).is_none());
        }
    }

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
