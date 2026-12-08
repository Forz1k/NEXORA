# Private installer evidence

Run the verifier against an extracted private build directory while providing the expected tested source SHA and version independently of the files. It checks the known installer leaf and metadata/checksum agreement before examining Windows Authenticode. It never runs the candidate installer. CI also runs small hash-only fixtures for altered files, a wrong expected commit, duplicate keys and additional checksum entries.

The observed Authenticode status is reported separately from SHA-256. A match with unsigned private metadata is not readiness for distribution. A trustworthy signed release also needs an approved publisher, full target Windows acceptance and the owner's explicit approval. Hardware performance and physical tests are separate from this report.

## Before extraction

`setup/Test-NexoraPrivateZip.ps1` accepts independently pinned outer ZIP SHA-256, installer SHA-256 and version. It reads the same locally opened archive it hashed, requires the three expected flat entries, and computes the installer digest in memory in bounded chunks. It does not extract files, run the installer, authenticate build metadata, verify Authenticode or scan with Defender. Continue with the extracted-package verifier and a separately confirmed Defender scan only in the authorized session; this pre-check does not replace either. Windows CI runs synthetic fixtures and a local ZIP of its own newly generated private build.

## Client preview evidence

After the separately authorized extended Windows 10 second-monitor run, use `setup/Read-NexoraEffectsClientEvidence.ps1 -LogPath <effects-performance.json>` on a local copy. It rejects hosted Windows Server results, short runs, wrong phase order, inconsistent update rates and false CPU zeros. Its output concerns the app process only and does not attest package identity, GPU, display FPS, desktop behavior or games. Attach the separately verified installer SHA and Defender outcome to the operator record. CI uses synthetic small logs; it does not run the physical test.

## Separate GPU evidence

In an agreed Windows 10 session, use `setup/Read-NexoraGpuClientEvidence.ps1 -CandidateProcessId <own PID> -ExpectedNexoraExe <exact temporary installed Nexora.exe>`. Run only for the already scanned disposable `NEXORA-RcCandidate-*\installed\Nexora.exe` process. The script starts no app and fails closed on a changed process identity. It looks for the Windows GPU engine provider, restricts rows to that exact PID and reports the busiest eligible engine without summing parallel engines or storing unrelated process information. Missing counters are not 0%. These observations are not whole-adapter utilization, DWM, display FPS, or gaming performance. Fixture tests have no live device access.

## Whole-app process baseline without a new launch

After the operator agrees to an idle interval on Windows 10 19045 x64, run `setup/Read-NexoraProcessBaseline.ps1 -CandidateProcessId <own PID> -ExpectedNexoraExe <exact temporary installed Nexora.exe>` only for the already scanned disposable NEXORA process. Default duration is 60 seconds. It starts no applications, changes no focus or settings, and reads only the named process. Keep the approved scenario idle; the sampler cannot verify that condition. A changed process identity aborts the measurement. Readings are whole-app CPU and sampled peaks for private memory and resident working set, not a Core-only measurement. No progress from the CPU counter is unknown rather than 0%. CI uses synthetic values only.
