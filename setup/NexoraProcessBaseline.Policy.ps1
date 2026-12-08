Set-StrictMode -Version Latest
function Measure-NexoraProcessBaseline {
    param([double]$WallSeconds, [long]$CpuTicks, [int]$LogicalProcessors, [object[]]$Memory)
    if (![double]::IsFinite($WallSeconds) -or $WallSeconds -lt 30 -or $WallSeconds -gt 135 -or
        $LogicalProcessors -lt 1 -or $LogicalProcessors -gt 256 -or $CpuTicks -lt 0 -or
        $Memory.Count -lt 16 -or $Memory.Count -gt 64) { throw 'Invalid measurement duration or counters.' }
    $maxPrivate = [long]0
    $maxWorking = [long]0
    foreach ($entry in $Memory) {
        if ($entry.PrivateBytes -isnot [long] -or $entry.WorkingSetBytes -isnot [long] -or
            $entry.PrivateBytes -le 0 -or $entry.WorkingSetBytes -le 0) { throw 'Memory counters are unavailable.' }
        $maxPrivate = [Math]::Max($maxPrivate, $entry.PrivateBytes)
        $maxWorking = [Math]::Max($maxWorking, $entry.WorkingSetBytes)
    }
    $cpuPercent = $null
    if ($CpuTicks -gt 0) {
        $cpuPercent = ($CpuTicks / [TimeSpan]::TicksPerSecond / $WallSeconds) * 100 / $LogicalProcessors
        if ($cpuPercent -gt 102) { throw 'CPU counters disagree with measurement duration.' }
    }
    [pscustomobject][ordered]@{
        result = 'whole-app-process-baseline'
        wallSeconds = [Math]::Round($WallSeconds, 3)
        logicalProcessorsVisibleToSampler = $LogicalProcessors
        sampledProcessCpuPercentAcrossVisibleLogicalProcessors = $cpuPercent
        cpuStatus = if ($null -eq $cpuPercent) { 'no-observable-process-time-progress' } else { 'observed-process-time-progress' }
        peakSampledPrivateMiB = [Math]::Round($maxPrivate / 1MB, 2)
        peakSampledWorkingSetMiB = [Math]::Round($maxWorking / 1MB, 2)
        memorySamples = $Memory.Count
        coreOnlyMeasured = $false
        idleConditionVerifiedByThisTool = $false
    }
}
