//! Passive sampling of one explicitly selected interface. No sockets or traffic.
//! Interface octets are not per-process speeds, rates for sockets, or a loss measurement.

const MIN_INTERVAL_MS: u64 = 500;
const MAX_INTERVAL_MS: u64 = 15_000;

/// The selected interface's cumulative octet counters.
/// Private identity fields are only used to invalidate deltas across interface changes.
#[derive(Clone, Copy, PartialEq, Eq)]
pub struct InterfaceNetworkSample {
    pub interface_index: u32,
    pub monotonic_millis: u64,
    pub received_octets: u64,
    pub sent_octets: u64,
    interface_luid: u64,
    interface_guid: [u32; 4],
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct InterfaceNetworkRates {
    pub received_bytes_per_second: u64,
    pub sent_bytes_per_second: u64,
}

/// Why an interface speed is (or is not) available for the latest pair.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum InterfaceNetworkStatus {
    Measured(InterfaceNetworkRates),
    Unavailable,
    AwaitingBaseline,
    InterfaceChanged,
    IntervalTooShort,
    Stale,
    ClockReset,
    CounterReset,
    OutOfRange,
}

/// Reads counters for a nonzero Windows interface index; disconnected/unavailable is absent.
pub fn interface_network_sample(interface_index: u32) -> Option<InterfaceNetworkSample> {
    if interface_index == 0 {
        return None;
    }
    #[cfg(windows)]
    return windows::query(interface_index);
    #[cfg(not(windows))]
    None
}

/// Uses two readings for the same operational interface within 0.5–15 s.
/// A changed identity, counter reset, implausible arithmetic or clock rollback returns None.
pub fn interface_network_rates(
    previous: InterfaceNetworkSample,
    current: InterfaceNetworkSample,
) -> Option<InterfaceNetworkRates> {
    match interface_network_status(Some(previous), Some(current)) {
        InterfaceNetworkStatus::Measured(rates) => Some(rates),
        _ => None,
    }
}

/// A missing read must replace the caller's prior baseline, not be treated as zero traffic.
/// Reset/change/stale states are a reason to take a fresh baseline rather than infer a speed.
pub fn interface_network_status(
    previous: Option<InterfaceNetworkSample>,
    current: Option<InterfaceNetworkSample>,
) -> InterfaceNetworkStatus {
    use InterfaceNetworkStatus as Status;
    let Some(current) = current else {
        return Status::Unavailable;
    };
    let Some(previous) = previous else {
        return Status::AwaitingBaseline;
    };
    if previous.interface_index != current.interface_index
        || previous.interface_luid != current.interface_luid
        || previous.interface_guid != current.interface_guid
    {
        return Status::InterfaceChanged;
    }
    let Some(elapsed) = current
        .monotonic_millis
        .checked_sub(previous.monotonic_millis)
    else {
        return Status::ClockReset;
    };
    if elapsed < MIN_INTERVAL_MS {
        return Status::IntervalTooShort;
    }
    if elapsed > MAX_INTERVAL_MS {
        return Status::Stale;
    }
    let (Some(rx), Some(tx)) = (
        current
            .received_octets
            .checked_sub(previous.received_octets),
        current.sent_octets.checked_sub(previous.sent_octets),
    ) else {
        return Status::CounterReset;
    };
    let per_second = |delta| u64::try_from(u128::from(delta) * 1000 / u128::from(elapsed)).ok();
    let (Some(received_bytes_per_second), Some(sent_bytes_per_second)) =
        (per_second(rx), per_second(tx))
    else {
        return Status::OutOfRange;
    };
    Status::Measured(InterfaceNetworkRates {
        received_bytes_per_second,
        sent_bytes_per_second,
    })
}

/// Local interface state, never Internet reachability, routing preference, radio power
/// or a VPN status. No interface identifier, address, name, SSID or history is returned.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum LocalLinkState {
    /// At least one recognized hardware link reports operational, enabled and media-connected.
    Active,
    /// Recognized hardware exists but no active link was confirmed.
    Inactive,
    /// Completed enumeration did not include a recognized hardware interface of this kind.
    NotEnumerated,
    /// Reported state is unknown or contradictory.
    Indeterminate,
    /// Source unavailable, failed, delayed, or exceeded the bounded table scope.
    #[default]
    Unavailable,
}
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct LocalLinks {
    pub ethernet: LocalLinkState,
    pub wifi: LocalLinkState,
}
/// Passive local hardware link observations. No socket, ping, DNS, address or scan.
pub fn local_link_status() -> LocalLinks {
    #[cfg(windows)]
    return windows::query_links().unwrap_or_default();
    #[cfg(not(windows))]
    LocalLinks::default()
}

#[cfg(any(windows, test))]
#[derive(Clone, Copy)]
struct LinkRow {
    kind: u32,
    tunnel: u32,
    medium: u32,
    physical: u32,
    flags: u8,
    oper: u32,
    admin: u32,
    media: u32,
}
#[cfg(any(windows, test))]
#[derive(Clone, Copy)]
enum LinkKind {
    Ethernet,
    Wifi,
}
#[cfg(any(windows, test))]
fn classify_link(row: LinkRow) -> Option<(LinkKind, LocalLinkState)> {
    // MIB_IF_ROW2 SDK bitfield: HardwareInterface, FilterInterface, ...
    // EndPointInterface excludes devices which are not true network interfaces.
    if row.flags & 1 == 0 || row.flags & (2 | 128) != 0 || row.tunnel != 0 {
        return None;
    }
    let kind = match (row.kind, row.physical, row.medium) {
        (71, 0 | 1 | 9, _) | (6, 1 | 9, _) => LinkKind::Wifi,
        (71, _, _) => return Some((LinkKind::Wifi, LocalLinkState::Indeterminate)),
        (6, 14, _) | (6, 0, 0 | 5) => LinkKind::Ethernet,
        _ => return None,
    };
    // NotAuthenticated/NotMediaConnected/Paused/LowPower contradict an active link.
    let flags_inactive = row.flags & (8 | 16 | 32 | 64) != 0;
    let state = if row.oper == 1 && row.admin == 1 && row.media == 1 && !flags_inactive {
        LocalLinkState::Active
    } else if row.oper == 1 {
        // A mixed/racing record must not become an on/off assertion.
        LocalLinkState::Indeterminate
    } else if matches!(row.oper, 2 | 3 | 5 | 6 | 7)
        || matches!(row.admin, 2 | 3)
        || row.media == 2
        || flags_inactive
    {
        LocalLinkState::Inactive
    } else {
        LocalLinkState::Indeterminate
    };
    Some((kind, state))
}
#[cfg(any(windows, test))]
fn aggregate_links(rows: impl Iterator<Item = LinkRow>) -> LocalLinks {
    fn merge(a: LocalLinkState, b: LocalLinkState) -> LocalLinkState {
        use LocalLinkState::*;
        if a == Active || b == Active {
            Active
        } else if a == Indeterminate || b == Indeterminate {
            Indeterminate
        } else if a == Inactive || b == Inactive {
            Inactive
        } else {
            NotEnumerated
        }
    }
    let mut result = LocalLinks {
        ethernet: LocalLinkState::NotEnumerated,
        wifi: LocalLinkState::NotEnumerated,
    };
    for row in rows {
        if let Some((kind, state)) = classify_link(row) {
            let dest = match kind {
                LinkKind::Ethernet => &mut result.ethernet,
                LinkKind::Wifi => &mut result.wifi,
            };
            *dest = merge(*dest, state);
        }
    }
    result
}

#[cfg(windows)]
mod windows {
    use super::*;
    use std::mem::{offset_of, size_of};

    const IF_OPER_STATUS_UP: u32 = 1;

    // Windows SDK netioapi.h MIB_IF_ROW2. The two GUIDs occupy 16 bytes each,
    // aligned at four bytes (GUID starts with a DWORD); bytes are preserved opaquely.
    // NET_LUID is the 64-bit Value member of its SDK union.
    #[repr(C)]
    struct MibIfRow2 {
        interface_luid: u64,
        interface_index: u32,
        interface_guid: [u32; 4],
        alias: [u16; 257],
        description: [u16; 257],
        physical_address_length: u32,
        physical_address: [u8; 32],
        permanent_physical_address: [u8; 32],
        mtu: u32,
        interface_type: u32,
        tunnel_type: u32,
        media_type: u32,
        physical_medium_type: u32,
        access_type: u32,
        direction_type: u32,
        interface_and_oper_status_flags: u8,
        oper_status: u32,
        admin_status: u32,
        media_connect_state: u32,
        network_guid: [u32; 4],
        connection_type: u32,
        transmit_link_speed: u64,
        receive_link_speed: u64,
        in_octets: u64,
        in_ucast_pkts: u64,
        in_nucast_pkts: u64,
        in_discards: u64,
        in_errors: u64,
        in_unknown_protos: u64,
        in_ucast_octets: u64,
        in_multicast_octets: u64,
        in_broadcast_octets: u64,
        out_octets: u64,
        out_ucast_pkts: u64,
        out_nucast_pkts: u64,
        out_discards: u64,
        out_errors: u64,
        out_ucast_octets: u64,
        out_multicast_octets: u64,
        out_broadcast_octets: u64,
        out_queue_length: u64,
    }
    const _: () = {
        assert!(size_of::<MibIfRow2>() == 1352);
        assert!(offset_of!(MibIfRow2, interface_index) == 8);
        assert!(offset_of!(MibIfRow2, oper_status) == 1156);
        assert!(offset_of!(MibIfRow2, in_octets) == 1208);
        assert!(offset_of!(MibIfRow2, out_octets) == 1280);
    };

    #[repr(C)]
    struct MibIfTable2 {
        num_entries: u32,
        rows: [MibIfRow2; 1],
    }
    const _: () = {
        assert!(offset_of!(MibIfTable2, rows) == 8);
    };
    #[link(name = "iphlpapi")]
    extern "system" {
        fn GetIfEntry2(row: *mut MibIfRow2) -> u32;
        fn GetIfTable2(table: *mut *mut MibIfTable2) -> u32;
        fn FreeMibTable(memory: *mut std::ffi::c_void);
        #[cfg(test)]
        fn GetBestInterface(destination_ipv4: u32, interface_index: *mut u32) -> u32;
    }

    #[link(name = "kernel32")]
    extern "system" {
        fn GetTickCount64() -> u64;
    }

    struct OwnedTable(*mut MibIfTable2);
    impl Drop for OwnedTable {
        fn drop(&mut self) {
            unsafe { FreeMibTable(self.0.cast()) }
        }
    }
    pub(super) fn query_links() -> Option<LocalLinks> {
        const MAX_ENTRIES: u32 = 4096;
        let started = unsafe { GetTickCount64() };
        let mut table = std::ptr::null_mut();
        if unsafe { GetIfTable2(&mut table) } != 0 || table.is_null() {
            return None;
        }
        let owned = OwnedTable(table);
        // The SDK allocates an aligned table including NumEntries valid rows. Do not
        // copy identity fields, and never traverse an excessive or null returned table.
        let count = unsafe { std::ptr::addr_of!((*owned.0).num_entries).read() };
        if count > MAX_ENTRIES {
            return None;
        }
        let result = if count == 0 {
            aggregate_links(std::iter::empty())
        } else {
            let first = unsafe { std::ptr::addr_of!((*owned.0).rows) }.cast::<MibIfRow2>();
            aggregate_links((0..count as usize).map(|i| {
                let row = unsafe { &*first.add(i) };
                LinkRow {
                    kind: row.interface_type,
                    tunnel: row.tunnel_type,
                    medium: row.media_type,
                    physical: row.physical_medium_type,
                    flags: row.interface_and_oper_status_flags,
                    oper: row.oper_status,
                    admin: row.admin_status,
                    media: row.media_connect_state,
                }
            }))
        };
        (unsafe { GetTickCount64() }.checked_sub(started)? <= 500).then_some(result)
    }
    pub(super) fn query(interface_index: u32) -> Option<InterfaceNetworkSample> {
        // SAFETY: the C representation is all integer fields and arrays with valid zero bits.
        // GetIfEntry2 expects InterfaceLuid zero when looking up an InterfaceIndex.
        let mut row: MibIfRow2 = unsafe { std::mem::zeroed() };
        row.interface_index = interface_index;
        // SAFETY: no arguments; reads the documented monotonic system uptime.
        let started = unsafe { GetTickCount64() };
        // SAFETY: exclusive writable SDK MIB_IF_ROW2-compatible buffer for the duration.
        let result = unsafe { GetIfEntry2(&mut row) };
        if result != 0
            || row.interface_index != interface_index
            || row.interface_luid == 0
            || row.oper_status != IF_OPER_STATUS_UP
        {
            return None;
        }
        // SAFETY: no arguments; returns the end timestamp on the same monotonic clock.
        let elapsed = unsafe { GetTickCount64() }.checked_sub(started)?;
        // A delayed API call is not a reliable sample for a short observation.
        if elapsed > 200 {
            return None;
        }
        Some(InterfaceNetworkSample {
            interface_index,
            monotonic_millis: started + elapsed / 2,
            received_octets: row.in_octets,
            sent_octets: row.out_octets,
            interface_luid: row.interface_luid,
            interface_guid: row.interface_guid,
        })
    }

    #[test]
    fn reads_loopback_interface_without_transmitting() {
        let mut index = 0;
        // SAFETY: the local 127.0.0.1 bytes are passed in network order; the DWORD
        // out-pointer is live, exclusive, and aligned. This queries a route, not a socket.
        assert_eq!(
            unsafe { GetBestInterface(u32::from_ne_bytes([127, 0, 0, 1]), &mut index) },
            0
        );
        let sample = interface_network_sample(index).expect("operational Windows loopback IPv4");
        assert_eq!(sample.interface_index, index);
        assert_ne!(sample.interface_luid, 0);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn reading(ms: u64, rx: u64, tx: u64) -> InterfaceNetworkSample {
        InterfaceNetworkSample {
            interface_index: 3,
            monotonic_millis: ms,
            received_octets: rx,
            sent_octets: tx,
            interface_luid: 42,
            interface_guid: [1, 2, 3, 4],
        }
    }

    #[test]
    fn known_interface_deltas_give_rates_including_real_zero() {
        let before = reading(1000, 1000, 500);
        let after = reading(1500, 1143, 500);
        assert_eq!(
            interface_network_rates(before, after),
            Some(InterfaceNetworkRates {
                received_bytes_per_second: 286,
                sent_bytes_per_second: 0,
            })
        );
    }

    #[test]
    fn resets_interface_changes_stale_and_overflow_remain_absent() {
        let normal = reading(2000, 200, 200);
        let start = reading(1000, 100, 100);
        for bad in [
            reading(999, 200, 200),
            reading(1499, 200, 200),
            reading(16_001, 200, 200),
            reading(2000, 99, 200),
            reading(2000, 200, 99),
            reading(1500, u64::MAX, 200),
            InterfaceNetworkSample {
                interface_index: 4,
                ..normal
            },
            InterfaceNetworkSample {
                interface_luid: 43,
                ..normal
            },
            InterfaceNetworkSample {
                interface_guid: [0; 4],
                ..normal
            },
        ] {
            assert!(interface_network_rates(start, bad).is_none());
        }
    }

    #[test]
    fn explains_unavailable_readings_without_synthetic_zero() {
        use InterfaceNetworkStatus as Status;
        let start = reading(1000, 100, 100);
        let now = reading(1500, 100, 100);
        assert_eq!(
            interface_network_status(Some(start), None),
            Status::Unavailable
        );
        assert_eq!(
            interface_network_status(None, Some(now)),
            Status::AwaitingBaseline
        );
        for (next, status) in [
            (
                InterfaceNetworkSample {
                    interface_index: 4,
                    ..now
                },
                Status::InterfaceChanged,
            ),
            (reading(999, 100, 100), Status::ClockReset),
            (reading(1499, 100, 100), Status::IntervalTooShort),
            (reading(16001, 100, 100), Status::Stale),
            (reading(1500, 99, 100), Status::CounterReset),
            (reading(1500, u64::MAX, 100), Status::OutOfRange),
            (now, Status::Measured(InterfaceNetworkRates::default())),
        ] {
            assert_eq!(interface_network_status(Some(start), Some(next)), status);
        }
    }

    #[test]
    fn impossible_interface_is_absent() {
        assert!(interface_network_sample(0).is_none());
        #[cfg(not(windows))]
        assert!(interface_network_sample(1).is_none());
    }
}

#[cfg(test)]
mod link_tests {
    use super::*;
    const UP: LinkRow = LinkRow {
        kind: 6,
        tunnel: 0,
        medium: 0,
        physical: 14,
        flags: 1,
        oper: 1,
        admin: 1,
        media: 1,
    };
    #[test]
    fn only_actual_reported_hardware_links_are_active() {
        use LocalLinkState::*;
        let wifi = LinkRow {
            kind: 71,
            physical: 9,
            ..UP
        };
        let legacy_wifi = LinkRow {
            kind: 6,
            physical: 1,
            ..UP
        };
        let virtual_row = LinkRow { flags: 0, ..UP };
        let filter = LinkRow { flags: 3, ..UP };
        let endpoint = LinkRow { flags: 129, ..UP };
        let tunnel = LinkRow {
            kind: 131,
            tunnel: 2,
            ..UP
        };
        let bt_pan = LinkRow { physical: 10, ..UP };
        let wwan = LinkRow { physical: 8, ..UP };
        assert_eq!(
            aggregate_links([virtual_row, filter, endpoint, tunnel, bt_pan, wwan].into_iter()),
            LocalLinks {
                ethernet: NotEnumerated,
                wifi: NotEnumerated
            }
        );
        assert_eq!(
            aggregate_links([UP, wifi, legacy_wifi].into_iter()),
            LocalLinks {
                ethernet: Active,
                wifi: Active
            }
        );
        let down = LinkRow {
            oper: 2,
            media: 2,
            ..wifi
        };
        let unknown = LinkRow {
            oper: 4,
            media: 0,
            ..wifi
        };
        let conflicting = LinkRow { media: 2, ..wifi };
        let paused = LinkRow { flags: 33, ..wifi };
        assert_eq!(aggregate_links([down].into_iter()).wifi, Inactive);
        assert_eq!(
            aggregate_links([unknown, down].into_iter()).wifi,
            Indeterminate
        );
        assert_eq!(
            aggregate_links([conflicting, paused].into_iter()).wifi,
            Indeterminate
        );
        assert_eq!(
            aggregate_links([down, unknown, wifi].into_iter()).wifi,
            Active
        );
        assert_eq!(
            LocalLinks::default(),
            LocalLinks {
                ethernet: Unavailable,
                wifi: Unavailable
            }
        );
    }
}
