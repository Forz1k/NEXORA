# Smart Boost V1 E3 — CPU Scheduler laboratory

Stacked on E2 a48e8bf0a0edd592b6aba445a9d12bc73d11238a. Development candidate, not a release.

Gaming → selected profile → CPU Scheduler · лаборатория. Three per-profile experiment preferences: Windows default (no assignment), one logical CPU per group/core, or highest efficiency class if the topology is actually heterogeneous. Old profiles default to Windows. Only a byte preference is saved; topology/IDs/masks and permission are never persisted. Invalid values fail library validation. No automatic application, no game opens, no external process access, no driver, no recurring sampling.

Explicit native snapshot uses GetSystemCpuSetInformation with NULL target. Variable-length records are bounded, parsed by size, checked for duplicate IDs/home processors and complete active processor-group counts. A parked, allocated, real-time or unknown-flag CPU Set is excluded. No P/E label is inferred on homogeneous hardware. Legacy GetProcessAffinityMask is shown only for NEXORA, only when one group and matching system mask are confirmed. It is not a game mask. CPU Sets are soft assignments; the plan is not a guarantee of placement or improvement.

Explicit owned-thread test recomputes topology, requires one group, all selected home processors within NEXORA's confirmed process mask, and an empty starting thread selection. A freshly created dedicated background thread uses its own pseudo-handle for SetThreadSelectedCpuSets, reads exact IDs, clears selection, reads empty selection and exits. No existing UI, pool thread, process default, game, anti-cheat, service or third-party process is changed. Timeouts/unknown are not successful proof; the single-flight guard persists until the test thread exits. The UI suppresses stale profile results and disables laboratory access while active Gaming Boost is in use.

Foundation fixtures cover variable record size, identity, malformed data, flags, SMT/core grouping, homogeneous and hybrid classes, affinity mask gating and preference persistence. The native hosted test separately prints CPU_SCHEDULER_NATIVE=Verified or a NOT_AVAILABLE/NOT_RUN marker; only eligible confirmed native round-trip counts as native proof. This does not qualify scheduling on the owner's Xeon or improvement in actual games. Physical comparison and independent rollback design are required before any external process actuator.

Microsoft primary sources:
- https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-system_cpu_set_information
- https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemcpusetinformation
- https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-getprocessaffinitymask
- https://learn.microsoft.com/en-us/windows/win32/procthread/cpu-sets
- https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setthreadselectedcpusets
- https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getthreadselectedcpusets
