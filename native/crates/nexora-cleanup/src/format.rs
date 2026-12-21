/// Only the two V9 completed diagnostic report formats are in this pilot.
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Format {
    MsbuildFailure,
    HotspotFatal,
}

const MIN_REPORT: usize = 64;
const MAX_REPORT: usize = 4 * 1024 * 1024;

/// Pure read-only comparison with the managed V9 header/tail predicates.
/// A match does not assert origin, age, absence of links, or safe removal.
pub fn validate_format(format: Format, name: &str, data: &[u8]) -> bool {
    if !(MIN_REPORT..=MAX_REPORT).contains(&data.len()) {
        return false;
    }
    validate_samples(
        format,
        name,
        &data[..data.len().min(4096)],
        &data[data.len().saturating_sub(96)..],
    )
}

// Shared by the whole-buffer predicate and the exact-handle bounded scanner.
// The caller supplies only the header and footer after validating total length.
pub(crate) fn validate_samples(format: Format, name: &str, head: &[u8], tail: &[u8]) -> bool {
    let Some(pid) = report_pid(format, name) else {
        return false;
    };
    let decoded = String::from_utf8_lossy(head);
    let head = decoded.trim_start_matches('\u{feff}');
    // V9 normalizes CRLF only in its bounded header view, not in the footer.
    let normalized;
    let head = if head.contains("\r\n") {
        normalized = head.replace("\r\n", "\n");
        &normalized
    } else {
        head
    };
    let tail = String::from_utf8_lossy(tail);
    let tail = tail.trim_end_matches(['\r', '\n']);

    match format {
        Format::MsbuildFailure => {
            starts_parts(
                head,
                &[
                    "UNHANDLED EXCEPTIONS FROM PROCESS ",
                    pid,
                    ":\n=====================\n",
                ],
            ) && head.contains("Exception")
                && tail.ends_with("\n===================")
        }
        Format::HotspotFatal => {
            head.starts_with(
                "#\n# A fatal error has been detected by the Java Runtime Environment:",
            ) && head
                .match_indices(", pid=")
                .any(|(i, m)| starts_parts(&head[i + m.len()..], &[pid, ", tid="]))
                && head.contains("# JRE version:")
                && tail.ends_with("\nEND.")
        }
    }
}

fn starts_parts(mut input: &str, parts: &[&str]) -> bool {
    for &part in parts {
        let Some(next) = input.strip_prefix(part) else {
            return false;
        };
        input = next;
    }
    true
}

pub(crate) fn report_pid(format: Format, name: &str) -> Option<&str> {
    let pid = match format {
        Format::MsbuildFailure => {
            let base = name
                .strip_prefix("MSBuild_pid-")?
                .strip_suffix(".failure.txt")?;
            let (pid, guid) = base.split_once('_')?;
            if guid.len() != 32 || !guid.bytes().all(|b| matches!(b, b'0'..=b'9' | b'a'..=b'f')) {
                return None;
            }
            pid
        }
        Format::HotspotFatal => name.strip_prefix("hs_err_pid")?.strip_suffix(".log")?,
    };
    (!pid.is_empty()
        && pid.len() <= 9
        && !pid.starts_with('0')
        && pid.bytes().all(|n| n.is_ascii_digit()))
    .then_some(pid)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn matches_managed_v9_shared_fixture_corpus() {
        for record in include_str!("../fixtures/diagnostic-parity.tsv")
            .lines()
            .skip(1)
        {
            let fields: Vec<_> = record.split('\t').collect();
            assert_eq!(fields.len(), 5);
            let format = match fields[1] {
                "msbuild" => Format::MsbuildFailure,
                "hotspot" => Format::HotspotFatal,
                other => panic!("unknown format: {other}"),
            };
            let bytes = (0..fields[4].len())
                .step_by(2)
                .map(|i| u8::from_str_radix(&fields[4][i..i + 2], 16).unwrap())
                .collect::<Vec<_>>();
            let rule = match format {
                Format::MsbuildFailure => crate::PlanRule::Msbuild,
                Format::HotspotFatal => crate::PlanRule::Hotspot,
            };
            let name = fields[3].encode_utf16().collect::<Vec<_>>();
            assert_eq!(
                crate::asset_format::check_plan_payload(
                    rule,
                    &name,
                    bytes.len() as u64,
                    std::io::Cursor::new(&bytes)
                )
                .unwrap(),
                fields[2] == "1",
                "streamed {}",
                fields[0]
            );
            assert_eq!(
                validate_format(format, fields[3], &bytes),
                fields[2] == "1",
                "{}",
                fields[0]
            );
        }
    }

    #[test]
    fn bounds_header_and_whole_report() {
        let name = "hs_err_pid17.log";
        let mut bytes = b"#\n# A fatal error has been detected by the Java Runtime Environment:\n# X, pid=17, tid=1\n".to_vec();
        bytes.resize(4096, b'x');
        bytes.extend_from_slice(b"\n# JRE version: Test\nEND.\n");
        assert!(!validate_format(Format::HotspotFatal, name, &bytes));

        let mut bytes = b"#\n# A fatal error has been detected by the Java Runtime Environment:\n# pid=1, pid=17, tid=1\n# JRE version: Test\n".to_vec();
        bytes.resize(MAX_REPORT - 5, b'x');
        bytes.extend_from_slice(b"\nEND.");
        assert!(validate_format(Format::HotspotFatal, name, &bytes));
        bytes.push(b'\n');
        assert!(!validate_format(Format::HotspotFatal, name, &bytes));
    }
}
