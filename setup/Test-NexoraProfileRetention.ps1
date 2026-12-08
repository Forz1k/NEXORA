[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SetupPath,
    [Parameter(Mandatory)][string]$LogDirectory,
    [string]$PreviousSetupPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows') {
    throw 'Profile-retention fixtures require an isolated hosted Windows runner.'
}
$runnerTemp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($env:RUNNER_TEMP))
$build = [IO.Path]::GetFullPath($SetupPath)
if (!$build.StartsWith($runnerTemp + '\', [StringComparison]::OrdinalIgnoreCase) -or
    !(Test-Path -LiteralPath $build -PathType Leaf)) { throw 'Expected an installer created by this hosted job.' }
$firstBuild = $build
$crossVersion = ![string]::IsNullOrWhiteSpace($PreviousSetupPath)
if ($crossVersion) {
    $firstBuild = [IO.Path]::GetFullPath($PreviousSetupPath)
    if (!$firstBuild.StartsWith($runnerTemp + '\', [StringComparison]::OrdinalIgnoreCase) -or
        !(Test-Path -LiteralPath $firstBuild -PathType Leaf) -or
        [string]::Equals($firstBuild, $build, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Expected a separate previous installer in the hosted runner.'
    }
}
$install = Join-Path $runnerTemp ('nexora-profile-retention-' + [Guid]::NewGuid().ToString('N'))
$profile = Join-Path $env:LOCALAPPDATA 'NEXORA'
$reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NEXORA-Desktop-PerUser_is1'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'NEXORA.lnk'
$exe = Join-Path $install 'Nexora.exe'
$uninstall = Join-Path $install 'unins000.exe'
if ((Test-Path -LiteralPath $profile) -or (Test-Path -LiteralPath $reg) -or (Test-Path -LiteralPath $shortcut) -or
    (Test-Path -LiteralPath $install) -or (Get-Process -Name Nexora -ErrorAction SilentlyContinue)) {
    throw 'Refusing to use a runner with pre-existing NEXORA state.'
}
function Invoke-OwnedFixture([string]$file, [string]$arguments) {
    $own = Start-Process -FilePath $file -ArgumentList $arguments -WindowStyle Hidden -PassThru
    try {
        if (!$own.WaitForExit(90000)) {
            if (!$own.HasExited) { $own.Kill(); $own.WaitForExit(4000) | Out-Null }
            throw 'Hosted setup fixture timed out.'
        }
        if ($own.ExitCode -ne 0) { throw "Hosted setup fixture exited with $($own.ExitCode)." }
    } finally { $own.Dispose() }
}
function Is-OwnedRegistration {
    if (!(Test-Path -LiteralPath $reg)) { return $false }
    $entry = Get-ItemProperty -LiteralPath $reg
    if ($entry.PSObject.Properties.Name -notcontains 'InstallLocation') { return $false }
    return [string]::Equals($entry.InstallLocation.TrimEnd('\'), $install, [StringComparison]::OrdinalIgnoreCase)
}
function Install-Fixture([string]$logName, [string]$file = $build) {
    Invoke-OwnedFixture $file ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /DIR="{0}" /LOG="{1}"' -f $install, (Join-Path $LogDirectory $logName))
    if (!(Is-OwnedRegistration) -or !(Test-Path -LiteralPath $exe -PathType Leaf) -or
        !(Test-Path -LiteralPath $shortcut -PathType Leaf) -or !(Test-Path -LiteralPath $uninstall -PathType Leaf)) {
        throw 'Fixture did not install into its own disposable directory.'
    }
}
function Uninstall-Fixture([string]$logName) {
    if (!(Is-OwnedRegistration) -or !(Test-Path -LiteralPath $uninstall -PathType Leaf)) {
        throw 'Fixture cannot establish uninstaller ownership.'
    }
    Invoke-OwnedFixture $uninstall ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /LOG="{0}"' -f (Join-Path $LogDirectory $logName))
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while ((Test-Path -LiteralPath $install) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 250 }
    if ((Test-Path -LiteralPath $install) -or (Test-Path -LiteralPath $reg) -or (Test-Path -LiteralPath $shortcut)) {
        throw 'Fixture uninstall did not finish removing its directory, registration and shortcut.'
    }
}
$fixtures = [ordered]@{
    'settings.json' = '{"schema":1,"theme":"Dark","accent":"#8866CC","reduceMotion":true}'
    'settings.json.bak' = '{"schema":1,"theme":"Light","accent":"#4455AA","reduceMotion":false}'
    'widgets\widget-board.json' = '{"Schema":1,"Tiles":[{"Id":"35b843f6-f6e1-4120-ba1b-409700cb81f4","Kind":"note","Column":5,"Row":2,"Width":7,"Height":3,"Note":"Synthetic CI note"}]}'
}
$expected = [ordered]@{}
$madeProfile = $false
function Assert-SyntheticTree {
    $widgets = Join-Path $profile 'widgets'
    foreach ($directory in @($profile, $widgets)) {
        $item = Get-Item -LiteralPath $directory -Force
        if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Unexpected synthetic profile directory kind.'
        }
    }
    $rootNames = @(Get-ChildItem -LiteralPath $profile -Force | ForEach-Object Name | Sort-Object)
    $widgetNames = @(Get-ChildItem -LiteralPath $widgets -Force | ForEach-Object Name | Sort-Object)
    if (($rootNames -join '|') -cne 'settings.json|settings.json.bak|widgets' -or
        ($widgetNames -join '|') -cne 'widget-board.json') {
        throw 'Installation or launch created unexpected ordinary profile entries.'
    }
}
function Assert-SmokeFrame([string]$name) {
    $data = Join-Path $LogDirectory $name
    Invoke-OwnedFixture $exe ('--smoke-test --data-dir "{0}"' -f $data)
    $frame = Join-Path $data 'smoke-window.png'
    if (!(Test-Path -LiteralPath $frame -PathType Leaf) -or
        (Get-Item -LiteralPath $frame).Length -le 8 -or
        [BitConverter]::ToString([IO.File]::ReadAllBytes($frame), 0, 8) -cne '89-50-4E-47-0D-0A-1A-0A') {
        throw "Installed fixture did not produce its WPF smoke screenshot: $name."
    }
}
function Assert-Retention {
    Assert-SyntheticTree
    foreach ($name in $expected.Keys) {
        $leaf = Join-Path $profile $name
        if (!(Test-Path -LiteralPath $leaf -PathType Leaf) -or
            ((Get-Item -LiteralPath $leaf).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-FileHash -LiteralPath $leaf -Algorithm SHA256).Hash -cne $expected[$name]) {
            throw 'Synthetic profile content did not survive byte for byte.'
        }
    }
}
try {
    Install-Fixture 'profile-retention-first-install.log' $firstBuild
    $initialVersion = (Get-ItemProperty -LiteralPath $reg).DisplayVersion
    $initialExe = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    if ($crossVersion -and $initialVersion -cne '0.1.0') { throw 'Unexpected previous installed version.' }
    if (Test-Path -LiteralPath $profile) { throw 'Setup unexpectedly created a new user data folder.' }
    New-Item -Path $profile -ItemType Directory | Out-Null
    $madeProfile = $true
    New-Item -Path (Join-Path $profile 'widgets') -ItemType Directory | Out-Null
    foreach ($name in $fixtures.Keys) {
        $leaf = Join-Path $profile $name
        [IO.File]::WriteAllText($leaf, $fixtures[$name], [Text.UTF8Encoding]::new($false))
        $expected[$name] = (Get-FileHash -LiteralPath $leaf -Algorithm SHA256).Hash
    }
    Install-Fixture 'profile-retention-reinstall.log'
    if ($crossVersion -and ((Get-ItemProperty -LiteralPath $reg).DisplayVersion -cne '1.0.0' -or
        (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ceq $initialExe)) {
        throw 'Upgrade did not replace 0.1.0 with the 1.0.0 executable.'
    }
    Assert-Retention
    if ($crossVersion) {
        Assert-SmokeFrame 'upgraded-app-smoke'
        Assert-Retention
        Write-Host 'The 1.0.0 executable launched after upgrade; ordinary synthetic data remains unchanged.'
    }
    Uninstall-Fixture 'profile-retention-uninstall.log'
    Assert-Retention
    if ($crossVersion) {
        Install-Fixture 'profile-retention-restore-previous.log' $firstBuild
        if ((Get-ItemProperty -LiteralPath $reg).DisplayVersion -cne $initialVersion -or
            (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -cne $initialExe) {
            throw 'Reinstallation did not restore the original version and executable.'
        }
        Assert-Retention
        Assert-SmokeFrame 'restored-foundation-smoke'
        Assert-Retention
        Uninstall-Fixture 'profile-retention-restored-uninstall.log'
        Assert-Retention
        Write-Host 'Previous executable restored and launched with isolated smoke data. Synthetic profile hashes survived recovery and final uninstall.'
    }
} finally {
    if ((Is-OwnedRegistration) -and (Test-Path -LiteralPath $uninstall -PathType Leaf)) {
        Uninstall-Fixture 'profile-retention-cleanup.log'
    }
    if ($madeProfile) {
        foreach ($name in $expected.Keys) {
            $leaf = Join-Path $profile $name
            if ((Test-Path -LiteralPath $leaf -PathType Leaf) -and
                !((Get-Item -LiteralPath $leaf).Attributes -band [IO.FileAttributes]::ReparsePoint) -and
                (Get-FileHash -LiteralPath $leaf -Algorithm SHA256).Hash -ceq $expected[$name]) {
                Remove-Item -LiteralPath $leaf
            }
        }
        foreach ($folder in @((Join-Path $profile 'widgets'), $profile)) {
            if ((Test-Path -LiteralPath $folder -PathType Container) -and
                !((Get-Item -LiteralPath $folder).Attributes -band [IO.FileAttributes]::ReparsePoint) -and
                @(Get-ChildItem -LiteralPath $folder -Force).Count -eq 0) { Remove-Item -LiteralPath $folder }
        }
    }
}
if ($crossVersion) {
    Write-Host 'Hosted upgrade 0.1.0 to 1.0.0 replaced the executable and preserved synthetic settings, backup and widget board byte for byte through uninstall.'
} else {
    Write-Host 'Hosted same-version reinstall and uninstall preserved synthetic settings, backup and widget board byte for byte.'
}
