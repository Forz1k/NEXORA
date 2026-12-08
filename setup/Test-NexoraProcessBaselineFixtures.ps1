$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'NexoraProcessBaseline.Policy.ps1')
$memory = @(1..16 | ForEach-Object {
    [pscustomobject]@{ PrivateBytes = [long](80MB + $_ * 1MB); WorkingSetBytes = [long](100MB + $_ * 1MB) }
})
$measured = Measure-NexoraProcessBaseline -WallSeconds 30 -CpuTicks 24000000 -LogicalProcessors 8 -Memory $memory
if ([Math]::Abs($measured.sampledProcessCpuPercentAcrossVisibleLogicalProcessors - 1) -gt 0.00001 -or
    $measured.peakSampledPrivateMiB -ne 96 -or $measured.peakSampledWorkingSetMiB -ne 116 -or
    $measured.coreOnlyMeasured -or $measured.idleConditionVerifiedByThisTool) { throw 'Unexpected baseline result.' }
$zero = Measure-NexoraProcessBaseline -WallSeconds 30 -CpuTicks 0 -LogicalProcessors 8 -Memory $memory
if ($null -ne $zero.sampledProcessCpuPercentAcrossVisibleLogicalProcessors -or
    $zero.cpuStatus -cne 'no-observable-process-time-progress') { throw 'A stagnant counter must not be reported as zero.' }
function Assert-Rejected([scriptblock]$Action, [string]$ExpectedMessage) {
    try { & $Action | Out-Null } catch { if ($_.Exception.Message -like ($ExpectedMessage + '*')) { return }; throw }
    throw 'Fixture should have been rejected.'
}
Assert-Rejected { Measure-NexoraProcessBaseline -WallSeconds 29 -CpuTicks 10 -LogicalProcessors 8 -Memory $memory } 'Invalid measurement'
Assert-Rejected { Measure-NexoraProcessBaseline -WallSeconds 30 -CpuTicks -1 -LogicalProcessors 8 -Memory $memory } 'Invalid measurement'
Assert-Rejected { Measure-NexoraProcessBaseline -WallSeconds 30 -CpuTicks 9999999999 -LogicalProcessors 1 -Memory $memory } 'CPU counters disagree'
$memory[4].PrivateBytes = [long]0
Assert-Rejected { Measure-NexoraProcessBaseline -WallSeconds 30 -CpuTicks 10 -LogicalProcessors 8 -Memory $memory } 'Memory counters are unavailable'
$parseErrors = $null
[void][System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'Read-NexoraProcessBaseline.ps1'), [ref]$null, [ref]$parseErrors)
if ($parseErrors) { throw ($parseErrors -join '; ') }
Write-Output 'Process baseline fixtures passed.'
