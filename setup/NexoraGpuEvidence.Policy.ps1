Set-StrictMode -Version Latest

function Select-NexoraGpuCounterSample {
    [CmdletBinding()]
    param([Parameter(Mandatory)][int]$CandidateProcessId, [AllowEmptyCollection()][object[]]$Rows = @())
    $peak = $null
    $count = 0
    $prefix = 'pid_{0}_' -f $CandidateProcessId
    foreach ($row in $Rows) {
        if ($null -eq $row -or $row.Name -isnot [string] -or
            !$row.Name.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
            $row.Name -notmatch '_engtype_[a-z0-9][a-z0-9_]*$') { continue }
        $raw = $row.UtilizationPercentage
        if ($null -eq $raw -or $raw -is [string] -or $raw -is [bool]) { continue }
        try { $value = [double]$raw } catch { continue }
        if (![double]::IsFinite($value) -or $value -lt 0 -or $value -gt 100) { continue }
        $count++
        if ($null -eq $peak -or $value -gt $peak) { $peak = $value }
    }
    [pscustomobject][ordered]@{
        status = if ($count -gt 0) { 'sample-observed' } else { 'no-valid-counters' }
        validEngines = $count
        busiestEnginePercent = $peak
    }
}
