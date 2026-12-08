[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$CandidateProcessId,
    [Parameter(Mandatory)][string]$ExpectedNexoraExe,
    [ValidateRange(30,120)][int]$DurationSeconds = 60
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'NexoraProcessBaseline.Policy.ps1')

if (!$IsWindows) { throw 'Process baseline requires the authorized Windows client.' }
$os = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
if ($os.InstallationType -cne 'Client' -or [string]$os.CurrentBuildNumber -cne '19045' -or
    [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne [Runtime.InteropServices.Architecture]::X64) {
    throw 'Process baseline requires Windows 10 19045 x64 client.'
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
$clock = [Diagnostics.Stopwatch]::StartNew()
function Read-NexoraSnapshot {
    param([Nullable[DateTime]]$ExpectedStart)
    $process = Get-Process -Id $CandidateProcessId
    try {
        $observedStart = $process.StartTime
        if ($process.HasExited -or $process.ProcessName -ne 'Nexora' -or
            ![string]::Equals($process.Path, $expected, [StringComparison]::OrdinalIgnoreCase) -or
            ($null -ne $ExpectedStart -and $observedStart -ne $ExpectedStart)) {
            throw 'The target process identity changed during measurement.'
        }
        $snapshot = [pscustomobject]@{
            Start = $observedStart
            Cpu = $process.TotalProcessorTime.Ticks
            At = $clock.Elapsed.TotalSeconds
            PrivateBytes = $process.PrivateMemorySize64
            WorkingSetBytes = $process.WorkingSet64
        }
        if ($process.HasExited) { throw 'Candidate exited during measurement.' }
        $snapshot
    } finally { $process.Dispose() }
}
$first = Read-NexoraSnapshot
$memory = [Collections.Generic.List[object]]::new()
$memory.Add($first)
$last = $first
while (($last.At - $first.At) -lt $DurationSeconds) {
    Start-Sleep -Seconds 2
    $last = Read-NexoraSnapshot -ExpectedStart $first.Start
    $memory.Add($last)
    if ($memory.Count -gt 64) { throw 'Too many observations for one measurement.' }
}
Measure-NexoraProcessBaseline -WallSeconds ($last.At - $first.At) -CpuTicks ($last.Cpu - $first.Cpu) -LogicalProcessors ([Environment]::ProcessorCount) -Memory $memory.ToArray()
