#![forbid(unsafe_code)]
//! Bench-only read-only plan frames for the explicit generated NTFS fixture.
//! No path arrives over IPC; this cannot create an authorized cleanup plan.
use std::ffi::OsString;
use std::io::{self, Read, Write};
use std::path::{Path, PathBuf};

const MAX_REQUESTS: usize = 9; // one warm-up, eight balanced observations
const FRAME_MAGIC: &[u8; 8] = b"NXP18MAP";

struct Fixture {
    cache: PathBuf,
    count: usize,
    cutoff: u64,
}

fn validated_fixture(root: &Path, scope: &Path, n: &str, cutoff: &str) -> Option<Fixture> {
    let count: usize = n.parse().ok()?;
    let cutoff: u64 = cutoff.parse().ok()?;
    let suffix = scope
        .file_name()?
        .to_str()?
        .strip_prefix("NEXORA-plan18-")?;
    if !matches!(count, 520 | 1_000 | 10_000 | 100_000)
        || cutoff == 0
        || cutoff > i64::MAX as u64
        || !root.is_absolute()
        || !scope.is_absolute()
        || scope.parent()? != root
        || suffix.len() != 32
        || !suffix
            .bytes()
            .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
    {
        return None;
    }
    Some(Fixture {
        cache: scope.join("самопроверка").join("mp4-preview-cache"),
        count,
        cutoff,
    })
}

#[cfg(windows)]
fn scan(f: &Fixture) -> io::Result<(u64, Vec<u8>)> {
    use nexora_cleanup::{PreviewMeta, ScanCursor, ScanCursorOptions, ScanState};
    use std::{os::windows::fs::MetadataExt, sync::atomic::AtomicBool, time::Instant};

    // Check the whole directory ancestry here and rely on the same anchored,
    // revalidated NTFS cursor as the FFI lane for entry identity checks.
    for path in f.cache.ancestors() {
        let m = std::fs::symlink_metadata(path)?;
        if !m.is_dir() || m.file_attributes() & 0x400 != 0 {
            return Err(io::Error::other("not an ordinary fixture directory"));
        }
    }

    let mut proof = vec![
        PreviewMeta {
            volume: 0,
            file_id: 0,
            modified_100ns: 0,
            logical_bytes: 0
        };
        f.count
    ];
    let mut selected = 0;
    let cancel = AtomicBool::new(false);
    let started = Instant::now();
    let mut cursor = ScanCursor::open(
        &f.cache,
        ScanCursorOptions {
            max_entries: 1_000_000,
            max_depth: 0,
        },
    )
    .map_err(|_| io::Error::other("fixture cursor refused"))?;
    loop {
        let (batch, plan) = cursor
            .next_preview_plan_batch(64, f.cutoff, &cancel)
            .map_err(|_| io::Error::other("fixture cursor failed"))?;
        for entry in plan {
            let name =
                std::str::from_utf8(&entry.name).map_err(|_| io::Error::other("fixture name"))?;
            let i = usize::from_str_radix(
                name.get(32..40)
                    .ok_or_else(|| io::Error::other("fixture name"))?,
                16,
            )
            .map_err(|_| io::Error::other("fixture name"))?;
            if i >= f.count
                || i % 4 == 0
                || name != format!("preview-{i:032x}-{i:064x}.mp4")
                || entry.meta.file_id == 0
                || entry.meta.modified_100ns == 0
                || entry.meta.logical_bytes != 64
            {
                return Err(io::Error::other("unexpected fixture row"));
            }
            if proof[i].file_id != 0 {
                return Err(io::Error::other("duplicate fixture row"));
            }
            proof[i] = entry.meta;
            selected += 1;
        }
        let s = batch.stats;
        if s.visited > f.count as u64
            || s.inaccessible > 0
            || s.enumeration_errors > 0
            || s.directories_visited != 1
        {
            return Err(io::Error::other("incomplete fixture"));
        }
        match batch.state {
            ScanState::More => {}
            ScanState::Complete if s.visited == f.count as u64 && selected == f.count * 3 / 4 => {
                break
            }
            _ => return Err(io::Error::other("incomplete fixture")),
        }
    }
    let elapsed = started.elapsed().as_nanos().max(1) as u64;
    let mut bytes = Vec::with_capacity(f.count * 28);
    for f in proof {
        bytes.extend_from_slice(&f.volume.to_le_bytes());
        bytes.extend_from_slice(&f.file_id.to_le_bytes());
        bytes.extend_from_slice(&f.modified_100ns.to_le_bytes());
        bytes.extend_from_slice(&f.logical_bytes.to_le_bytes());
    }
    Ok((elapsed, bytes))
}

#[cfg(not(windows))]
fn scan(f: &Fixture) -> io::Result<(u64, Vec<u8>)> {
    let _ = (&f.cache, f.count, f.cutoff);
    Err(io::Error::new(
        io::ErrorKind::Unsupported,
        "fixed local NTFS required",
    ))
}

fn serve(
    f: &Fixture,
    repeated: bool,
    mut input: impl Read,
    mut output: impl Write,
    mut run: impl FnMut(&Fixture) -> io::Result<(u64, Vec<u8>)>,
) -> io::Result<()> {
    for expected in 1..=MAX_REQUESTS {
        if repeated {
            let mut action = [0];
            input.read_exact(&mut action)?;
            if action[0] != expected as u8 {
                return Err(io::Error::other("invalid ordered fixture request"));
            }
        }
        let (scan_ns, records) = run(f)?;
        if scan_ns == 0 || records.len() != f.count * 28 {
            return Err(io::Error::other("incomplete frame"));
        }
        output.write_all(FRAME_MAGIC)?;
        output.write_all(&scan_ns.to_le_bytes())?;
        output.write_all(&(f.count as u32).to_le_bytes())?;
        output.write_all(&((f.count * 3 / 4) as u32).to_le_bytes())?;
        output.write_all(&records)?;
        output.flush()?;
        if !repeated {
            return Ok(());
        }
    }
    Ok(())
}

/// Explicit owned fixture entry point for the standalone worker and Host.
/// A repeated Host session uses inherited stdio only, and keeps no state after exit.
pub fn run_scan_fixture(args: &[OsString], repeated: bool) -> u8 {
    let [scope, count, cutoff] = args else {
        return 2;
    };
    let (Some(count), Some(cutoff)) = (count.to_str(), cutoff.to_str()) else {
        return 2;
    };
    let Some(fixture) = validated_fixture(&std::env::temp_dir(), Path::new(scope), count, cutoff)
    else {
        return 2;
    };
    // Parent also times out its own child. Bound a disconnected or stalled parent.
    let limit = if repeated { 2_400 } else { 190 };
    std::thread::spawn(move || {
        std::thread::sleep(std::time::Duration::from_secs(limit));
        std::process::exit(2);
    });
    let outcome = serve(
        &fixture,
        repeated,
        io::stdin().lock(),
        io::stdout().lock(),
        scan,
    );
    if let Err(e) = outcome {
        eprintln!("V18 owned plan fixture: {e}");
        return 2;
    }
    0
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_direct_generated_scopes_are_allowed() {
        let root = std::env::temp_dir();
        let correct = root.join(format!("NEXORA-plan18-{}", "a".repeat(32)));
        assert!(validated_fixture(&root, &correct, "520", "1").is_some());
        assert!(validated_fixture(&root, &correct, "520", "0").is_none());
        assert!(validated_fixture(&root, &correct, "1000000", "1").is_none());
        assert!(validated_fixture(&root, &correct.join("sub"), "520", "1").is_none());
        assert!(validated_fixture(&root.join("other"), &correct, "520", "1").is_none());
    }

    #[test]
    fn repeated_frames_are_bounded_and_fail_on_repeated_or_premature_request() {
        let f = Fixture {
            cache: PathBuf::new(),
            count: 520,
            cutoff: 1,
        };
        let mock = |f: &Fixture| Ok((1, vec![0; f.count * 28]));
        let mut out = vec![];
        serve(&f, true, &[1, 2, 3, 4, 5, 6, 7, 8, 9][..], &mut out, mock).unwrap();
        assert_eq!(out.len(), 9 * (24 + f.count * 28));
        assert_eq!(&out[..8], FRAME_MAGIC);
        assert!(serve(&f, true, &[1, 1][..], io::sink(), mock).is_err());
        assert!(serve(&f, true, &[1, 2][..], io::sink(), mock).is_err());
        assert!(serve(&f, false, io::empty(), io::sink(), |_| Ok((1, Vec::new()))).is_err());
    }
}
