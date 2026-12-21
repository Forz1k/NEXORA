# V17 isolated scanner benchmark

On a verified opt-in QA build only (x64 Windows 10 build 19045+, local direct NTFS),
use `Nexora.exe --qa-isolated-plan-v17 520 --confirm-synthetic-fixture`.
The other supported counts are 500, 1000, 10000 and 100000. Each invocation
creates one new synthetic tree under the OS temp directory, requires 3 GiB free,
uses the same tree for every comparison, and leaves it in place. It never cleans
user files or executes a cleanup plan. Do not start overlapping benchmarks.
Portable builds with a verified host can use the same flags through dotnet.

The two engines run in fresh separate processes (C# managed, and Rust through
NEXORA's production-shaped CLR/FFI path). The paired trials repeat AB/BA three
times each, after one unreported warmup pair. The two workers enforce exact
expected names and complete counts; they compare an ordinal, canonical digest
of every file identity, volume, timestamp and size. A changed fixture fails.

- `ElapsedNs` is the plan traversal, not process setup. `ParentElapsedMs` includes
  setup, DLL verification (Rust path) and worker exit. Neither is cold-cache latency.
- `ProcessPeakWorkingSet` is the OS lifetime peak for the isolated process.
  `SampledPeakPrivateBytes` is a lower bound observed by the parent, with a
  nominal 20 ms wait and actual sample count; a missing sample remains null.
  `WorkEndPrivateBytes` is a point reading, not a peak.
- `ClrAllocatedBytes` is cumulative CLR allocation for the measured call,
  not peak RAM. It does not include native allocations. Rust is not standalone
  in this comparison. Process transfer bytes are logical Windows process I/O
  counters, not physical storage-device throughput or temp-directory footprint.
- The worker writes no performance temp file during its measured call. The
  application and operating system may perform independent I/O.
- Complete evidence needs exit 0, exactly six matched pair lines and one
  `NEXORA_V17_ISOLATED_COMPLETE`. A partial stream is not a pass. Physical
  runs, Windows CI and V16 same-process numbers remain distinct.

True cold filesystem-cache results and native allocator profiling are NOT_RUN.
