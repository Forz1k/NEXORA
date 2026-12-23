#![forbid(unsafe_code)]
use nexora_cleanup::{validate_format, Format};
use std::hint::black_box;
use std::io::Read;
use std::time::{Duration, Instant};

const MAX_CORPUS: u64 = 10 * 1024 * 1024;

struct Case<'a> {
    id: &'a str,
    format: Format,
    file: &'a str,
    data: Vec<u8>,
    expected: bool,
}

fn parse_hex(s: &str) -> Option<Vec<u8>> {
    fn digit(v: u8) -> Option<u8> {
        match v {
            b'0'..=b'9' => Some(v - b'0'),
            b'a'..=b'f' => Some(v - b'a' + 10),
            _ => None,
        }
    }
    if !s.len().is_multiple_of(2) {
        return None;
    }
    s.as_bytes()
        .as_chunks::<2>()
        .0
        .iter()
        .map(|pair| Some((digit(pair[0])? << 4) | digit(pair[1])?))
        .collect()
}

fn parse(corpus: &str) -> Result<Vec<Case<'_>>, &'static str> {
    let mut lines = corpus.lines();
    if lines.next() != Some("case\tformat\texpected\tfilename\tpayload_hex") {
        return Err("invalid TSV header");
    }
    let mut cases = Vec::new();
    for row in lines {
        let c: Vec<_> = row.split('\t').collect();
        if c.len() != 5
            || c[0].is_empty()
            || !c[0]
                .bytes()
                .all(|v| v.is_ascii_alphanumeric() || matches!(v, b'_' | b'-'))
            || !c[3].is_ascii()
            || c[3].len() > 256
            || cases.len() >= 512
        {
            return Err("invalid fixture row");
        }
        let format = match c[1] {
            "msbuild" => Format::MsbuildFailure,
            "hotspot" => Format::HotspotFatal,
            _ => return Err("invalid fixture kind"),
        };
        let expected = match c[2] {
            "0" => false,
            "1" => true,
            _ => return Err("invalid expected result"),
        };
        let data = parse_hex(c[4]).ok_or("invalid fixture payload")?;
        cases.push(Case {
            id: c[0],
            format,
            file: c[3],
            data,
            expected,
        });
    }
    if cases.len() < 4 || !cases.iter().any(|c| c.expected) || !cases.iter().any(|c| !c.expected) {
        return Err("fixture must include successes and rejections");
    }
    Ok(cases)
}

fn main() {
    let mut args = std::env::args_os().skip(1);
    if args
        .next()
        .is_some_and(|flag| flag == "--qa-plan-frame-v18")
    {
        std::process::exit(
            nexora_bench::run_scan_fixture(&args.take(4).collect::<Vec<_>>(), false).into(),
        );
    }
    if let Err(e) = run() {
        eprintln!("{e}");
        std::process::exit(2);
    }
}

fn run() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    let [path, repeats, samples] = &args[..] else {
        return Err(
            "usage: nexora-bench <shared-diagnostic-parity.tsv> <repeats> <samples>".into(),
        );
    };
    let repeats: usize = repeats.to_str().ok_or("invalid repeats")?.parse()?;
    let samples: usize = samples.to_str().ok_or("invalid samples")?.parse()?;
    if !(1..=16_384).contains(&repeats) || !(1..=32).contains(&samples) {
        return Err("out-of-range repeats or samples".into());
    }
    let mut corpus = String::new();
    std::fs::File::open(path)?
        .take(MAX_CORPUS + 1)
        .read_to_string(&mut corpus)?;
    if corpus.len() as u64 > MAX_CORPUS {
        return Err("fixture exceeds byte limit".into());
    }
    let cases = parse(&corpus)?;
    let mut accepted = 0usize;
    for c in &cases {
        let actual = validate_format(c.format, c.file, &c.data);
        if actual != c.expected {
            return Err(format!("Rust parity mismatch at {}", c.id).into());
        }
        accepted += usize::from(actual);
    }

    fn work(cases: &[Case<'_>], repetitions: usize) -> usize {
        let mut hits = 0usize;
        for _ in 0..repetitions {
            for c in cases {
                hits += usize::from(validate_format(
                    c.format,
                    black_box(c.file),
                    black_box(&c.data),
                ));
            }
        }
        black_box(hits)
    }
    let warmup = Instant::now();
    for _ in 0..256 {
        if work(&cases, 32) != accepted * 32 {
            return Err("Rust warm-up parity mismatch".into());
        }
        if warmup.elapsed() >= Duration::from_millis(300) {
            break;
        }
    }
    let mut nanos = Vec::new();
    for _ in 0..samples {
        let start = Instant::now();
        let hits = work(&cases, repeats);
        let ns = start.elapsed().as_nanos();
        if hits != accepted * repeats || ns == 0 {
            return Err("Rust sample failed parity or timing".into());
        }
        nanos.push(ns.to_string());
    }
    let revision = option_env!("NEXORA_SOURCE_COMMIT")
        .filter(|v| {
            v.len() == 40
                && v.bytes()
                    .all(|c| c.is_ascii_digit() || (b'a'..=b'f').contains(&c))
        })
        .unwrap_or("unbound");
    println!(
        "{{\"schema\":\"nexora.native-pilot.leg.v1\",\"engine\":\"rust\",\"source\":\"{}\",\"cases\":{},\"accepted\":{},\"repeats\":{},\"elapsed_ns\":[{}]}}",
        revision, cases.len(), accepted, repeats, nanos.join(",")
    );
    Ok(())
}
