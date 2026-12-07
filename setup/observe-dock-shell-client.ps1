[CmdletBinding()]
param(
    [Parameter(Mandatory)][switch]$IsolatedTestSession,
    [Parameter(Mandatory)][string]$InstalledNexoraExe,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedExeSha256
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsolatedTestSession) { throw 'Use an isolated client only. Do not restart Explorer on the active PC.' }
$os = Get-CimInstance Win32_OperatingSystem
$build = [int]$os.BuildNumber
if ($os.ProductType -ne 1 -or ($build -ne 19045 -and $build -lt 22000) -or
    $env:PROCESSOR_ARCHITECTURE -ne 'AMD64' -or
    ($env:PROCESSOR_ARCHITEW6432 -and $env:PROCESSOR_ARCHITEW6432 -ne 'AMD64') -or ![Environment]::UserInteractive) {
    throw 'An interactive native AMD64 Windows 10 22H2 or Windows 11 client is required.'
}
$exe = (Resolve-Path -LiteralPath $InstalledNexoraExe).ProviderPath
$entry = Get-Item -LiteralPath $exe
if ($entry -isnot [IO.FileInfo] -or $entry.Name -ne 'Nexora.exe' -or
    ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    [IO.DriveInfo]::new([IO.Path]::GetPathRoot($exe)).DriveType -ne 'Fixed' -or
    (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $ExpectedExeSha256) {
    throw 'Only the verified exact installed Nexora.exe may be observed.'
}
for ($part = $entry.Directory; $part; $part = $part.Parent) {
    if ($part.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected application directory is not supported.' }
}
$root = Join-Path ([IO.Path]::GetTempPath()) ('NEXORA-shell-client-' + [Guid]::NewGuid().ToString('N'))
$ready = Join-Path $root 'ready.txt'
$result = Join-Path $root 'result.txt'
$mode = '--qa-dock-client-shell-watch --data-dir "{0}"' -f $root
$owned = Start-Process -FilePath $exe -ArgumentList $mode -WindowStyle Hidden -PassThru
try {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path -LiteralPath $ready -PathType Leaf) -and !$owned.HasExited -and $clock.ElapsedMilliseconds -lt 12000) {
        Start-Sleep -Milliseconds 150
    }
    if ($owned.HasExited -or !(Test-Path -LiteralPath $ready -PathType Leaf)) { throw 'Dock observer was not ready.' }
    $previous = Get-Content -LiteralPath $ready -Raw
    if ($previous -notmatch '^[1-9][0-9]{0,9}$') { throw 'No original shell PID was recorded.' }
    Write-Host 'READY: on the disposable client only, restart Windows Explorer from Task Manager. The observer never stops or restarts Explorer.'
    if (!$owned.WaitForExit(78000) -or $owned.ExitCode -ne 0 -or !(Test-Path -LiteralPath $result -PathType Leaf)) {
        throw 'No confirmed shell replacement and Dock recovery.'
    }
    $evidence = Get-Content -LiteralPath $result -Raw | ConvertFrom-Json
    if ($evidence.result -cne 'observed-native-explorer-replacement' -or [string]$evidence.previousShellPid -cne $previous -or
        $evidence.replacementShellPid -le 0 -or $evidence.replacementShellPid -eq $evidence.previousShellPid -or
        $evidence.sameDockWindow -ne $true -or $evidence.sameDisplay -ne $true -or $evidence.closedThroughDockButton -ne $true) {
        throw 'Native shell restart evidence was incomplete.'
    }
    [pscustomobject]@{
        result = $evidence.result; client = $os.Caption; build = $build; architecture = 'native AMD64'
        exeSha256 = $ExpectedExeSha256.ToLowerInvariant(); evidencePath = $result
    } | ConvertTo-Json
} finally {
    if (!$owned.HasExited) { Stop-Process -InputObject $owned -Force }
    $owned.Dispose()
}
