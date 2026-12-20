#![forbid(unsafe_code)]
//! Measures the real V11 cursor on a newly generated scratch dataset, not the public app workflow.
use nexora_cleanup::{ScanCursor, ScanCursorOptions, ScanState};
use std::path::Path;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::Instant;

fn main() {
    if let Err(e) = benchmark() {
        eprintln!("{e}");
        std::process::exit(2);
    }
}

fn benchmark() -> Result<(), String> {
    let source = option_env!("NEXORA_SOURCE_COMMIT")
        .filter(|s| {
            s.len() == 40
                && s.bytes()
                    .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
        })
        .ok_or("rebuild with the exact source SHA")?;
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    let (path, files, logical, visited, stop) = match args.as_slice() {
        [p, f, l, v] => (p, f, l, v, false),
        [p, f, l, v, a] if a == "--cancel-after-first-batch" => (p, f, l, v, true),
        _ => return Err(
            "usage: scan_dataset <scratch/data> <files> <logical-bytes> <visited> [--cancel-after-first-batch]".into()
        ),
    };
    let root = Path::new(path);
    if !root.is_absolute()
        || !root.file_name().is_some_and(|s| s == "data")
        || !root
            .parent()
            .and_then(Path::file_name)
            .and_then(|s| s.to_str())
            .is_some_and(|s| s.starts_with("nexora-v11-scanner-"))
    {
        return Err("only a V11-generated scratch dataset path is allowed".into());
    }
    let int = |s: &std::ffi::OsStr| -> Result<u64, String> {
        s.to_str()
            .and_then(|n| n.parse().ok())
            .ok_or_else(|| "invalid dataset count".into())
    };
    let (files, logical, visited) = (int(files)?, int(logical)?, int(visited)?);
    if !matches!(files, 10_000 | 100_000 | 1_000_000)
        || logical < files * 8
        || logical > files * 64
        || !(files..=files + files / 100).contains(&visited)
    {
        return Err("dataset does not match the bounded corpus contract".into());
    }
    if !cfg!(windows) {
        println!("{{\"schema\":\"nexora.scanner-benchmark.v11\",\"source\":\"{source}\",\"outcome\":\"NOT_RUN\",\"reason\":\"Windows fixed local NTFS required\"}}");
        return Ok(());
    }

    let started = Instant::now();
    let cancelled = AtomicBool::new(false);
    let mut scan = ScanCursor::open(
        root,
        ScanCursorOptions {
            max_entries: visited,
            max_depth: 32,
        },
    )
    .map_err(|e| format!("scanner could not open fixture: {e:?}"))?;
    let mut batches = 0u64;
    let mut first_visited = 0;
    let mut cancel_start = None;
    loop {
        let batch = scan
            .next_batch(4096, &cancelled)
            .map_err(|e| format!("scanner failed in fixture: {e:?}"))?;
        batches += 1;
        let s = batch.stats;
        if s.skipped_by_policy != 0 || s.inaccessible != 0 || s.enumeration_errors != 0 {
            return Err(format!("fixture had noncomparable scan errors: {s:?}"));
        }
        match batch.state {
            ScanState::More if !stop => {}
            ScanState::More if batches == 1 => {
                if s.visited == 0 || s.visited >= visited {
                    return Err("cancellation requires a partially consumed dataset".into());
                }
                first_visited = s.visited;
                cancel_start = Some(Instant::now());
                cancelled.store(true, Ordering::Release);
            }
            ScanState::Cancelled if stop && batches == 2 && s.visited == first_visited => {
                #[cfg(windows)]
                drop(scan);
                let elapsed = cancel_start
                    .ok_or("cancellation was never requested")?
                    .elapsed()
                    .as_nanos();
                println!(
                    "{{\"schema\":\"nexora.scanner-benchmark.v11\",\"source\":\"{source}\",\"outcome\":\"PASS\",\"scenario\":\"between-batch-cancel-and-close\",\"visited_before_cancel\":{first_visited},\"cancel_and_release_ns\":{elapsed}}}"
                );
                return Ok(());
            }
            ScanState::Complete if !stop => {
                #[cfg(windows)]
                drop(scan);
                let ns = started.elapsed().as_nanos();
                if s.visited != visited
                    || s.eligible_files != files
                    || s.logical_bytes != logical
                    || s.directories_visited != visited - files + 1
                    || ns == 0
                {
                    return Err(format!("scan disagrees with generator manifest: {s:?}"));
                }
                let files_per_sec = (files as f64) * 1_000_000_000.0 / (ns as f64);
                println!(
                    "{{\"schema\":\"nexora.scanner-benchmark.v11\",\"source\":\"{source}\",\"outcome\":\"PASS\",\"scenario\":\"cursor-only\",\"visited\":{visited},\"files\":{files},\"logical_bytes\":{logical},\"batches\":{batches},\"elapsed_ns\":{ns},\"files_per_second\":{files_per_sec:.3}}}"
                );
                return Ok(());
            }
            state => return Err(format!("unexpected scan terminal state: {state:?}")),
        }
    }
}
