[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SetupPath,
    [Parameter(Mandatory)][string]$UninstallPath,
    [Parameter(Mandatory)][string]$InstalledExe,
    [Parameter(Mandatory)][string]$LogDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'Recovery guard tests require an isolated hosted Windows desktop.'
}
$installedFolder = [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($InstalledExe))
$runnerTemp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($env:RUNNER_TEMP)) + [IO.Path]::DirectorySeparatorChar
if (!$installedFolder.StartsWith($runnerTemp, [StringComparison]::OrdinalIgnoreCase)) { throw 'Expected a disposable installed fixture.' }
$root = Join-Path $env:LOCALAPPDATA 'NEXORA'
if (Test-Path -LiteralPath $root) { throw 'Refusing to touch an existing local NEXORA profile.' }
$fixtures = @(
    @{ Folder = 'wallpaper-rollback'; Name = 'wallpaper-undo.json'; Label = 'wallpaper' },
    @{ Folder = 'wallpaper-batch'; Name = 'batch-pending.json'; Label = 'batch' },
    @{ Folder = 'customizer'; Name = 'pointer-trail-preview-v1.txt'; Label = 'pointer' }
)
function Check-Blocked([string]$program, [string]$arguments, [string]$logPath, [string]$needle) {
    $own = Start-Process -FilePath $program -ArgumentList $arguments -WindowStyle Hidden -PassThru
    try {
        if (!$own.WaitForExit(30000)) {
            if (!$own.HasExited) { $own.Kill(); $own.WaitForExit(3000) | Out-Null }
            throw 'Test installer or uninstaller did not exit.'
        }
    } finally { $own.Dispose() }
    if (!(Test-Path -LiteralPath $logPath -PathType Leaf) -or
        !(Select-String -Quiet -SimpleMatch -LiteralPath $logPath -Pattern $needle) -or
        !(Test-Path -LiteralPath $InstalledExe -PathType Leaf)) {
        throw 'A pending recovery record did not preserve the installed app.'
    }
}
New-Item -ItemType Directory -Path $root | Out-Null
try {
    foreach ($fixture in $fixtures) {
        $folder = Join-Path $root $fixture.Folder
        $marker = Join-Path $folder $fixture.Name
        New-Item -ItemType Directory -Path $folder | Out-Null
        try {
            'Synthetic fixture only; not an actual setting or recovery record.' | Set-Content -LiteralPath $marker -Encoding ascii
            $uninstallLog = Join-Path $LogDirectory ("recovery-uninstall-" + $fixture.Label + ".log")
            $setupLog = Join-Path $LogDirectory ("recovery-setup-" + $fixture.Label + ".log")
            Check-Blocked $UninstallPath ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="{0}"' -f $uninstallLog) $uninstallLog 'Uninstall blocked: a NEXORA recovery record is still pending.'
            Check-Blocked $SetupPath ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /DIR="{0}" /LOG="{1}"' -f $installedFolder, $setupLog) $setupLog 'Install blocked: a NEXORA recovery record is still pending.'
            if (!(Test-Path -LiteralPath $marker -PathType Leaf)) { throw 'A pending record was removed.' }
        } finally {
            if (Test-Path -LiteralPath $marker -PathType Leaf) { Remove-Item -LiteralPath $marker }
            if (@(Get-ChildItem -LiteralPath $folder -Force).Count -eq 0) { Remove-Item -LiteralPath $folder }
        }
    }
} finally {
    if (@(Get-ChildItem -LiteralPath $root -Force).Count -eq 0) { Remove-Item -LiteralPath $root }
}
Write-Host 'Hosted setup and uninstall preserved all three synthetic pending recovery records.'
