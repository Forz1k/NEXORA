//! Read-only Windows scan pilot. This crate never creates an executable cleanup plan or authorizes deletion.
#![deny(unsafe_op_in_unsafe_fn)]
#![cfg_attr(not(windows), forbid(unsafe_code))]

mod asset_format;
#[cfg(any(windows, test))]
mod directory_record;
#[cfg(any(test, all(windows, feature = "owned-lab")))]
mod fixture_plan;
#[cfg(all(windows, feature = "owned-lab"))]
pub use windows::run_owned_diagnostics;
mod format;
mod preview_plan;
#[cfg(any(windows, test))]
mod rotated_log;
#[cfg(windows)]
mod windows;

pub use asset_format::{
    WallpaperPngInfo, inspect_wallpaper_png, validate_application_minidump,
    validate_completed_msi_log, validate_firefox_thumbnail_png,
};
pub use format::{Format, validate_format};
// Separate, explicit read-only data import; this is not a cleanup category or scan.
#[cfg(windows)]
pub use windows::read_selected_local_lyrics;

pub use preview_plan::{PREVIEW_NAME_LEN, PREVIEW_PLAN_BATCH, PlanRule, PreviewMeta, PreviewRow};
use std::{path::Path, sync::atomic::AtomicBool};

pub const MAX_ENTRIES: u32 = 4096;

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct ScanOptions {
    /// Maximum number of immediate entries to inspect, including skipped entries.
    pub max_entries: u32,
}

impl Default for ScanOptions {
    fn default() -> Self {
        Self { max_entries: 512 }
    }
}

#[derive(Clone, Copy, Debug, Default, Eq, PartialEq)]
pub struct ScanSummary {
    pub visited: u32,
    /// Ordinary single-link files observed during this scan. Not confirmed cleanup candidates.
    pub eligible_files: u32,
    pub skipped: u32,
    /// Sum of observed logical file lengths, never attributable freed bytes.
    pub logical_bytes: u64,
    /// An additional entry exists beyond the immediate-entry budget.
    pub truncated: bool,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum ScanError {
    Unsupported,
    InvalidOptions,
    InvalidPath,
    Inaccessible,
}

/// Inspect one explicit directory on a fixed local NTFS volume. No recursion, contents, or filename output.
/// The result is deliberately not a receipt and cannot be passed to the C# cleaner's apply operation.
pub fn scan_files(root: &Path, options: ScanOptions) -> Result<ScanSummary, ScanError> {
    if !(1..=MAX_ENTRIES).contains(&options.max_entries) {
        return Err(ScanError::InvalidOptions);
    }
    #[cfg(windows)]
    {
        windows::scan(root, options)
    }
    #[cfg(not(windows))]
    {
        let _ = root;
        Err(ScanError::Unsupported)
    }
}

/// At most one bounded Win32 directory buffer is retained per depth level.
pub const MAX_SCAN_DEPTH: u32 = 32;
pub const MAX_SCAN_TOTAL: u64 = 2_000_000;

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct ScanCursorOptions {
    /// Maximum total entries including directories and skipped entries (distinct from a batch).
    pub max_entries: u64,
    /// Relative directories to descend into. Zero limits the scan to the selected root.
    pub max_depth: u32,
}

impl Default for ScanCursorOptions {
    fn default() -> Self {
        Self {
            max_entries: MAX_SCAN_TOTAL,
            max_depth: 8,
        }
    }
}

#[derive(Clone, Copy, Debug, Default, Eq, PartialEq)]
pub struct ScanProgress {
    /// Namespace entries examined, excluding the root and dot entries.
    pub visited: u64,
    /// Single-link, ordinary files whose observed identity and metadata rechecked successfully.
    pub eligible_files: u64,
    /// Logical lengths, not space released or a deletion plan.
    pub logical_bytes: u64,
    pub skipped_by_policy: u64,
    /// An enumerated entry disappeared, changed identity, or could not be checked.
    pub inaccessible: u64,
    /// Directory streams successfully opened, including the root.
    pub directories_visited: u64,
    /// Read or parse failures during directory enumeration, separate from entry outcomes.
    pub enumeration_errors: u64,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum ScanState {
    More,
    Complete,
    LimitReached,
    Cancelled,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct ScanBatch {
    pub stats: ScanProgress,
    pub state: ScanState,
}

/// A single in-process, resumable read-only scanner. Moving to a different worker is allowed;
/// simultaneous calls require external synchronization. Results are cumulative observations, not
/// an atomic filesystem snapshot or an authorization to delete.
pub struct ScanCursor {
    #[cfg(windows)]
    inner: windows::Cursor,
}

impl ScanCursor {
    pub fn open(root: &Path, options: ScanCursorOptions) -> Result<Self, ScanError> {
        if !(1..=MAX_SCAN_TOTAL).contains(&options.max_entries)
            || options.max_depth > MAX_SCAN_DEPTH
        {
            return Err(ScanError::InvalidOptions);
        }
        #[cfg(windows)]
        {
            windows::Cursor::open(root, options).map(|inner| Self { inner })
        }
        #[cfg(not(windows))]
        {
            let _ = root;
            Err(ScanError::Unsupported)
        }
    }

    /// Examine up to this many more entries. Cancellation is cooperative, not an interruption
    /// of an active Win32 I/O call. A terminal state drops active directory handles immediately.
    pub fn next_batch(
        &mut self,
        max_entries: u32,
        cancelled: &AtomicBool,
    ) -> Result<ScanBatch, ScanError> {
        if !(1..=MAX_ENTRIES).contains(&max_entries) {
            return Err(ScanError::InvalidOptions);
        }
        #[cfg(windows)]
        {
            self.inner.next_batch(max_entries, cancelled)
        }
        #[cfg(not(windows))]
        {
            let _ = cancelled;
            Err(ScanError::Unsupported)
        }
    }

    /// Same bounded cursor mechanics, now including only matching owned-preview rows.
    /// The caller still has to separately compare these metadata observations.
    pub fn next_preview_plan_batch(
        &mut self,
        max_entries: u32,
        cutoff: u64,
        cancelled: &AtomicBool,
    ) -> Result<(ScanBatch, Vec<PreviewRow>), ScanError> {
        self.next_rule_plan_batch(max_entries, cutoff, PlanRule::Video, cancelled)
    }

    pub fn next_rule_plan_batch(
        &mut self,
        max_entries: u32,
        cutoff: u64,
        rule: PlanRule,
        cancelled: &AtomicBool,
    ) -> Result<(ScanBatch, Vec<PreviewRow>), ScanError> {
        if !(1..=PREVIEW_PLAN_BATCH).contains(&max_entries)
            || cutoff == 0
            || cutoff > i64::MAX as u64
        {
            return Err(ScanError::InvalidOptions);
        }
        #[cfg(windows)]
        {
            let mut rows = Vec::new();
            let batch = self.inner.next_with(
                max_entries,
                cancelled,
                Some((rule, cutoff)),
                |name, meta| {
                    if rule == PlanRule::Video {
                        // Preserve the V14/v1 coarse observation counters before age/size selection.
                        if let Some(row) = preview_plan::normalized(name, meta, cutoff) {
                            rows.push(row);
                        }
                    } else if let Some(name) = rule.leaf(name) {
                        rows.push(PreviewRow { name, meta });
                    }
                },
            )?;
            Ok((batch, rows))
        }
        #[cfg(not(windows))]
        {
            let _ = (cancelled, rule);
            Err(ScanError::Unsupported)
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn public_entry_checks_bounds_before_touching_fs() {
        for max_entries in [0, MAX_ENTRIES + 1, u32::MAX] {
            assert_eq!(
                scan_files(Path::new("missing"), ScanOptions { max_entries }),
                Err(ScanError::InvalidOptions)
            );
        }
    }

    #[test]
    fn cursor_validates_global_options_without_opening_a_path() {
        for options in [
            ScanCursorOptions {
                max_entries: 0,
                max_depth: 0,
            },
            ScanCursorOptions {
                max_entries: MAX_SCAN_TOTAL + 1,
                max_depth: 0,
            },
            ScanCursorOptions {
                max_entries: 1,
                max_depth: MAX_SCAN_DEPTH + 1,
            },
        ] {
            assert!(matches!(
                ScanCursor::open(Path::new("not-opened"), options),
                Err(ScanError::InvalidOptions)
            ));
        }
    }

    #[cfg(not(windows))]
    #[test]
    fn never_approximates_windows_safety_on_other_platforms() {
        assert_eq!(
            scan_files(Path::new("/"), ScanOptions::default()),
            Err(ScanError::Unsupported)
        );
        assert!(matches!(
            ScanCursor::open(Path::new("/"), ScanCursorOptions::default()),
            Err(ScanError::Unsupported)
        ));
    }
}
