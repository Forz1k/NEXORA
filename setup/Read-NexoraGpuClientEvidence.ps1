[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$CandidateProcessId,
    [Parameter(Mandatory)][string]$ExpectedNexoraExe,
    [ValidateRange(2,25)][int]$Samples = 12
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'NexoraGpuEvidence.Policy.ps1')

if (!$IsWindows) { throw 'GPU measurement requires the authorized Windows client.' }
$os = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
if ($os.InstallationType -cne 'Client' -or [string]$os.CurrentBuildNumber -cne '19045') {
    throw 'GPU measurement requires Windows 10 19045 client.'
}
$expected = [IO.Path]::GetFullPath($ExpectedNexoraExe)
$relative = [IO.Path]::GetRelativePath([IO.Path]::GetFullPath([IO.Path]::GetTempPath()), $expected)
if ($relative -cnotmatch '^NEXORA-RcCandidate-[a-zA-Z0-9-]+[\\/]installed[\\/]Nexora\.exe$') {
    throw 'Only the disposable NEXORA candidate process is supported.'
}
$file = Get-Item -LiteralPath $expected
if ($file -isnot [IO.FileInfo] -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Candidate executable is not a normal file.'
}
for ($part = $file.Directory; $null -ne $part; $part = $part.Parent) {
    if ($part.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked candidate paths are not supported.' }
}
$original = Get-Process -Id $CandidateProcessId
try {
    if ($original.ProcessName -ne 'Nexora' -or ![string]::Equals($original.Path, $expected, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Candidate process does not match the authorized package location.'
    }
    $start = $original.StartTime
} finally { $original.Dispose() }

function Assert-TargetIdentity {
    $observed = Get-Process -Id $CandidateProcessId -ErrorAction SilentlyContinue
    if ($null -eq $observed) { throw 'Candidate process stopped. Partial GPU run was not accepted.' }
    try {
        if ($observed.StartTime -ne $start -or ![string]::Equals($observed.Path, $expected, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'The target process identity changed during measurement.'
        }
    } finally { $observed.Dispose() }
}

$clock = [Diagnostics.Stopwatch]::StartNew()
$measurements = @()
for ($i = 0; $i -lt $Samples; $i++) {
    Assert-TargetIdentity

    try {
        # The WQL filter reduces enumeration. Exact PID validation also runs before aggregating.
        $rows = @(Get-CimInstance -Namespace root/cimv2 -ClassName Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine -Filter "Name LIKE 'pid_$($CandidateProcessId)_%'" -Property Name,UtilizationPercentage -OperationTimeoutSec 3)
        $sample = Select-NexoraGpuCounterSample -CandidateProcessId $CandidateProcessId -Rows $rows
        $rows = $null
    } catch {
        $sample = [pscustomobject]@{ status = 'provider-unavailable'; validEngines = 0; busiestEnginePercent = $null }
    }
    Assert-TargetIdentity
    $measurements += [pscustomobject][ordered]@{
        elapsedSeconds = [Math]::Round($clock.Elapsed.TotalSeconds, 2)
        status = $sample.status; validEngines = $sample.validEngines; busiestEnginePercent = $sample.busiestEnginePercent
    }
    if ($i + 1 -lt $Samples) { Start-Sleep -Seconds 1 }
}
[pscustomobject][ordered]@{
    result = 'client-process-gpu-counter-observations'
    samples = $measurements
    desktopCompositorMeasured = $false
    displayFpsMeasured = $false
    installerIdentityVerifiedByThisTool = $false
}
