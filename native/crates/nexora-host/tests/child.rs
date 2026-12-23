use std::io::{Read, Write};
use std::process::{Command, Stdio};

fn child() -> std::process::Child {
    Command::new(env!("CARGO_BIN_EXE_nexora-host"))
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .spawn()
        .unwrap()
}
fn frame(command: u16, id: u32) -> [u8; 16] {
    let mut f = [0u8; 16];
    f[..4].copy_from_slice(b"NX10");
    f[4..6].copy_from_slice(&1u16.to_le_bytes());
    f[6..8].copy_from_slice(&command.to_le_bytes());
    f[8..12].copy_from_slice(&id.to_le_bytes());
    f
}
#[test]
fn handshake_own_snapshot_close_and_eof() {
    let mut child = child();
    let mut writer = child.stdin.take().unwrap();
    let mut reader = child.stdout.take().unwrap();
    let mut header = [0u8; 16];
    for (command, bytes) in [(1, 0), (2, 24), (3, 0)] {
        writer.write_all(&frame(command, command.into())).unwrap();
        reader.read_exact(&mut header).unwrap();
        assert_eq!(&header[..4], b"NX10");
        assert_eq!(u16::from_le_bytes([header[6], header[7]]), 0x8000 | command);
        assert_eq!(
            u32::from_le_bytes(header[12..16].try_into().unwrap()),
            bytes
        );
        if bytes != 0 {
            let mut payload = [0u8; 24];
            reader.read_exact(&mut payload).unwrap();
            let mask = u64::from_le_bytes(payload[..8].try_into().unwrap());
            assert_eq!(mask & !3, 0);
            if !cfg!(windows) {
                assert_eq!(mask, 0);
            }
        }
    }
    drop(writer);
    assert!(child.wait().unwrap().success());
}
#[test]
fn rejects_payload_or_reused_id() {
    for bad_payload in [false, true] {
        let mut child = child();
        let mut writer = child.stdin.take().unwrap();
        let mut reader = child.stdout.take().unwrap();
        writer.write_all(&frame(1, 7)).unwrap();
        let mut reply = [0; 16];
        reader.read_exact(&mut reply).unwrap();
        let mut next = frame(1, if bad_payload { 8 } else { 7 });
        if bad_payload {
            next[12] = 1;
        }
        writer.write_all(&next).unwrap();
        drop(writer);
        assert_eq!(child.wait().unwrap().code(), Some(2));
    }
}
#[test]
fn disconnect_exits_without_reply() {
    let mut child = child();
    child.stdin.take();
    assert!(child.wait().unwrap().success());
}
