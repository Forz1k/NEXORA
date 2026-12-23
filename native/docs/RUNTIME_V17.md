# Active Runtime V17
The WPF CPU/RAM broker now treats selecting the identical provider as idempotent.
It does not cancel an in-flight authorized read, invalidate a fresh sample, or
bypass failure backoff. Selecting a different ticket or disabling the provider
still invalidates the generation and cancels outstanding work. No IPC changes.

The packaged apphost supports a short explicit isolated scenario
`--qa-native-v17-active-runtime`. The separately consented, one-hour active
scenario requires exactly `--qa-native-v17-active-runtime-hour --confirm-active-hour`.
Neither invokes the owner's running tray, renders the desktop, or alters user
settings. Never run either on the owner's PC solely because the binary exists.
The candidate must first pass the launcher's exact-source/package integrity gate.
Do not pass these new switches to the immutable V16 or V15 candidate.

One new verified headless Rust Host is launched with a secret-free, unique
fixture endpoint. Every actual CPU/RAM acquisition rechecks its PID and creation
time. The same real WPF telemetry paths feed two consumers. Phases: attached but
idle; normal; reduced gaming cadence; restored normal; detached with attempted
reads. The three active phases target 12 seconds each in short mode and 20
minutes each in long mode. Observed Host and Studio process CPU, Working Set,
Private Bytes, handles and threads are emitted continuously as JSONL. System
CPU observations, system total/available RAM in bytes, source counts and monotonic sample times are distinguished
from process CPU counters. GPU/VRAM are explicitly unmeasured in this scenario;
use the separate hardware capture for those, and separate tray/menu/desktop
and game tests. No input, reboot, elevated privileges or network load needed.

Redirect stdout into a new results file, keep stderr and the original Studio
PID/exit code, and apply `setup/native-pilot-bench/Read-NexoraRuntimeV17Active.ps1`
with `-InputPath`, `-ExpectedStudioPid`, and `-ExitCode`; pass `-Hour` only for
the consented full workload. Do not mix results across source trees, PIDs or
scopes. Only a complete, validated trace with a clean exit qualifies. The
hour is never inferred from the short CI test, and no length proves leak freedom.

### Windows PowerShell start-receipt regression

An immutable V15 physical baseline returned no externally usable exit code for its initial WPF phase, despite an identity-bearing start receipt. The failed run had no measured samples. A matching QA Host remained until the operator verified its path, creation time and digest and stopped that instance. Historic ZIPs and their failed verdict must not be rewritten.

The V17 successor invokes the WPF phase via the existing bounded owned-child helper, which holds the launched Process object, captures PID/creation, and drains stdout/stderr. A proven numeric zero exit is required separately from a validated start receipt. If a valid start receipt exists when the operation fails, the orchestrator rechecks the Host's path, image digest and creation time under a held process handle and requests graceful stop on the unique QA endpoint. It never falls back to terminating processes by name or by bare PID. Windows CI runs the positive contract under inbox Windows PowerShell and additionally rejects the start receipt of a real controlled Host after identity capture. The negative must retain FAILED, report zero samples, and prove that the original test Host exited. Neither contract substitutes for a physical rerun of the V17 candidate.
