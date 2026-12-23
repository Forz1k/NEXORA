# Native pilot QA: diagnostic validation

The portable V4 package preserves all V3 video and product fixture tests and adds option **5** (or `Run-Video-QA.ps1 -Scenario native-pilot`). Use a standard Windows x64 account; no SDK, network, cleanup or elevation. Results are saved in a new sibling JSON file with package manifest, fixture and binary digests; SHA-256 detects mismatches, not publisher identity. A V3 package with no native-pilot files does not offer option 5.

The same synthetic TSV supplies filename, exact bytes and expected outcome to both the production C# `CareFormatsV9.Identifies` and Rust `nexora_cleanup::validate_format`, for MSBuild/HotSpot diagnostics. Both validate every fixture individually before collecting timing and verify the accepted count in each timed batch. They load bytes/streams before timing. A failed gate exits nonzero and is not a speed result. Buffers/streams are reused; the validators’ external API overhead is included only within each process, **not** DLL interop or fallback overhead.

The runner uses fresh child processes and alternates A→B / B→A across four pairs. Children discard warm-up batches (up to 300 ms target, bounded by 8,192 corpus repetitions), then report all durations. Compare per-case batch averages using p50/p95 of those batch averages, not individual request latencies. Run on the same machine at idle, and repeat before making decisions. This does not measure Windows disk scan/cleanup, application start, working set, GPU, network, or game FPS. No rewrite is implied by these numbers. The selected Rust implementation may have been algorithmically optimized differently from C#.

Build both release versions using the same full source SHA (`-p:SourceRevisionId=...` and `NEXORA_SOURCE_COMMIT` env var respectively):

- `dotnet build setup/native-pilot-bench -c Release -p:SourceRevisionId=<exact-sha>`
- `cargo build --manifest-path native/Cargo.toml --release --locked -p nexora-bench`

Feed the managed build directory, Windows `nexora-bench.exe`, and the repository's `native/crates/nexora-cleanup/fixtures/diagnostic-parity.tsv` to the optional V4 flags on `setup/package-interactive-qa-v3.py`. The packager rejects a different Core assembly, unbound source stamp or non-Windows/non-x64 Rust binary. For local developer measurement, call `Run-Native-Pilot.ps1` with these same inputs (on Linux omit `.exe` and use the Linux release executable); archive the produced report with exact compiler versions. PowerShell and developer binaries are not needed to reproduce a normal Windows V4 package except for the inbox Windows PowerShell already used to start V3.
