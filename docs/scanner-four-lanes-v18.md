# V18: four read-only planner lanes

The hosted NTFS benchmark generates one uniquely named fixture and uses the same fixed
size, file ages, Unicode parent and expected name map in all lanes. It exercises the
actual normalized preview plan, not a cursor-only count:

- A: managed planner in a fresh WPF apphost worker;
- B: Rust planner through the packaged FFI in the same kind of fresh WPF apphost;
- C: the same Rust cursor directly in a fresh standalone worker;
- D: that same Rust cursor in a resident Native Host fixture entered by private
  inherited stdio, with a fixed startup path and a bounded ordered request sequence.
  This is a measurement of a private process boundary, not a new product named-pipe
  capability or an automatically enabled desktop feature.

Every lane emits a fixed 24-byte header plus 28 little-endian bytes per fixture slot.
Names are checked against the exact generated name for that slot before encoding;
reserved excluded slots are zero. The controller checks identities, ages, sizes, bounds
and ordering, compares **all** canonical metadata bytes across the four lanes, and
records the SHA-256. It rejects missing, extra and malformed frames. The test persists
only quantitative receipts and digests, not the transferred paths or identities.

One warm-up per lane is discarded. Eight measured rounds rotate first/last positions
equally. `scanNs` measures planner traversal and row normalization; transfer/setup
above that duration is real but not a pure IPC cost. `requestToCompleteFrameNs`
includes fresh process startup in A/B/C, whereas D is already warm, and ends when
the full frame is read. Parent validation/hashing is separate. All test I/O is owned
and read-only after fixture creation; no plan authorizes deletion. Warm filesystem,
not forced cache eviction. Null allocator claims remain null; V17's separately
sampled physical WS/Private Bytes are not replaced with these measurements.

The extended Windows CI checks the exact build provenance before running this
experiment. No Windows, physical, workload, or latency result is inferred from
Linux tests, cross-building, or merely packaging these scripts.

The controller samples each already-owned Windows process handle, not a second PID lookup.
[Memory counters](https://learn.microsoft.com/en-us/windows/win32/api/psapi/ns-psapi-process_memory_counters_ex)
provide lifetime peak Working Set, current private commit and lifetime peak private commit;
already resident Host peaks include earlier requests and are not per-round peaks. CPU intervals and
[process I/O transfers](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-io_counters)
are cumulative through reply for fresh lanes and request deltas for the Host. Transfers include
non-disk I/O; no allocator or device-level attribution is inferred. Failed queries remain null.
