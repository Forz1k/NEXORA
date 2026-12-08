Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NexoraGpuEvidence.Policy.ps1')
$rows = @(
    [pscustomobject]@{Name = 'pid_41_luid_0x0000_phys_0_eng_0_engtype_3D'; UtilizationPercentage = 18},
    [pscustomobject]@{Name = 'pid_41_luid_0x0000_phys_0_eng_1_engtype_Copy'; UtilizationPercentage = 3},
    [pscustomobject]@{Name = 'pid_410_luid_0x0000_phys_0_eng_0_engtype_3D'; UtilizationPercentage = 100},
    [pscustomobject]@{Name = 'pid_41_luid_0x0000_phys_0_eng_2_engtype_Copy'; UtilizationPercentage = -1},
    [pscustomobject]@{Name = 'pid_41_luid_0x0000_phys_0_eng_4_engtype_VideoDecode'; UtilizationPercentage = 103}
)
$result = Select-NexoraGpuCounterSample -CandidateProcessId 41 -Rows $rows
if ($result.status -ne 'sample-observed' -or $result.validEngines -ne 2 -or $result.busiestEnginePercent -ne 18) {
    throw 'GPU engine samples were not isolated by process or were summed incorrectly.'
}
$missing = Select-NexoraGpuCounterSample -CandidateProcessId 41 -Rows @($rows[2])
if ($missing.status -ne 'no-valid-counters' -or $null -ne $missing.busiestEnginePercent) {
    throw 'Unavailable GPU was confused with observed zero.'
}
$zero = Select-NexoraGpuCounterSample -CandidateProcessId 41 -Rows @(
    [pscustomobject]@{Name = $rows[0].Name; UtilizationPercentage = 0}
)
if ($zero.status -ne 'sample-observed' -or $zero.busiestEnginePercent -ne 0) {
    throw 'An observed zero was indistinguishable from unavailable data.'
}
Write-Host 'GPU evidence fixtures passed: PID isolation, busiest engine, unavailable versus observed zero.'
