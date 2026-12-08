[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$InstalledExe,
    [Parameter(Mandatory)][string]$LogDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows') {
    throw 'The profile crash fixture requires a disposable hosted Windows environment.'
}
$exe = [IO.Path]::GetFullPath($InstalledExe)
$runner = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($env:RUNNER_TEMP))
if (!$exe.StartsWith($runner + '\', [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($exe) -cne 'Nexora.exe' -or !(Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw 'Expected the disposable installed test binary.'
}
for ($item = Get-Item -LiteralPath $exe; $null -ne $item; $item = if ($item -is [IO.FileInfo]) { $item.Directory } else { $item.Parent }) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Installed binary path is redirected.' }
}
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('NEXORA-owned-crash-' + [Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $fixture) { throw 'Existing fixture.' }
$ready = Join-Path $fixture 'committed.ready'
$settings = Join-Path $fixture 'settings.json'
$backup = Join-Path $fixture 'settings.json.bak'
$evidence = Join-Path $fixture 'nexora.log'
function Stop-OwnedProcess($process) {
    if (!$process.HasExited) { $process.Kill(); if (!$process.WaitForExit(6000)) { throw 'Owned test process could not exit.' } }
}
try {
    $own = Start-Process -FilePath $exe -ArgumentList ('--qa-profile-crash-hosted hold --data-dir "{0}"' -f $fixture) -WindowStyle Hidden -PassThru
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        while (!$own.HasExited -and !(Test-Path -LiteralPath $ready -PathType Leaf) -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 100
        }
        if ($own.HasExited -or !(Test-Path -LiteralPath $ready -PathType Leaf) -or
            (Get-Content -LiteralPath $ready -Raw) -cne [string]$own.Id -or $own.MainModule.FileName -ine $exe) {
            throw 'The exact owned process did not confirm a committed profile.'
        }
        $digest = (Get-FileHash -LiteralPath $settings -Algorithm SHA256).Hash
        $backupDigest = (Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash
        if ($digest -ceq $backupDigest) { throw 'The distinct previous settings were not backed up.' }
        Stop-OwnedProcess $own
    } finally { Stop-OwnedProcess $own; $own.Dispose() }

    $reopened = Start-Process -FilePath $exe -ArgumentList ('--qa-profile-crash-hosted reopen --data-dir "{0}"' -f $fixture) -WindowStyle Hidden -PassThru
    try {
        if (!$reopened.WaitForExit(15000) -or $reopened.ExitCode -ne 0) { throw 'The second process did not reload its profile.' }
    } finally { Stop-OwnedProcess $reopened; $reopened.Dispose() }
    if (!(Select-String -Quiet -LiteralPath $evidence -Pattern ' profile_crash_reopened_verified$') -or
        (Get-FileHash -LiteralPath $settings -Algorithm SHA256).Hash -cne $digest -or
        (Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash -cne $backupDigest) {
        throw 'Reopen evidence or profile byte comparison failed.'
    }
    Write-Host 'Installed WPF reopened after an abrupt owned-process exit and preserved committed settings and backup.'
} finally {
    if (Test-Path -LiteralPath $evidence -PathType Leaf) {
        Copy-Item -LiteralPath $evidence -Destination (Join-Path $LogDirectory 'profile-owned-crash.log')
    }
}
