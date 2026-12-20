# V11 engineering benchmarks (offline QA tooling)

Open this directory in a local checkout. Python 3.11+ is needed for these developer tools, not for the portable user Runner. Build all compared implementations in Release from the exact same source; use that full SHA for both the managed build metadata and the Rust environment variable. Use vendor SDKs checked against the project's pinned inputs. Do not mix Linux, hosted Windows and owner-PC reports.

```text
python corpus.py <new-corpus-directory>
python compare.py --dotnet <host> --managed <bench.dll> --rust <bench.exe> --corpus <new-corpus-directory> --output <new-report.json> --commit <full-source-sha> --environment windows-hosted
python -m unittest -v
```

The V10-compatible pure validators are unchanged. The V11 generator emits 384 known-outcome synthetics (192 accepted, 192 rejected), a mixed corpus plus six separately measured format × byte-size groups. Cases cover MSBuild/HotSpot, CRLF, BOM, Unicode and malformed UTF-8 in the permissive report body, wrong names/PIDs, broken prefixes/footers, and the 4095–4097-byte boundary. Inputs contain no real log data. Each child checks every case against its own expected outcome, so merely matching aggregate acceptance counts cannot pass divergent outcomes. The generator is deterministic and independently verified on input; binary and fixture hashes are written to the report. They are integrity evidence, not a signature or source-build attestation.

One sample is one batch average from one **fresh** Release process and its own warmup. Defaults: 20 process launches per variant in each group, 128 repeats of that group's corpus per process, balanced alternating order. Pairing is by trial; the child records its timed batch and the harness separately records launch+warmup+run wall time. Neither is a standalone cold-start latency. Ordinary median; nearest-rank p95 only at n≥20, p99 only at n≥100, both represent batch means and are descriptive of this sample. Set `--trials 100` for p99, and plan for a longer run. Do not present these figures as individual request latency or application-wide speed. Use a settled machine, record competing load and repeat across days for a migration decision. `--rust-thin`, `--optimized-managed`, `--native-aot` accept separately compiled exact-source equivalent implementations; absent variants are **NOT_RUN**, not zero. When adding an AOT entry, first demonstrate it preserves the leg schema and source stamp. AOT restrictions and setup results are not inferred from absence.

## Dataset generator

```text
python dataset.py --private-scratch-parent <existing-private-directory> --files 10000 --layout nested
python dataset.py --private-scratch-parent <existing-private-directory> --files 100000 --layout flat
```

The program creates a fresh randomly named subdirectory and an expected-results manifest *outside* its data subtree. It never writes to the app data or existing files, so do not point it at them. It reserves free-space headroom, bounds the count and payload, and requires `--allow-million` for 1,000,000 files. Disk reserve is a conservative planning estimate, not a filesystem quota. Use a separate private scratch drive where possible. Measure and log actual allocation separately if needed. No cleanup or OS cache flush is automatic. Do not label the first scan after creation as cold: write preparation can warm the filesystem. Label it first observed pass and use a later untouched isolated dataset and explicit environment notes for cold-cache study, never drop caches on the owner's operating system.

The generator manifest says `DATASET_READY_NOT_A_BENCHMARK`. Confirm measured count and bytes against it; never count generator output or a simpler managed directory listing as Native Scanner 2.0 parity. A read-only filesystem comparison also needs equivalent depth, link/reparse/hardlink policy, errors, streaming, and cancellation behavior. If no comparable managed backend or Windows fixed local NTFS is available, mark it **NOT_RUN** and report independent per-backend observations only. Runtime, FFI and IPC measurements are separate workloads, not covered by the validator harness.
