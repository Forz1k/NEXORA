//! Fixed, private Desktop Worker protocol; deliberately not part of the public
//! named Runtime channel. The job and process-generation checks are in tray.
use std::io::{self, Write};
use std::sync::mpsc::{Receiver, RecvTimeoutError};
use std::time::Duration;

pub(crate) const FRAME: usize = 24;
pub(crate) const START: u8 = 1;
pub(crate) const APPLY: u8 = 2;
pub(crate) const STOP: u8 = 3;
pub(crate) const ACK: u8 = 0x80;
pub(crate) const RELOAD: u16 = 1;
pub(crate) const POWER: u16 = 2;
pub(crate) const SUSPENDED: u16 = 4;
pub(crate) const MANUAL_ON: u16 = 8;
pub(crate) const MANUAL_OFF: u16 = 16;
pub(crate) const TOPOLOGY: u16 = 32;
pub(crate) const STANDBY_ARM: u16 = 64;
pub(crate) const STANDBY_DISARM: u16 = 128;

pub(crate) fn frame(kind: u8, flags: u16, id: u64, generation: u64) -> [u8; FRAME] {
    let mut bytes = *b"NXDW\x01\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0";
    bytes[5] = kind;
    bytes[6..8].copy_from_slice(&flags.to_le_bytes());
    bytes[8..16].copy_from_slice(&id.to_le_bytes());
    bytes[16..].copy_from_slice(&generation.to_le_bytes());
    bytes
}

/// One in-flight frame and one acknowledgement slot, never a lifetime message budget.
pub(crate) struct Session<W> {
    pub(crate) output: W,
    pub(crate) reply: Receiver<[u8; FRAME]>,
    pub(crate) next: u64,
    pub(crate) generation: u64,
}
impl<W: Write> Session<W> {
    pub(crate) fn exchange(&mut self, kind: u8, flags: u16, timeout: Duration) -> io::Result<()> {
        let id = self.next;
        let next = id.checked_add(1).ok_or(io::ErrorKind::InvalidData)?;
        // Private Windows pipe, 24 bytes maximum in flight; no WndProc writes.
        self.output
            .write_all(&frame(kind, flags, id, self.generation))?;
        let actual = self.reply.recv_timeout(timeout).map_err(|error| {
            if error == RecvTimeoutError::Timeout {
                io::ErrorKind::TimedOut
            } else {
                io::ErrorKind::BrokenPipe
            }
        })?;
        if actual != frame(ACK | kind, flags, id, self.generation) {
            return Err(io::ErrorKind::InvalidData.into());
        }
        self.next = next;
        Ok(())
    }
}

#[derive(Default)]
pub(crate) struct Pending {
    pub(crate) power: Option<bool>,
    pub(crate) manual: Option<bool>,
    pub(crate) reload: bool,
    pub(crate) topology: bool,
    pub(crate) standby_disarm: bool,
    pub(crate) stop: bool,
}
impl Pending {
    pub(crate) fn take(&mut self) -> Option<(u8, u16)> {
        if self.stop {
            return Some((STOP, 0));
        }
        let mut flags = 0;
        if let Some(active) = self.power.take() {
            flags |= POWER | if active { SUSPENDED } else { 0 };
        }
        if let Some(active) = self.manual.take() {
            flags |= if active { MANUAL_ON } else { MANUAL_OFF };
        }
        if std::mem::take(&mut self.standby_disarm) {
            flags |= STANDBY_DISARM;
        }
        if std::mem::take(&mut self.reload) {
            flags |= RELOAD;
        }
        if std::mem::take(&mut self.topology) {
            flags |= TOPOLOGY;
        }
        (flags != 0).then_some((APPLY, flags))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::{Arc, Mutex, mpsc};
    use std::thread;
    #[cfg(unix)]
    use std::{io::Read, os::unix::net::UnixStream};

    #[test]
    fn standby_disarm_is_coalesced_but_stop_wins_and_arm_is_start_only() {
        let mut pending = Pending {
            standby_disarm: true,
            reload: true,
            ..Pending::default()
        };
        assert_eq!(pending.take(), Some((APPLY, STANDBY_DISARM | RELOAD)));
        assert_eq!(pending.take(), None);
        pending.standby_disarm = true;
        pending.stop = true;
        assert_eq!(pending.take(), Some((STOP, 0)));
        assert_eq!(frame(START, POWER | STANDBY_ARM, 1, 123)[6..8], [66, 0]);
    }

    #[test]
    #[cfg(unix)]
    fn bounded_transport_survives_64_128_and_1000_real_pipe_exchanges() {
        for count in [64, 128, 1000] {
            let generation = (count + 1) as u64;
            let (left, mut right) = UnixStream::pair().unwrap();
            let mut reader = left.try_clone().unwrap();
            let (send, reply) = mpsc::sync_channel(1);
            let reaper = thread::spawn(move || {
                loop {
                    let mut data = [0; FRAME];
                    if reader.read_exact(&mut data).is_err() || send.send(data).is_err() {
                        break;
                    }
                }
            });
            let actor = thread::spawn(move || {
                let mut held = false;
                for t in 0..=count + 1 {
                    let (kind, flags) = if t == 0 {
                        (START, 0)
                    } else if t == count + 1 {
                        (STOP, 0)
                    } else {
                        (APPLY, if held { MANUAL_OFF } else { MANUAL_ON })
                    };
                    let mut data = [0; FRAME];
                    right.read_exact(&mut data).unwrap();
                    assert_eq!(data, frame(kind, flags, (t + 1) as u64, generation));
                    if t > 0 && t <= count {
                        held = !held;
                    }
                    right
                        .write_all(&frame(ACK | kind, flags, (t + 1) as u64, generation))
                        .unwrap();
                }
                assert!(!held);
            });
            let mut host = Session {
                output: left,
                reply,
                generation,
                next: 1,
            };
            let wait = Duration::from_secs(2);
            host.exchange(START, 0, wait).unwrap();
            for n in 0..count {
                host.exchange(APPLY, if n % 2 == 0 { MANUAL_ON } else { MANUAL_OFF }, wait)
                    .unwrap();
            }
            host.exchange(STOP, 0, wait).unwrap();
            assert_eq!(host.next, count as u64 + 3);
            drop(host);
            actor.join().unwrap();
            reaper.join().unwrap();
        }
    }

    #[test]
    fn rejects_wrong_generation_and_times_out_closed_and_stalled_workers() {
        let (sender, reply) = mpsc::sync_channel(1);
        let mut s = Session {
            output: Vec::new(),
            reply,
            generation: 1234,
            next: 1,
        };
        sender.send(frame(ACK | START, 0, 1, 1235)).unwrap();
        let short = Duration::from_millis(5);
        assert_eq!(
            s.exchange(START, 0, short).unwrap_err().kind(),
            io::ErrorKind::InvalidData
        );
        assert_eq!(s.next, 1);
        assert_eq!(
            s.exchange(START, 0, short).unwrap_err().kind(),
            io::ErrorKind::TimedOut
        );
        drop(sender);
        assert_eq!(
            s.exchange(START, 0, short).unwrap_err().kind(),
            io::ErrorKind::BrokenPipe
        );
    }

    #[test]
    fn concurrent_ui_intents_coalesce_by_domain_and_stop_always_wins() {
        let next = Arc::new(Mutex::new(Pending::default()));
        thread::scope(|s| {
            let a = next.clone();
            s.spawn(move || {
                for n in 0..1500 {
                    a.lock().unwrap().power = Some(n % 2 == 0);
                }
            });
            let b = next.clone();
            s.spawn(move || {
                for n in 0..1501 {
                    b.lock().unwrap().manual = Some(n % 2 == 0);
                }
            });
            let c = next.clone();
            s.spawn(move || {
                let mut n = c.lock().unwrap();
                n.reload = true;
                n.topology = true;
            });
        });
        let mut n = next.lock().unwrap();
        assert_eq!(
            n.take(),
            Some((APPLY, POWER | MANUAL_ON | TOPOLOGY | RELOAD))
        );
        assert_eq!(n.take(), None);
        n.power = Some(true);
        assert_eq!(n.take(), Some((APPLY, POWER | SUSPENDED)));
        n.stop = true;
        n.manual = Some(true);
        assert_eq!(n.take(), Some((STOP, 0)));
    }
}
