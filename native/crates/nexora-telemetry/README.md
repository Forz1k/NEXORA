# NEXORA native read-only telemetry

One bounded Windows snapshot per caller invocation. No dependency or administrator
requirement, no directories, persistence, runtime registration, privilege requests
or I/O beyond the documented synchronous kernel calls. A C# caller owns cadence,
retention and opt-in UX. Stop and clear baselines on tab hide, minimize, disabling
native mode, Gaming Boost, safe mode or unavailable/ABI-mismatched DLL. The calling
process is the *only* process measured, so do not substitute a helper's own metrics
and label them as NEXORA Studio. Prefer the one in-process DLL call for this slice;
no IPC/listener is installed.

- [GetSystemTimes](https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes)
  and [GetProcessTimes](https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-getprocesstimes):
  kernel includes idle; multi-group machine aggregate is currently unavailable.
- [GlobalMemoryStatusEx](https://learn.microsoft.com/windows/win32/api/sysinfoapi/nf-sysinfoapi-globalmemorystatusex)
  returns system physical RAM; [GetProcessMemoryInfo](https://learn.microsoft.com/windows/win32/api/psapi/nf-psapi-getprocessmemoryinfo)
  returns separate self working set and private committed bytes.
- [GetProcessIoCounters](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-getprocessiocounters):
  transfers may be cached, network or device I/O; never label as disk throughput.
- [QueryPerformanceCounter](https://learn.microsoft.com/windows/win32/sysinfo/acquiring-high-resolution-time-stamps):
  no wall-clock arithmetic; invalid time, reset, short or stale pair suppresses rates,
  while a valid zero observed delta is kept. CPU uses floor basis points, I/O whole bytes/s.

`cargo test -p nexora-telemetry`: arithmetic and fail-closed checks on Linux and
Windows; the latter also samples real Windows counters (conditional test). Windows
x64 cross-build or type-check does not replace a Windows runtime observation.
No performance or FPS gain is inferred from this implementation.
