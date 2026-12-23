use std::io::Write;
use std::process::{Command, Output, Stdio};
use std::time::{Duration, Instant};

const SNAPSHOT: usize = 184;

fn fixture() -> Command {
    let mut command = Command::new(env!("CARGO_BIN_EXE_nexora-host"));
    command
        .arg("--owned-runtime-v12")
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped());
    command
}

fn frame(command: u16, id: u32, mode: Option<u32>) -> Vec<u8> {
    let mut bytes = b"NX12".to_vec();
    bytes.extend_from_slice(&1u16.to_le_bytes());
    bytes.extend_from_slice(&command.to_le_bytes());
    bytes.extend_from_slice(&id.to_le_bytes());
    bytes.extend_from_slice(&(if mode.is_some() { 4u32 } else { 0 }).to_le_bytes());
    if let Some(mode) = mode {
        bytes.extend_from_slice(&mode.to_le_bytes());
    }
    bytes
}

fn run(input: &[u8]) -> Output {
    let mut child = fixture().spawn().unwrap();
    let mut stdin = child.stdin.take().unwrap();
    stdin.write_all(input).unwrap();
    drop(stdin);
    child.wait_with_output().unwrap()
}

fn reply<'a>(response: &mut &'a [u8], command: u16, id: u32, len: usize) -> &'a [u8] {
    assert_eq!(&response[..4], b"NX12");
    assert_eq!(u16::from_le_bytes(response[4..6].try_into().unwrap()), 1);
    assert_eq!(
        u16::from_le_bytes(response[6..8].try_into().unwrap()),
        command | 0x8000
    );
    assert_eq!(u32::from_le_bytes(response[8..12].try_into().unwrap()), id);
    assert_eq!(
        u32::from_le_bytes(response[12..16].try_into().unwrap()) as usize,
        len
    );
    let (message, rest) = response.split_at(16 + len);
    *response = rest;
    &message[16..]
}

fn u64_at(bytes: &[u8], offset: usize) -> u64 {
    u64::from_le_bytes(bytes[offset..offset + 8].try_into().unwrap())
}

#[test]
fn owns_one_connection_subscribes_pulls_unsubscribes_and_exits() {
    let input = [
        frame(1, 1, None),
        frame(2, 2, Some(2)),
        frame(3, 3, None),
        frame(3, 4, None),
        frame(4, 5, None),
        frame(5, 6, None),
    ]
    .concat();
    let started = Instant::now();
    let output = run(&input);
    assert!(output.status.success());
    let mut response = &output.stdout[..];
    let hello = reply(&mut response, 1, 1, 8);
    assert_eq!(&hello[..4], &7u32.to_le_bytes());
    assert_eq!(&hello[4..], &(SNAPSHOT as u32).to_le_bytes());
    reply(&mut response, 2, 2, 0);
    let sample = reply(&mut response, 3, 3, SNAPSHOT);
    let cached = reply(&mut response, 3, 4, SNAPSHOT);
    if started.elapsed() < Duration::from_secs(2) {
        assert_eq!(sample, cached);
    }
    assert_eq!(u64_at(sample, 0), 1);
    let mask = u64_at(sample, 8);
    assert_eq!(mask >> 21, 0);
    if cfg!(windows) {
        assert_ne!(mask & (1 << 8), 0);
        assert!(u64_at(sample, 16 + 8 * 8) > 0);
    } else {
        assert_eq!(mask, 0);
    }
    for i in 0..21 {
        if mask & (1 << i) == 0 {
            assert_eq!(u64_at(sample, 16 + 8 * i), 0);
        }
    }
    reply(&mut response, 4, 5, 0);
    reply(&mut response, 5, 6, 0);
    assert!(response.is_empty());
}

#[test]
fn rejects_bounded_protocol_violations_without_running_operations() {
    let mut wrong_version = frame(1, 1, None);
    wrong_version[4] = 2;
    let mut sized = frame(1, 1, None);
    sized[12..].copy_from_slice(&u32::MAX.to_le_bytes());
    let wrong_order = frame(3, 1, None);
    let duplicate = [frame(1, 1, None), frame(2, 1, Some(1))].concat();
    let no_subscription = [frame(1, 1, None), frame(3, 2, None)].concat();
    let invalid_mode = [frame(1, 1, None), frame(2, 2, Some(3))].concat();
    let after_unsubscribe = [
        frame(1, 1, None),
        frame(2, 2, Some(1)),
        frame(4, 3, None),
        frame(3, 4, None),
    ]
    .concat();
    for (input, response_bytes) in [
        (wrong_version, 0),
        (sized, 0),
        (wrong_order, 0),
        (duplicate, 24),
        (no_subscription, 24),
        (invalid_mode, 24),
        (after_unsubscribe, 56),
        (b"NX12".to_vec(), 0),
    ] {
        let output = run(&input);
        assert_eq!(output.status.code(), Some(2));
        assert_eq!(output.stdout.len(), response_bytes);
    }
}

#[test]
fn dropped_parent_pipe_ends_without_an_orphan() {
    let output = run(&[frame(1, 1, None), frame(2, 2, Some(1))].concat());
    assert!(output.status.success());
    assert_eq!(output.stdout.len(), 40);
    let fresh = run(&[frame(1, 1, None), frame(5, 2, None)].concat());
    assert!(fresh.status.success());
    assert_eq!(fresh.stdout.len(), 40);
}

#[test]
fn caller_holding_a_partial_frame_does_not_keep_runtime_alive() {
    let mut child = fixture().spawn().unwrap();
    let mut writer = child.stdin.take().unwrap();
    writer.write_all(b"NX").unwrap();
    let from = Instant::now();
    // Keep writer open while the child enforces its own protocol timeout.
    // CI must also have an independent, short upper bound.
    while child.try_wait().unwrap().is_none() {
        if from.elapsed() >= Duration::from_secs(8) {
            drop(writer);
            let _ = child.kill();
            let _ = child.wait();
            panic!("owned runtime exceeded its cold-idle test budget");
        }
        std::thread::sleep(Duration::from_millis(20));
    }
    drop(writer);
    let output = child.wait_with_output().unwrap();
    assert!(output.status.success());
    assert!(output.stdout.is_empty());
    assert!(from.elapsed() >= Duration::from_secs(2));
}
