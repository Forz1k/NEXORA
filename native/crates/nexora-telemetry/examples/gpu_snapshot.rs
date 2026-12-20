#![forbid(unsafe_code)]
use nexora_telemetry::hardware_gpu_snapshot;
use std::fmt::Write;

const SCOPE: &str =
    "First non-remote non-software DXGI adapter; local memory use and budget apply only to this probe process (node 0). Not GPU load or machine-wide VRAM use.";

fn main() {
    if std::env::args_os().len() != 1 {
        eprintln!("gpu_snapshot takes no arguments");
        std::process::exit(2);
    }
    let source = option_env!("NEXORA_SOURCE_COMMIT")
        .filter(|s| {
            s.len() == 40
                && s.bytes()
                    .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
        })
        .unwrap_or("unbound");
    let schema = "nexora.hardware-gpu.v13";
    if let Some(gpu) = hardware_gpu_snapshot() {
        println!(
            "{{\"schema\":\"{schema}\",\"source\":\"{source}\",\"status\":\"MEASURED\",\"model\":{},\"dedicated_video_bytes\":{},\"process_local_current_bytes\":{},\"process_local_budget_bytes\":{},\"scope\":{}}}",
            json_string(&gpu.model),
            gpu.dedicated_video_bytes,
            optional_bytes(gpu.process_local_current_bytes),
            optional_bytes(gpu.process_local_budget_bytes),
            json_string(SCOPE)
        );
    } else {
        let reason = if cfg!(windows) {
            "no eligible DXGI hardware adapter or unavailable descriptor"
        } else {
            "requires Windows DXGI"
        };
        println!(
            "{{\"schema\":\"{schema}\",\"source\":\"{source}\",\"status\":\"NOT_RUN\",\"reason\":{},\"scope\":{}}}",
            json_string(reason),
            json_string(SCOPE)
        );
    }
}

fn optional_bytes(v: Option<u64>) -> String {
    v.map_or_else(|| "null".into(), |n| n.to_string())
}

fn json_string(value: &str) -> String {
    let mut json = String::with_capacity(value.len() + 2);
    json.push('"');
    for c in value.chars() {
        match c {
            '"' => json.push_str("\\\""),
            '\\' => json.push_str("\\\\"),
            c if c < '\u{20}' => write!(&mut json, "\\u{:04x}", u32::from(c)).unwrap(),
            c => json.push(c),
        }
    }
    json.push('"');
    json
}

#[test]
fn json_escape_preserves_unicode_without_accepting_control_text() {
    assert_eq!(json_string("A\\B\"\rλ"), "\"A\\\\B\\\"\\u000dλ\"");
    assert_eq!(optional_bytes(None), "null");
    assert_eq!(optional_bytes(Some(0)), "0");
}
