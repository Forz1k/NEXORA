#![forbid(unsafe_code)]
//! Separate QA workload: snapshots of this sampler, never the resources of Studio or another PID.
use nexora_telemetry::{
    interface_network_rates, interface_network_sample, runtime_snapshot, runtime_snapshot_shared,
};
use std::io::{self, Write};
use std::time::{Duration, Instant};

fn main() {
    if let Err(e) = run() {
        eprintln!("{e}");
        std::process::exit(2);
    }
}

fn run() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<_> = std::env::args().skip(1).collect();
    let (mode, count, interval_ms, network) = match args.as_slice() {
        [mode, count, interval] => (mode.as_str(), count.parse::<u32>()?, interval.parse::<u64>()?, None),
        [mode, count, interval, ifindex] => (mode.as_str(), count.parse::<u32>()?, interval.parse::<u64>()?, Some(ifindex.parse::<u32>()?)),
        _ => return Err("usage: snapshot_series <shared|direct> <samples> <interval-ms> [explicit-interface-index]".into()),
    };
    if !matches!(mode, "shared" | "direct")
        || !(1..=7201).contains(&count)
        || !(250..=5000).contains(&interval_ms)
        || u64::from(count - 1) * interval_ms > 3_600_000
        || network == Some(0)
    {
        return Err("bounded QA: 1–7201 samples, 250–5000 ms, no more than one hour, nonzero interface index".into());
    }
    let source = option_env!("NEXORA_SOURCE_COMMIT")
        .filter(|s| {
            s.len() == 40
                && s.bytes()
                    .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
        })
        .unwrap_or("unbound");
    let mut out = io::BufWriter::new(io::stdout().lock());
    if !cfg!(windows) {
        writeln!(
            out,
            "# outcome=NOT_RUN reason=requires_windows source={source}"
        )?;
        return Ok(());
    }

    writeln!(out, "# schema=nexora.runtime-snapshot-series.v12 source={source} mode={mode} interface_index={}", value(network))?;
    writeln!(out, "# outcome=started private_bytes_ws_handles_cpu_are_sampler_only; completed trailer required")?;
    writeln!(out, "sample\telapsed_ms\traw_counter_qpc_100ns\tmonotonic_uptime_ms\tsample_cost_ns\tprocess_cpu_100ns\tphysical_total_bytes\tphysical_available_bytes\tsystem_commit_bytes\tsystem_commit_limit_bytes\tsystem_process_count\tsystem_thread_count\town_handles\town_working_set_bytes\town_peak_working_set_bytes\town_private_bytes\town_read_transfer_bytes\town_write_transfer_bytes\tinterface_rx_bytes_per_second\tinterface_tx_bytes_per_second")?;
    let started = Instant::now();
    let mut next = started;
    let mut before_network = None;
    for sample_id in 1..=count {
        if let Some(wait) = next.checked_duration_since(Instant::now()) {
            std::thread::sleep(wait);
        }
        let call = Instant::now();
        let data = if mode == "shared" {
            runtime_snapshot_shared()
        } else {
            runtime_snapshot()
        };
        let duration = call.elapsed().as_nanos();
        let net = network.and_then(interface_network_sample);
        let rates = before_network
            .zip(net)
            .and_then(|(old, current)| interface_network_rates(old, current));
        before_network = net;
        let s = data.sample;
        let c = data.counters;
        writeln!(out, "{sample_id}\t{}\t{}\t{}\t{duration}\t{}\t{}\t{}\t{}\t{}\t{}\t{}\t{}\t{}\t{}\t{}\t{}\t{}\t{}\t{}",
            started.elapsed().as_millis(),
            value((s.monotonic_100ns != 0).then_some(s.monotonic_100ns)),
            value(c.uptime_millis), value(s.process.cpu_100ns),
            value(s.memory.map(|m| m.physical_total_bytes)), value(s.memory.map(|m| m.physical_available_bytes)),
            value(c.system_commit_bytes), value(c.system_commit_limit_bytes), value(c.system_process_count), value(c.system_thread_count),
            value(c.own_handle_count), value(s.process.working_set_bytes), value(c.own_peak_working_set_bytes), value(s.process.private_bytes),
            value(s.process.read_transfer_bytes), value(s.process.write_transfer_bytes),
            value(rates.map(|r| r.received_bytes_per_second)), value(rates.map(|r| r.sent_bytes_per_second)))?;
        out.flush()?;
        // Never catch up in a tight loop after a delayed acquisition or system suspension.
        next = Instant::now() + Duration::from_millis(interval_ms);
    }
    writeln!(
        out,
        "# outcome=series_finished samples={count} elapsed_ms={}",
        started.elapsed().as_millis()
    )?;
    out.flush()?;
    Ok(())
}

fn value<T: ToString>(counter: Option<T>) -> String {
    counter.map_or_else(String::new, |v| v.to_string())
}
