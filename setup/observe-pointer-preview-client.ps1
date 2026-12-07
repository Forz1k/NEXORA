[CmdletBinding(DefaultParameterSetName='Observe')]
param(
    [Parameter(Mandatory, ParameterSetName='Observe')][switch]$IsolatedTestSession,
    [Parameter(Mandatory, ParameterSetName='Observe')][string]$ReportPath,
    [Parameter(Mandatory, ParameterSetName='SelfTest')][switch]$HostedReplay
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$preview = 4

function Test-EquivalentTrail([int]$Left, [int]$Right) {
    return ($Left -eq $Right -or ($Left -in 0,1 -and $Right -in 0,1))
}

function Measure-TrailObservation([int]$Baseline, [object[]]$Samples) {
    if ($Baseline -eq $preview -or $Baseline -lt 0 -or $Baseline -gt 32) { return 'baseline-unusable' }
    $activeAt = -1L
    $restoredAt = -1L
    $last = -1L
    foreach ($sample in $Samples) {
        if ($sample.Ms -le $last) { return 'invalid-samples' }
        $last = $sample.Ms
        if ($sample.Value -eq $preview) {
            if ($restoredAt -ge 0) { return 'preview-restarted' }
            if ($activeAt -lt 0) { $activeAt = $last }
            continue
        }
        if (!(Test-EquivalentTrail $sample.Value $Baseline)) { return 'external-change-observed' }
        if ($activeAt -ge 0 -and $restoredAt -lt 0) { $restoredAt = $last }
    }
    if ($activeAt -lt 0) { return 'preview-not-observed' }
    if ($restoredAt -lt 0) { return 'restore-not-observed' }
    $length = $restoredAt - $activeAt
    if ($length -lt 9300 -or $length -gt 11500) { return 'duration-outside-window' }
    if ($last - $restoredAt -lt 500) { return 'restore-not-yet-stable' }
    return 'observed-native-timer-return'
}

if ($HostedReplay) {
    if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
        throw 'Evidence replay is reserved for hosted Windows CI.'
    }
    function Sample([long]$Ms, [int]$Value) { return [pscustomobject]@{ Ms=$Ms; Value=$Value } }
    $first = Sample 500 4
    if ((Measure-TrailObservation 0 @((Sample 0 0),$first,(Sample 10000 4),(Sample 10400 1),(Sample 11000 0))) -ne 'observed-native-timer-return' -or
        (Measure-TrailObservation 4 @($first)) -ne 'baseline-unusable' -or
        (Measure-TrailObservation 0 @((Sample 0 0))) -ne 'preview-not-observed' -or
        (Measure-TrailObservation 0 @($first,(Sample 10000 6))) -ne 'external-change-observed' -or
        (Measure-TrailObservation 0 @($first,(Sample 1500 0),(Sample 2200 0))) -ne 'duration-outside-window' -or
        (Measure-TrailObservation 0 @($first,(Sample 10400 0))) -ne 'restore-not-yet-stable' -or
        (Measure-TrailObservation 0 @($first,(Sample 10400 0),(Sample 11000 4))) -ne 'preview-restarted' -or
        (Measure-TrailObservation 0 @($first,(Sample 10500 4))) -ne 'restore-not-observed') {
        throw 'Pointer evidence replay failed.'
    }
    Write-Host 'Read-only pointer observer: eight observation cases passed; client observation not run.'
    return
}

if (!$IsolatedTestSession) { throw 'Use an isolated test session. This tool does not alter settings or start NEXORA.' }
$os = Get-CimInstance Win32_OperatingSystem
$build = [int]$os.BuildNumber
if ($os.ProductType -ne 1 -or ($build -ne 19045 -and $build -lt 22000) -or
    $env:PROCESSOR_ARCHITECTURE -ne 'AMD64' -or
    ($env:PROCESSOR_ARCHITEW6432 -and $env:PROCESSOR_ARCHITEW6432 -ne 'AMD64') -or ![Environment]::UserInteractive) {
    throw 'An interactive native AMD64 Windows 10 22H2 or Windows 11 client is required.'
}
Add-Type -AssemblyName System.Windows.Forms
if ([Windows.Forms.SystemInformation]::TerminalServerSession) { throw 'A local console is required.' }
$report = [IO.Path]::GetFullPath($ReportPath)
$directory = [IO.DirectoryInfo]::new([IO.Path]::GetDirectoryName($report))
if (!$directory.Exists -or (Test-Path -LiteralPath $report) -or
    [IO.DriveInfo]::new([IO.Path]::GetPathRoot($report)).DriveType -ne 'Fixed') {
    throw 'Use a new report file in an existing fixed local directory.'
}
for ($part = $directory; $part; $part = $part.Parent) {
    if ($part.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected report directory is not supported.' }
}
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class NexoraReadOnlyTrailEvidence {
    private const uint SpiGetMouseTrails = 0x005E;
    [DllImport("user32.dll", EntryPoint="SystemParametersInfoW", ExactSpelling=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadSystemParameter(uint action, uint param, out int data, uint flags);
    public static int GetTrailCount() {
        int value;
        return ReadSystemParameter(SpiGetMouseTrails, 0, out value, 0) ? value : -1;
    }
}
'@
$baseline = [NexoraReadOnlyTrailEvidence]::GetTrailCount()
if ($baseline -lt 0 -or $baseline -gt 32 -or $baseline -eq $preview) {
    throw 'Baseline unavailable or already set to the preview value. No changes were made.'
}
Start-Sleep -Milliseconds 350
if (!(Test-EquivalentTrail ([NexoraReadOnlyTrailEvidence]::GetTrailCount()) $baseline)) {
    throw 'Baseline changed before observation. No changes were made.'
}
Write-Host 'READY: in the disposable client, click NEXORA pointer preview once, then leave it alone. Do not edit Windows mouse settings.'
$samples = [Collections.Generic.List[object]]::new()
$clock = [Diagnostics.Stopwatch]::StartNew()
$firstActive = -1L
$status = 'preview-not-observed'
do {
    $value = [NexoraReadOnlyTrailEvidence]::GetTrailCount()
    $time = $clock.ElapsedMilliseconds
    if ($value -eq $preview -and $firstActive -lt 0) { $firstActive = $time }
    $samples.Add([pscustomobject]@{ Ms=$time; Value=$value })
    $status = Measure-TrailObservation $baseline $samples.ToArray()
    if ($status -notin 'preview-not-observed','restore-not-observed','restore-not-yet-stable') { break }
    Start-Sleep -Milliseconds 150
} while (($firstActive -lt 0 -and $clock.ElapsedMilliseconds -lt 30000) -or
    ($firstActive -ge 0 -and $clock.ElapsedMilliseconds -lt ($firstActive + 13000)))
$record = [ordered]@{
    result = $status; client = $os.Caption; build = $build; architecture = 'native AMD64'
    recordedUtc = [DateTime]::UtcNow.ToString('o'); baseline = $baseline; expectedPreview = $preview
    samples = $samples.ToArray()
    notCovered = @('visual appearance','startup recovery','uninstall recovery','persistent profile state','exact installer identity')
}
$stream = [IO.FileStream]::new($report,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
$writer = [IO.StreamWriter]::new($stream)
try { $writer.Write(($record | ConvertTo-Json -Depth 4)) } finally { $writer.Dispose() }
if ($status -ne 'observed-native-timer-return') { throw "Pointer timer was not accepted: $status." }
Write-Host 'Observed the native preview value, stable return to the baseline, and expected timing. No settings were changed by the observer.'
