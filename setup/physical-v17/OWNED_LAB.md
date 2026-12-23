# Recorded V16 owned cleanup lab, V17 dispatcher
The accepted V16 ZIP and contained V15/Runner are **inputs**, never rewritten. Verify the SHA-256 of your V17 tools against the separate delivery receipt. First run the accepted V16 integrity checks described in its README. This extra launcher does not imply consent to delete even synthetic files. It does not replace the original V16 dispatcher.

With ordinary x64 Windows PowerShell, no elevation, external installs or changes to execution policy:

    .\setup\physical-v17\Invoke-NexoraV16OwnedLab.ps1 -V16Bundle 'C:\path\NEXORA_Physical_QA_V16_Complete_Bundle.zip'

Default = digest check only, no test execution. Only after explicit consent for the **seven V16 owned synthetic file tests** repeat with `-ConfirmOwnedLab`. There is no root/path/argument/filter override for the test process. The entry stages only the exact reviewed lab executable from the pinned ZIP and uses a distinct empty working/TEMP directory for each of the two serial children. A fixed local NTFS TEMP with >=64 MiB free is required. Never run this as administrator. If Windows policy blocks either the script or the child, stop; do not lower or bypass that policy.

The printed fresh `NEXORA-V17-owned-proof-{GUID}` directory has `started.json`, per-group raw stdout/stderr/status, and `completed.json` only after all seven *named* tests pass and both fixture directories are empty. Incomplete/failed is not PASS. Preserve the fresh directory even on failure. Package the three JSON evidence files plus started.json only; generic paths in operator output do not need to be shared. This is lab evidence against the exact V16 build, not a pass for all V16, V17, personal-data cleanup, or safety under arbitrary workloads. No physical scenario is implied by tests of the transcript parser.

Portable fixture tests: `setup/physical-v17/tests/Test-OwnedLabEvidence.ps1`. Optionally pass the original V16 ZIP via `-V16Bundle` to check the default verify-only entry without starting an executable.
