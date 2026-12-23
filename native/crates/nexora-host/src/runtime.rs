//! An opt-in request/response Runtime over an owned child's inherited pipes.
//! Waiting for input never starts an OS sampling loop. No background service.
use nexora_telemetry::{RawSample, RuntimeSnapshot};
use std::io::{self, Read, Write};
use std::sync::mpsc::{Receiver, RecvTimeoutError, sync_channel};
use std::sync::{Arc, Condvar, Mutex};
use std::time::{Duration, Instant};

const MAGIC: [u8; 4] = *b"NX12";
const HEADER: usize = 16;
const VERSION: u16 = 1;
const SNAPSHOT_FIELDS: usize = 21;
const SNAPSHOT_BYTES: usize = 16 + 8 * SNAPSHOT_FIELDS;
const CAPABILITIES: u32 = 0b111;
const MAX_REQUESTS: u32 = 36_000;
const SESSION: Duration = Duration::from_secs(3_600);
const ACTIVE_IDLE: Duration = Duration::from_secs(15);
const COLD_IDLE: Duration = Duration::from_secs(3);
const OUTPUT_TIMEOUT: Duration = Duration::from_secs(2);

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
enum Mode {
    Normal,
    Economy,
}

impl Mode {
    fn interval(self) -> Duration {
        match self {
            Self::Normal => Duration::from_millis(500),
            Self::Economy => Duration::from_secs(2),
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Operation {
    Hello,
    Subscribe(Mode),
    Snapshot,
    Unsubscribe,
    Shutdown,
}

impl Operation {
    fn code(self) -> u16 {
        match self {
            Self::Hello => 1,
            Self::Subscribe(_) => 2,
            Self::Snapshot => 3,
            Self::Unsubscribe => 4,
            Self::Shutdown => 5,
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
struct Request {
    id: u32,
    op: Operation,
}

fn request(input: &mut impl Read) -> io::Result<Option<Request>> {
    let bad = || io::Error::from(io::ErrorKind::InvalidData);
    let mut frame = [0; HEADER];
    if input.read(&mut frame[..1])? == 0 {
        return Ok(None);
    }
    input.read_exact(&mut frame[1..])?;
    let tag = u16::from_le_bytes([frame[6], frame[7]]);
    let id = u32::from_le_bytes(frame[8..12].try_into().unwrap());
    let length = u32::from_le_bytes(frame[12..16].try_into().unwrap());
    if frame[..4] != MAGIC || u16::from_le_bytes([frame[4], frame[5]]) != VERSION || id == 0 {
        return Err(bad());
    }
    let op = match (tag, length) {
        (1, 0) => Operation::Hello,
        (2, 4) => {
            let mut mode = [0; 4];
            input.read_exact(&mut mode)?;
            Operation::Subscribe(match u32::from_le_bytes(mode) {
                1 => Mode::Normal,
                2 => Mode::Economy,
                _ => return Err(bad()),
            })
        }
        (3, 0) => Operation::Snapshot,
        (4, 0) => Operation::Unsubscribe,
        (5, 0) => Operation::Shutdown,
        _ => return Err(bad()),
    };
    Ok(Some(Request { id, op }))
}

fn start_reader() -> Receiver<io::Result<Option<Request>>> {
    let (send, receive) = sync_channel(1);
    std::thread::spawn(move || {
        let stdin = io::stdin();
        let mut input = stdin.lock();
        loop {
            let next = request(&mut input);
            let stop = !matches!(&next, Ok(Some(_)));
            if send.send(next).is_err() || stop {
                return;
            }
        }
    });
    receive
}

#[derive(Default)]
struct Broker {
    mode: Option<Mode>,
    cached: Option<(Instant, RawSample, [u8; SNAPSHOT_BYTES])>,
    sequence: u64,
}

fn fields(snapshot: RuntimeSnapshot, before: Option<&RawSample>) -> [Option<u64>; SNAPSHOT_FIELDS] {
    let sample = snapshot.sample;
    let counts = snapshot.counters;
    let rates = before.map(|previous| nexora_telemetry::cpu_rates(previous, &sample));
    [
        (sample.monotonic_100ns != 0).then_some(sample.monotonic_100ns),
        (sample.logical_processors != 0).then_some(u64::from(sample.logical_processors)),
        sample.system_cpu.map(|x| x.idle_100ns),
        sample.system_cpu.map(|x| x.kernel_100ns),
        sample.system_cpu.map(|x| x.user_100ns),
        sample.memory.map(|x| x.physical_total_bytes),
        sample.memory.map(|x| x.physical_available_bytes),
        sample.process.cpu_100ns,
        sample.process.working_set_bytes,
        sample.process.private_bytes,
        sample.process.read_transfer_bytes,
        sample.process.write_transfer_bytes,
        counts.uptime_millis,
        counts.system_commit_bytes,
        counts.system_commit_limit_bytes,
        counts.system_process_count.map(u64::from),
        counts.system_thread_count.map(u64::from),
        counts.own_handle_count.map(u64::from),
        counts.own_peak_working_set_bytes,
        rates.and_then(|x| x.system_basis_points).map(u64::from),
        rates.and_then(|x| x.process_basis_points).map(u64::from),
    ]
}

impl Broker {
    fn snapshot(
        &mut self,
        now: Instant,
        measure: impl FnOnce() -> RuntimeSnapshot,
    ) -> Option<[u8; SNAPSHOT_BYTES]> {
        let interval = self.mode?.interval();
        if let Some((when, _, bytes)) = &self.cached
            && now.saturating_duration_since(*when) < interval
        {
            return Some(*bytes);
        }
        let current = measure();
        let previous = self.cached.as_ref().map(|(_, previous, _)| previous);
        self.sequence = self.sequence.checked_add(1)?;
        let mut mask = 0u64;
        let mut bytes = [0; SNAPSHOT_BYTES];
        bytes[..8].copy_from_slice(&self.sequence.to_le_bytes());
        for (index, value) in fields(current, previous).into_iter().enumerate() {
            if let Some(value) = value {
                mask |= 1 << index;
                let start = 16 + 8 * index;
                bytes[start..start + 8].copy_from_slice(&value.to_le_bytes());
            }
        }
        bytes[8..16].copy_from_slice(&mask.to_le_bytes());
        self.cached = Some((now, current.sample, bytes));
        Some(bytes)
    }

    fn unsubscribe(&mut self) {
        self.mode = None;
        self.cached = None;
    }
}

#[derive(Clone)]
struct Deadline {
    state: Arc<(Mutex<Option<Instant>>, Condvar)>,
    end: Instant,
}

impl Deadline {
    fn start(end: Instant) -> Self {
        let monitor = Self {
            state: Arc::new((Mutex::new(None), Condvar::new())),
            end,
        };
        let worker = monitor.clone();
        // Non-blocking std::io pipe writes are not portable. A single sleeping
        // watchdog bounds blocked I/O; no poll/read timeout thread per message.
        std::thread::spawn(move || {
            let (guard, changed) = &*worker.state;
            let mut pending = guard.lock().unwrap();
            loop {
                let latest = pending.map_or(worker.end, |due| due.min(worker.end));
                let remaining = latest.saturating_duration_since(Instant::now());
                if remaining.is_zero() {
                    std::process::exit(3);
                }
                (pending, _) = changed.wait_timeout(pending, remaining).unwrap();
            }
        });
        monitor
    }

    fn arm(&self) {
        let (guard, changed) = &*self.state;
        *guard.lock().unwrap() = Some(Instant::now() + OUTPUT_TIMEOUT);
        changed.notify_one();
    }

    fn disarm(&self) {
        let (guard, changed) = &*self.state;
        *guard.lock().unwrap() = None;
        changed.notify_one();
    }
}

fn reply(output: &mut impl Write, req: Request, body: &[u8]) -> io::Result<()> {
    let mut bytes = [0; HEADER + SNAPSHOT_BYTES];
    bytes[..4].copy_from_slice(&MAGIC);
    bytes[4..6].copy_from_slice(&VERSION.to_le_bytes());
    bytes[6..8].copy_from_slice(&(req.op.code() | 0x8000).to_le_bytes());
    bytes[8..12].copy_from_slice(&req.id.to_le_bytes());
    bytes[12..16].copy_from_slice(&(body.len() as u32).to_le_bytes());
    bytes[HEADER..HEADER + body.len()].copy_from_slice(body);
    output.write_all(&bytes[..HEADER + body.len()])?;
    output.flush()
}

pub fn run() -> u8 {
    let monitor = Deadline::start(Instant::now() + SESSION);
    let incoming = start_reader();
    let stdout = io::stdout();
    let mut output = stdout.lock();
    let mut session = Session::default();
    for _ in 0..MAX_REQUESTS {
        let idle = if session.broker.mode.is_some() {
            ACTIVE_IDLE
        } else {
            COLD_IDLE
        };
        let wait = monitor
            .end
            .saturating_duration_since(Instant::now())
            .min(idle);
        let req = match incoming.recv_timeout(wait) {
            Ok(Ok(Some(x))) => x,
            Ok(Err(_)) => return 2,
            Ok(Ok(None)) | Err(RecvTimeoutError::Disconnected) => return 0,
            Err(RecvTimeoutError::Timeout) => {
                return if Instant::now() >= monitor.end { 3 } else { 0 };
            }
        };
        let Some((bytes, length)) = session.respond(req) else {
            return 2;
        };
        monitor.arm();
        let written = reply(&mut output, req, &bytes[..length]);
        monitor.disarm();
        if written.is_err() {
            return 2;
        }
        if req.op == Operation::Shutdown {
            return 0;
        }
    }
    0
}

#[derive(Default)]
struct Session {
    broker: Broker,
    previous: u32,
}

impl Session {
    fn respond(&mut self, req: Request) -> Option<([u8; SNAPSHOT_BYTES], usize)> {
        if req.id <= self.previous || (self.previous == 0) != (req.op == Operation::Hello) {
            return None;
        }
        self.previous = req.id;
        let mut bytes = [0; SNAPSHOT_BYTES];
        let length = match req.op {
            Operation::Hello => {
                bytes[..4].copy_from_slice(&CAPABILITIES.to_le_bytes());
                bytes[4..8].copy_from_slice(&(SNAPSHOT_BYTES as u32).to_le_bytes());
                8
            }
            Operation::Subscribe(mode) => {
                self.broker.mode = Some(mode);
                0
            }
            Operation::Snapshot => {
                bytes = self
                    .broker
                    .snapshot(Instant::now(), nexora_telemetry::runtime_snapshot_shared)?;
                bytes.len()
            }
            Operation::Unsubscribe => {
                self.broker.unsubscribe();
                0
            }
            Operation::Shutdown => 0,
        };
        Some((bytes, length))
    }
}

/// Named transport sets an absolute read/write deadline for each complete frame.
#[cfg(windows)]
pub(crate) trait LocalConnection: Read + Write {
    fn deadline(&mut self, end: Instant);
}

#[cfg(windows)]
pub(crate) fn serve_local(
    io: &mut impl LocalConnection,
    end: Option<Instant>,
    tray_caps: impl Fn() -> u32,
) -> bool {
    let mut session = Session::default();
    for _ in 0..MAX_REQUESTS {
        io.deadline(crate::lease::frame_deadline(
            Instant::now(),
            ACTIVE_IDLE,
            end,
        ));
        let Ok(Some(req)) = request(io) else {
            return false;
        };
        let Some((mut bytes, length)) = session.respond(req) else {
            return false;
        };
        if req.op == Operation::Hello {
            bytes[..4].copy_from_slice(&(CAPABILITIES | tray_caps()).to_le_bytes());
        }
        io.deadline(crate::lease::frame_deadline(
            Instant::now(),
            OUTPUT_TIMEOUT,
            end,
        ));
        if reply(io, req, &bytes[..length]).is_err() {
            return false;
        }
        if req.op == Operation::Shutdown {
            // Give the peer a bounded opportunity to drain the acknowledgment.
            io.deadline(crate::lease::frame_deadline(
                Instant::now(),
                Duration::from_secs(1),
                end,
            ));
            let _ = io.read(&mut [0u8; 1]);
            return true;
        }
    }
    false
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::cell::Cell;

    #[test]
    fn broker_demands_once_per_effective_cadence_and_stops_without_a_subscriber() {
        let value = Cell::new(0);
        let measure = || {
            value.set(value.get() + 1);
            let sample = RawSample {
                monotonic_100ns: value.get(),
                ..RawSample::default()
            };
            RuntimeSnapshot {
                sample,
                counters: Default::default(),
            }
        };
        let from = Instant::now();
        let mut broker = Broker::default();
        assert_eq!(broker.snapshot(from, measure), None);
        assert_eq!(value.get(), 0);
        broker.mode = Some(Mode::Normal);
        let first = broker.snapshot(from, measure).unwrap();
        assert_eq!(
            broker.snapshot(from + Duration::from_millis(499), measure),
            Some(first)
        );
        let next = broker
            .snapshot(from + Duration::from_millis(500), measure)
            .unwrap();
        assert_ne!(next, first);
        broker.mode = Some(Mode::Economy);
        assert_eq!(
            broker.snapshot(from + Duration::from_millis(2_499), measure),
            Some(next)
        );
        assert_ne!(
            broker.snapshot(from + Duration::from_millis(2_500), measure),
            Some(next)
        );
        assert_eq!(value.get(), 3);
        broker.unsubscribe();
        assert_eq!(
            broker.snapshot(from + Duration::from_secs(5), measure),
            None
        );
        assert_eq!(value.get(), 3);
        broker.mode = Some(Mode::Normal);
        let restarted = broker
            .snapshot(from + Duration::from_secs(6), measure)
            .unwrap();
        assert_eq!(u64::from_le_bytes(restarted[..8].try_into().unwrap()), 4);
        assert_eq!(u64::from_le_bytes(restarted[8..16].try_into().unwrap()), 1);
    }
}
