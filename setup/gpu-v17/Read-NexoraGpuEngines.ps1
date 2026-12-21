# Windows PowerShell x64, ordinary rights. Stdout only; no files/settings/driver changes.
[CmdletBinding()]
param([switch]$ConfirmGpuCounters,[ValidateRange(1,10)][int]$Samples=3)
$ErrorActionPreference='Stop'
if (!$ConfirmGpuCounters) {throw 'GPU sampling requires explicit consent.'}
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT -or ![Environment]::Is64BitProcess) {throw 'Requires Windows PowerShell x64.'}
. (Join-Path $PSScriptRoot 'GpuEngineRows.ps1')
$adapters=@()
try {
    $adapters=@(Get-CimInstance -ClassName Win32_VideoController -Property Name,DriverVersion -OperationTimeoutSec 5 -ErrorAction Stop |
        Select-Object -First 16 | ForEach-Object {
            [pscustomobject]@{name=([string]$_.Name -replace '[\p{C}]','').Substring(0,[Math]::Min(128,(([string]$_.Name -replace '[\p{C}]','').Length)));
                driverVersion=if ([string]$_.DriverVersion -match '^[0-9.]{1,40}$') {[string]$_.DriverVersion} else {$null}}
        })
} catch { $adapters=@() }
$lastProviderTime=@{}
$results=@(for($i=0;$i -lt $Samples;$i++) {
    if ($i -gt 0) {Start-Sleep -Seconds 1}
    $start=[DateTimeOffset]::UtcNow
    try {
        $rows=@(Get-CimInstance -ClassName Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine -Property Name,Timestamp_Sys100NS,UtilizationPercentage -OperationTimeoutSec 5 -ErrorAction Stop |
            Select-Object -First 4097)
        $sample=ConvertTo-NexoraEngineSample -Rows $rows -LastProviderTime $lastProviderTime
    } catch { $sample=[pscustomobject]@{status='SOURCE_UNAVAILABLE';rejected=$null;engines=@()} }
    [pscustomobject]@{startedUtc=$start.ToString('o');endedUtc=[DateTimeOffset]::UtcNow.ToString('o');reading=$sample}
})
[pscustomobject]@{schema='nexora.physical.wddm-engines.v17';adaptersFromWmi=$adapters;
    scope='Observed per-engine sum of formatted process instances, grouped by adapter LUID, physical node and engine index. Not device-global utilization; rows/engine not continuously present are unavailable. Do not equate NVML and DXGI ordinals or WMI display order.';
    physicalAcceptance=$false;samples=$results} | ConvertTo-Json -Depth 7
