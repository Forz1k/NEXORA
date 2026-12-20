//! Read-only Windows scan pilot. This crate never creates a cleanup plan or authorizes deletion.
#![deny(unsafe_op_in_unsafe_fn)]
#![cfg_attr(not(windows), forbid(unsafe_code))]

mod format;
#[cfg(windows)]
mod windows;

pub use format::{Format, validate_format};
use std::path::Path;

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
    /// The budget was reached; there may be additional files.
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

    #[cfg(not(windows))]
    #[test]
    fn never_approximates_windows_safety_on_other_platforms() {
        assert_eq!(
            scan_files(Path::new("/"), ScanOptions::default()),
            Err(ScanError::Unsupported)
        );
    }
}
