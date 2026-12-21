[CmdletBinding()]
param([Parameter(Mandatory)][string]$InputPath,[Parameter(Mandatory)][int]$ExpectedStudioPid)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$item=Get-Item -LiteralPath $InputPath
if ($item.PSIsContainer -or $item.Length -gt 131072) { throw 'Invalid V16 Runtime transcript.' }
$j=Get-Content -Raw -LiteralPath $item.FullName | ConvertFrom-Json
if ($j.schema -cne 'nexora.active-runtime.v16' -or $j.status -cne 'PASS' -or
    $j.physicalAcceptance -isnot [bool] -or $j.physicalAcceptance -or
    $j.hostExitVerified -isnot [bool] -or !$j.hostExitVerified -or $j.missing -ne 0 -or
    $j.studioPid -ne $ExpectedStudioPid -or $ExpectedStudioPid -le 0 -or
    $j.hostPid -le 0 -or $j.hostPid -eq $j.studioPid -or $j.hostCreated -cnotmatch '^[1-9][0-9]{1,18}$' -or
    ($j.phases.name -join '|') -cne 'idle|normal|gaming|restored' -or
    $j.resources.Count -lt 30 -or $j.resources.Count -gt 200) { throw 'Invalid active Runtime identity or coverage.' }
$last=-1L
$lastCpu=-1L
$lastStudioCpu=-1L
$previousReads=0
$lastSystemMs=-1L
$i=-1
$previous=''
foreach ($resource in $j.resources) {
    if ($resource.phase -cne $previous) {
        $i++
        if ($i -ge 4 -or $resource.phase -cne $j.phases[$i].name) { throw 'Wrong phase order.' }
        $previous=$resource.phase
    }
    if ($resource.elapsedMs -le $last -or ($last -ge 0 -and $resource.elapsedMs-$last -gt 5500) -or
        $resource.hostCpu100ns -lt $lastCpu -or $resource.studioCpu100ns -lt $lastStudioCpu -or
        $resource.hostWorkingSet -le 0 -or $resource.hostPrivateBytes -le 0 -or
        $resource.hostHandles -le 0 -or $resource.hostThreads -le 0 -or
        $resource.studioWorkingSet -le 0 -or $resource.studioPrivateBytes -le 0) { throw 'Incomplete or invalid OS observations.' }
    if ($resource.phase -ceq 'idle') {
        if ($null -ne $resource.systemSampleMs -or $null -ne $resource.systemCpuPercent -or $resource.providerReads -ne 0) { throw 'Idle phase contains subscriber work.' }
    } else {
        if ($null -eq $resource.systemSampleMs -or $resource.systemSampleMs -lt $lastSystemMs -or
            $resource.providerReads -lt $previousReads -or $resource.providerReads -le 0 -or
            ($null -ne $resource.systemCpuPercent -and ($resource.systemCpuPercent -lt 0 -or $resource.systemCpuPercent -gt 100))) { throw 'Invalid source evidence.' }
        $lastSystemMs=$resource.systemSampleMs
    }
    $previousReads=$resource.providerReads
    $last=$resource.elapsedMs; $lastCpu=$resource.hostCpu100ns; $lastStudioCpu=$resource.studioCpu100ns
}
foreach ($phase in $j.phases) {
    $samples=@($j.resources | Where-Object phase -CEQ $phase.name)
    if ($samples.Count -eq 0) { throw 'No raw samples.' }
    $span=$samples[-1].elapsedMs-$samples[0].elapsedMs
    if ($phase.name -ceq 'idle') {
        if ($phase.reads -ne 0 -or $phase.consumerPolls -ne 0 -or $samples.Count -ne 6 -or $phase.elapsedMs -lt 2000 -or $span -lt 1500) { throw 'Unexpected idle work.' }
    } elseif ($phase.elapsedMs -lt 8000 -or $span -lt 7000 -or $phase.elapsedMs -lt $span -or
        $samples[-1].systemSampleMs -le $samples[0].systemSampleMs -or $phase.reads -lt 2 -or $phase.consumerPolls -lt 8 -or
        $samples.Count -ne $phase.consumerPolls -or $phase.cpuRates -lt 1) { throw 'Missing subscriber work.' }
}
if ($j.phases[2].reads -ge $j.phases[1].reads -or $j.phases[2].reads -ge $j.phases[3].reads) { throw 'Cadence switch not observed.' }
[ordered]@{status='PASS'; schema='nexora.active-runtime-verdict.v16'; exactStudioPid=$ExpectedStudioPid;
    phases=$j.phases; osSamples=$j.resources.Count; physicalAcceptance=$false; leakVerdict='NOT_EVALUATED'}
