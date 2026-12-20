# Gaming Boost V15: isolated Windows priority recovery

The manual, foreground-aware C# priority action still applies only after explicit selection,
persisted intent, eligible process generation, same-account and session checks, exact supported
installation path, and Authenticode publisher validation. The app does not discover or authorize
new application categories in V15. The chooser omits unsupported paths and EXEs in game profiles;
if an EXE joins a profile during a lease, the Studio closes that lease's private pipe. Per-user
AppData installations remain unsupported. No changes were made to power plans, services, gameplay
processes, security software or drivers.

The installed app entry point `Nexora.exe --qa-priority-owned` starts separate copies of the same
executable as disposable fixtures. The fixture accepts no caller-specified PID, executable path,
process handle, desired priority or privileged login. The regular guard and fixture use the same
real Windows priority-class transition and conservative restore routine. Every read/write in the
test refers either to the fixture's own current-process handle or to the exact child just created
by the harness. No profile, process enumeration, real game, load generation, elevation or global OS
setting is needed.

Windows cases:

- Explicit stop: NORMAL → BELOW_NORMAL → NORMAL.
- Controller EOF after apply: NORMAL → BELOW_NORMAL → NORMAL.
- Elapsed lease with an open control pipe: restored using a scaled two-second deadline.
- Independent edit: the harness changes only its own child's priority to IDLE; the guard reports
  an external change and does not restore over it.
- EOF before apply: normal priority is unchanged.
- Oversized invalid control message: normal priority is unchanged.

Hosted Windows verification invokes the installed, self-contained application and requires the
exit status and each individual success marker in `process-priority-v15-owned.txt`. Each child
reports its inherited class and establishes the test's normal baseline on itself, not on the
controller. The controller checks that baseline independently on the handle returned when it starts
the child. A constrained child that cannot establish or read back this baseline fails with an
explicit setup diagnostic. Cross-compilation and portable parser/ledger tests are not Windows
runtime results.

The fixture proves the shared Win32 transition, read-back and conservative class restoration, not
foreign process admission, real signed-app session and foreground timing, full 30-minute elapsed
recovery, both production processes being killed, or an OS restart. No performance/FPS claim. Windows
read then set does not offer an atomic compare-and-swap; independent edits are preserved when
observed, not guaranteed detectable between samples. Full physical acceptance is separate.

API references:
[GetPriorityClass](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getpriorityclass),
[SetPriorityClass](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setpriorityclass),
[process access rights](https://learn.microsoft.com/en-us/windows/win32/procthread/process-security-and-access-rights).
