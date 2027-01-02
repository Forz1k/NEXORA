# Smart Boost V1 E4 — Adaptive Power read-only qualification

Stacked on E3 5ee82690e708c813f9f6a09c62cd28499c318f56. Development candidate, not a release.

Gaming → selected profile → Adaptive Power · диагностика и сравнение. Explicit snapshots read the active scheme's full GUID, AC/DC source, class-0 processor minimum/maximum performance settings and energy preference (EPP) from standard Windows APIs. Missing and out-of-range values remain unknown; contradictory bounds are discarded. Two equal observations, scheme/source checks before and after each read, and a two-second monotonic limit reduce inconsistent readings. This is not an atomic transaction: changes that occur and revert between reads may remain undetected. EPP settings are not proof of hardware CPPC support; settings do not prove clocks or measured power, and other processor classes, overlays, OEM policies and firmware are not captured.

A user may explicitly store an original snapshot for the selected profile, manually switch/return a scheme outside NEXORA, then compare. The snapshot is volatile, discarded on profile selection change or close; no authorization or system data persisted. Comparison reports changed, partial, or match of the six observed CPU fields, scheme GUID and known source only. Unknown never proves restoration. The advice is source-sensitive and conservative: battery, below-100 maximum, high minimum, or no specific warning. No claim of FPS benefit.

The existing power widget shares the same native source. Resource sampler now matches full GUID instead of prefix. No new polling, no PowerSetActiveScheme, PowerWrite* calls, powercfg subprocess, registry writes, admin elevation or automatic rollback. Global scheme changes lack a stamped CAS; even a read-before-restore can overwrite another actor's intent (see EXTERNAL_PRIORITY_V9.md). Before any actual mutation design, require separate explicit consent and independent ownership/rollback qualification. This phase is intentionally diagnostic; it does not implement automatic power switching.

Foundation tests cover field ranges, identity, drift, source and missing values, comparison and advice. Native smoke logs ADAPTIVE_POWER_NATIVE=VerifiedReadOnly fields=N/6 source=known/unknown or NOT_AVAILABLE/NOT_RUN; the marker establishes read-only observation, not complete field availability, restoration or physical efficacy. Owner-PC and real game A/B tests are separate.

Microsoft sources:
- https://learn.microsoft.com/en-us/windows/win32/api/powersetting/nf-powersetting-powergetactivescheme
- https://learn.microsoft.com/en-us/windows/win32/api/powrprof/nf-powrprof-powerreadacvalueindex
- https://learn.microsoft.com/en-us/windows/win32/api/powrprof/nf-powrprof-powerreaddcvalueindex
- https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/options-for-perf-state-engine-minperformance
- https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/options-for-perf-state-engine-maxperformance
- https://learn.microsoft.com/en-us/windows-hardware/customize/power-settings/options-for-perf-state-engine-perfenergypreference
