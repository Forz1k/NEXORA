#![deny(unsafe_op_in_unsafe_fn)]
//! One owned child with inherited stdin/stdout only. No listener or autostart.

mod care_worker;
#[cfg(any(test, all(windows, feature = "gsmtc-media")))]
pub mod island_media_center;
#[cfg(any(windows, test))]
mod island_model;
#[cfg(any(windows, test))]
pub mod island_system_status;
#[cfg(any(windows, test))]
mod lease;

#[cfg(any(windows, test))]
mod desktop_control;
#[cfg(windows)]
mod named;
mod runtime;
#[cfg(windows)]
mod tray;
#[cfg(any(windows, test))]
mod tray_retry;

use std::io::{self, Read, Write};
use std::process::ExitCode;
use std::sync::mpsc::{Receiver, sync_channel};
use std::time::{Duration, Instant};

const MAGIC: [u8; 4] = *b"NX10";
const VERSION: u16 = 1;
const HEADER: usize = 16;
const MAX_REQUESTS: u32 = 32;
const MAX_SESSION: Duration = Duration::from_secs(30);
const MAX_IDLE: Duration = Duration::from_secs(3);

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
struct Request {
    command: u16,
    id: u32,
}

fn request(input: &[u8; HEADER]) -> Option<Request> {
    let v16 = |i| u16::from_le_bytes([input[i], input[i + 1]]);
    let v32 = |i| u32::from_le_bytes([input[i], input[i + 1], input[i + 2], input[i + 3]]);
    let command = v16(6);
    let id = v32(8);
    (input[..4] == MAGIC
        && v16(4) == VERSION
        && matches!(command, 1..=3)
        && id != 0
        && v32(12) == 0)
        .then_some(Request { command, id })
}

enum Input {
    Request(Request),
    Eof,
    Invalid,
}

fn start_reader() -> Receiver<Input> {
    let (send, receive) = sync_channel(1);
    std::thread::spawn(move || {
        let input = io::stdin();
        let mut read = input.lock();
        loop {
            let mut frame = [0u8; HEADER];
            let message = match read.read(&mut frame[..1]) {
                Ok(0) => Input::Eof,
                Ok(_) if read.read_exact(&mut frame[1..]).is_ok() => {
                    request(&frame).map_or(Input::Invalid, Input::Request)
                }
                _ => Input::Invalid,
            };
            let finished = !matches!(message, Input::Request(_));
            if send.send(message).is_err() || finished {
                break;
            }
        }
    });
    receive
}

fn write_reply(out: &mut impl Write, req: Request, payload: &[u8]) -> io::Result<()> {
    out.write_all(&MAGIC)?;
    out.write_all(&VERSION.to_le_bytes())?;
    out.write_all(&(req.command | 0x8000).to_le_bytes())?;
    out.write_all(&req.id.to_le_bytes())?;
    out.write_all(&(payload.len() as u32).to_le_bytes())?;
    out.write_all(payload)?;
    out.flush()
}

fn run(read: Receiver<Input>, mut write: impl Write) -> u8 {
    let started = Instant::now();
    let mut previous = 0;
    for _ in 0..MAX_REQUESTS {
        let remaining = MAX_SESSION.saturating_sub(started.elapsed()).min(MAX_IDLE);
        if remaining.is_zero() {
            return 0;
        }
        let req = match read.recv_timeout(remaining) {
            Ok(Input::Request(x)) if x.id > previous => x,
            Ok(Input::Request(_) | Input::Invalid) => return 2,
            Ok(Input::Eof) | Err(_) => return 0,
        };
        previous = req.id;
        let mut payload = [0u8; 24];
        let length = match req.command {
            1 => 0, // identity/version acknowledged by the reply header
            2 => {
                let snapshot = nexora_telemetry::sample_shared();
                let mut valid = 0u64;
                if let Some(v) = snapshot.process.working_set_bytes {
                    valid |= 1;
                    payload[8..16].copy_from_slice(&v.to_le_bytes());
                }
                if let Some(v) = snapshot.process.private_bytes {
                    valid |= 2;
                    payload[16..24].copy_from_slice(&v.to_le_bytes());
                }
                payload[..8].copy_from_slice(&valid.to_le_bytes());
                payload.len()
            }
            3 => 0,
            _ => return 2,
        };
        if write_reply(&mut write, req, &payload[..length]).is_err() {
            return 2;
        }
        if req.command == 3 {
            break;
        }
    }
    0
}

fn main() -> ExitCode {
    let argv: Vec<_> = std::env::args_os().skip(1).take(5).collect();
    #[cfg(windows)]
    if let [flag] = &argv[..]
        && flag == "--island-session"
    {
        return ExitCode::from(tray::run_island_session());
    }
    #[cfg(windows)]
    if let [flag, owner, identity] = &argv[..]
        && flag == "--owned-island-session-v1"
    {
        return ExitCode::from(
            owner
                .to_str()
                .and_then(|p| p.parse::<u32>().ok())
                .zip(identity.to_str())
                .map_or(2, |(p, i)| tray::run_verified_island_session(p, i)),
        );
    }
    #[cfg(windows)]
    if let [flag, owner, identity] = &argv[..]
        && (flag == "--owned-island-gaming-session-v1"
            || flag == "--owned-island-gaming-session-v10")
    {
        return ExitCode::from(
            owner
                .to_str()
                .and_then(|p| p.parse::<u32>().ok())
                .zip(identity.to_str())
                .map_or(2, |(p, i)| {
                    tray::run_verified_island_gaming_session(
                        p,
                        i,
                        flag == "--owned-island-gaming-session-v10",
                    )
                }),
        );
    }
    #[cfg(windows)]
    if let [flag, owner, identity] = &argv[..]
        && flag == "--owned-gaming-trace-watch-v1"
    {
        return ExitCode::from(
            owner
                .to_str()
                .and_then(|p| p.parse::<u32>().ok())
                .zip(identity.to_str())
                .map_or(2, |(p, i)| tray::run_short_trace_watch(p, i)),
        );
    }
    #[cfg(windows)]
    if let [flag, owner, identity] = &argv[..]
        && flag == "--owned-gaming-profile-trace-v1"
    {
        return ExitCode::from(
            owner
                .to_str()
                .and_then(|p| p.parse::<u32>().ok())
                .zip(identity.to_str())
                .map_or(2, |(p, i)| tray::run_profile_trace_watch(p, i)),
        );
    }
    #[cfg(all(windows, nexora_pm_watch_qa))]
    if let [flag, owner, identity] = &argv[..]
        && flag == "--owned-gaming-trace-watch-qa-v1"
    {
        return ExitCode::from(
            owner
                .to_str()
                .and_then(|p| p.parse::<u32>().ok())
                .zip(identity.to_str())
                .map_or(2, |(p, i)| tray::run_trace_watch_qa(p, i)),
        );
    }
    #[cfg(windows)]
    if let [flag] = &argv[..]
        && flag == "--gaming-hub-preview-v1"
    {
        return ExitCode::from(tray::run_gaming_preview());
    }
    // Child-only fixed endpoint; it rejects ambient/direct invocation
    // before capture unless the true pipe origin and verified package match.
    #[cfg(windows)]
    if let [flag] = &argv[..]
        && flag == "--owned-clipboard-worker-v1"
    {
        return ExitCode::from(tray::run_clipboard_worker());
    }
    #[cfg(all(windows, nexora_clipboard_hosted_qa))]
    if let [flag, owner, identity] = &argv[..]
        && flag == "--qa-clipboard-package-worker"
    {
        return ExitCode::from(
            owner
                .to_str()
                .and_then(|p| p.parse::<u32>().ok())
                .zip(identity.to_str())
                .map_or(2, |(p, i)| tray::qa_clipboard_worker(p, i)),
        );
    }
    if argv.first().is_some_and(|s| s == "--care-scan-v20") {
        return ExitCode::from(match &argv[..] {
            [_] => care_worker::run(None),
            [_, test] => test
                .to_str()
                .and_then(|v| v.strip_prefix("--hosted-fixture="))
                .map_or(2, |f| care_worker::run(Some(f))),
            _ => 2,
        });
    }
    if let [flag, fixture @ ..] = &argv[..]
        && flag == "--qa-plan-pipe-v18"
    {
        return ExitCode::from(nexora_bench::run_scan_fixture(fixture, true));
    }
    #[cfg(windows)]
    if let [flag, owner, identity] = &argv[..]
        && flag == "--owned-v20-desktop-control-crash"
        && let (Some(owner), Some(identity)) = (owner.to_str(), identity.to_str())
        && let Ok(owner) = owner.parse::<u32>()
    {
        return ExitCode::from(tray::qa_desktop_crash(owner, identity));
    }
    #[cfg(windows)]
    if let [flag, ticket, owner, identity] = &argv[..]
        && flag == "--owned-v18-app-local-reopen"
        && ticket
            .to_str()
            .is_some_and(|s| s.len() == 32 && s.bytes().all(|b| b.is_ascii_hexdigit()))
        && let (Some(owner), Some(identity)) = (owner.to_str(), identity.to_str())
        && let Ok(owner) = owner.parse::<u32>()
    {
        return ExitCode::from(tray::qa_reopen(owner, identity));
    }
    #[cfg(windows)]
    if let [flag, ticket] = &argv[..]
        && flag == "--local-runtime-v13"
    {
        return ExitCode::from(ticket.to_str().map_or(2, named::run));
    }
    #[cfg(windows)]
    if let [flag, ticket] = &argv[..]
        && flag == "--local-runtime-v14-headless"
    {
        return ExitCode::from(ticket.to_str().map_or(2, named::run_headless_v14));
    }
    #[cfg(windows)]
    if let [flag, ticket, owner, identity] = &argv[..]
        && (flag == "--local-runtime-v14-tray"
            || flag == "--local-runtime-v15-session"
            || flag == "--local-runtime-v19-desktop-qa")
        && let (Some(ticket), Some(owner), Some(identity)) =
            (ticket.to_str(), owner.to_str(), identity.to_str())
        && let Ok(owner) = owner.parse::<u32>()
    {
        let isolated = flag == "--local-runtime-v19-desktop-qa";
        let persistent = flag == "--local-runtime-v15-session" || isolated;
        return ExitCode::from(named::run_tray(
            ticket, owner, identity, persistent, isolated,
        ));
    }
    let mut arguments = argv.into_iter();
    match (arguments.next(), arguments.next()) {
        (None, None) => {}
        (Some(flag), None) if flag == "--owned-runtime-v12" => {
            return ExitCode::from(runtime::run());
        }
        _ => return ExitCode::from(2),
    }
    let stdout = io::stdout();
    // Bound a parent that sends requests but stops draining the reply pipe. No persistent process.
    std::thread::spawn(|| {
        std::thread::sleep(MAX_SESSION);
        std::process::exit(2);
    });
    ExitCode::from(run(start_reader(), stdout.lock()))
}
