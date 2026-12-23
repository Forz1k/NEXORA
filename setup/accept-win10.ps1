[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$InstallerPath,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedSha256,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$DisposableMachine,
    [ValidateRange(60,300)][int]$SampleSeconds = 60
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$DisposableMachine) { throw 'Use an isolated, disposable Windows 10 test machine and explicitly pass -DisposableMachine.' }
$os = Get-CimInstance Win32_OperatingSystem
if ([int]$os.ProductType -ne 1 -or [int]$os.BuildNumber -ne 19045 -or ![Environment]::Is64BitOperatingSystem -or
    $env:PROCESSOR_ARCHITECTURE -ne 'AMD64' -or ![Environment]::UserInteractive) {
    throw 'Windows 10 22H2 x64 (build 19045) in an interactive x64 desktop session is required.'
}
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if ([Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this test without elevation.'
}
$installer = (Resolve-Path -LiteralPath $InstallerPath).ProviderPath
if ((Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash -ne $ExpectedSha256) { throw 'Installer SHA-256 mismatch.' }
$root = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $root) { throw 'Output directory must not already exist.' }
$registration = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NEXORA-Desktop-PerUser_is1'
$profilePath = Join-Path $env:LOCALAPPDATA 'NEXORA'
$defaultInstall = Join-Path $env:LOCALAPPDATA 'Programs\NEXORA'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'NEXORA.lnk'
$startupKey = 'Software\Microsoft\Windows\CurrentVersion\Run'
function Get-StartupValue {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($startupKey)
    if ($null -eq $key) { return $null }
    try { return $key.GetValue('NEXORA') } finally { $key.Dispose() }
}
if ((Test-Path -LiteralPath $registration) -or (Test-Path -LiteralPath $profilePath) -or
    (Test-Path -LiteralPath $shortcut) -or (Test-Path -LiteralPath $defaultInstall) -or
    ($null -ne (Get-StartupValue)) -or (Get-Process Nexora -ErrorAction SilentlyContinue)) {
    throw 'This is not a clean test account. Existing NEXORA state was not touched.'
}
New-Item -ItemType Directory -Path $root | Out-Null
$installDir = Join-Path $root 'installed'
$smokeDir = Join-Path $root 'smoke'
$uninstaller = Join-Path $installDir 'unins000.exe'
$exe = Join-Path $installDir 'Nexora.exe'

function Invoke-VerifiedProcess([string]$Path, [string]$Arguments, [int]$Seconds) {
    $p = Start-Process -FilePath $Path -ArgumentList $Arguments -PassThru
    try {
        if (!$p.WaitForExit($Seconds * 1000)) {
            Stop-Process -Id $p.Id -Force
            throw "Timed out: $([IO.Path]::GetFileName($Path))"
        }
        if ($p.ExitCode -ne 0) { throw "$([IO.Path]::GetFileName($Path)) exit code $($p.ExitCode)" }
    } finally { $p.Dispose() }
}

$app = $null
$sample = $null
try {
    $installLog = Join-Path $root 'install.log'
    Invoke-VerifiedProcess $installer "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=`"$installDir`" /LOG=`"$installLog`"" 120
    if (!(Test-Path -LiteralPath $registration) -or !(Test-Path -LiteralPath $shortcut) -or
        !(Test-Path -LiteralPath $exe -PathType Leaf) -or ($null -ne (Get-StartupValue))) {
        throw 'Installation, shortcut or disabled-by-default startup did not match expectations.'
    }
    Invoke-VerifiedProcess $exe "--smoke-test --data-dir `"$smokeDir`"" 45
    $png = Join-Path $smokeDir 'smoke-window.png'
    if (!(Test-Path -LiteralPath $png -PathType Leaf) -or
        [BitConverter]::ToString([IO.File]::ReadAllBytes($png), 0, 8) -ne '89-50-4E-47-0D-0A-1A-0A') {
        throw 'The installed app did not produce a valid screenshot signature.'
    }

    $app = Start-Process -FilePath $exe -PassThru
    $deadline = (Get-Date).AddSeconds(25)
    do {
        $app.Refresh()
        if ($app.HasExited) { throw 'Normal mode exited before showing a window.' }
        if ($app.MainWindowHandle -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    if ($app.MainWindowTitle -notmatch 'NEXORA' -or !$app.Responding) { throw 'The normal app window did not respond.' }

    Start-Sleep -Seconds 10
    $app.Refresh()
    $cpuBefore = $app.TotalProcessorTime.TotalSeconds
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $peakWorkingSet = [long]0
    $lastWorkingSet = [long]0
    for ($i = 0; $i -lt $SampleSeconds; $i++) {
        Start-Sleep -Seconds 1
        $app.Refresh()
        if ($app.HasExited -or !$app.Responding) { throw 'Normal-mode idle session failed.' }
        $lastWorkingSet = $app.WorkingSet64
        $peakWorkingSet = [Math]::Max($peakWorkingSet, $lastWorkingSet)
    }
    $elapsed = $clock.Elapsed.TotalSeconds
    $sample = [ordered]@{
        osBuild = $os.BuildNumber
        logicalProcessors = [Environment]::ProcessorCount
        seconds = [Math]::Round($elapsed, 2)
        cpuPercentOfSystemCapacity = [Math]::Round(100 * ($app.TotalProcessorTime.TotalSeconds - $cpuBefore) / ($elapsed * [Environment]::ProcessorCount), 3)
        peakSampledWorkingSetMiB = [Math]::Round($peakWorkingSet / 1MB, 2)
        finalWorkingSetMiB = [Math]::Round($lastWorkingSet / 1MB, 2)
        measurement = 'Normal mode, idle in foreground; entire app, not an isolated Core measurement.'
    }
} finally {
    if ($null -ne $app) {
        try {
            if (!$app.HasExited) {
                [void]$app.CloseMainWindow()
                if (!$app.WaitForExit(3000)) { Stop-Process -Id $app.Id -Force; [void]$app.WaitForExit(3000) }
            }
        } finally { $app.Dispose() }
    }
    if (Test-Path -LiteralPath $uninstaller -PathType Leaf) {
        $removeLog = Join-Path $root 'uninstall.log'
        Invoke-VerifiedProcess $uninstaller "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=`"$removeLog`"" 120
        $until = (Get-Date).AddSeconds(15)
        while ((Test-Path -LiteralPath $exe) -and (Get-Date) -lt $until) { Start-Sleep -Milliseconds 250 }
    }
    if ((Test-Path -LiteralPath $exe) -or (Test-Path -LiteralPath $registration) -or
        (Test-Path -LiteralPath $shortcut) -or ($null -ne (Get-StartupValue))) { throw 'Test installation cleanup failed.' }
}
$sample['installerSha256'] = $ExpectedSha256.ToLowerInvariant()
$sample['status'] = 'client-smoke-passed'
$sample | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $root 'result.json') -Encoding UTF8
Write-Host "Windows 10 client smoke completed. Evidence: $root"
