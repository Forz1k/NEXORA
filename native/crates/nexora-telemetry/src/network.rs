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
    if previous.interface_index != current.interface_index
        || previous.interface_luid != current.interface_luid
        || previous.interface_guid != current.interface_guid
    {
        return None;
    }
    let elapsed = current
        .monotonic_millis
        .checked_sub(previous.monotonic_millis)?;
    if !(MIN_INTERVAL_MS..=MAX_INTERVAL_MS).contains(&elapsed) {
        return None;
    }
    let per_second = |before: u64, after: u64| {
        let delta = u128::from(after.checked_sub(before)?);
        u64::try_from(delta * 1000 / u128::from(elapsed)).ok()
    };
    Some(InterfaceNetworkRates {
        received_bytes_per_second: per_second(previous.received_octets, current.received_octets)?,
        sent_bytes_per_second: per_second(previous.sent_octets, current.sent_octets)?,
    })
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

    #[link(name = "iphlpapi")]
    extern "system" {
        fn GetIfEntry2(row: *mut MibIfRow2) -> u32;
        #[cfg(test)]
        fn GetBestInterface(destination_ipv4: u32, interface_index: *mut u32) -> u32;
    }

    #[link(name = "kernel32")]
    extern "system" {
        fn GetTickCount64() -> u64;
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
    fn impossible_interface_is_absent() {
        assert!(interface_network_sample(0).is_none());
        #[cfg(not(windows))]
        assert!(interface_network_sample(1).is_none());
    }
}
