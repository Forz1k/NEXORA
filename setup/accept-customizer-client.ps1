param(
    [Parameter(Mandatory)][string]$InstallerPath,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedSha256,
    [Parameter(Mandatory)][string]$ReportPath,
    [switch]$IsolatedTestProfile,
    [switch]$WatchPhysicalDisconnect,
    [switch]$SingleDisplaySanity
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsolatedTestProfile) { throw 'Use an isolated clean test profile and explicitly pass -IsolatedTestProfile.' }

$os = Get-CimInstance Win32_OperatingSystem
$build = [int]$os.BuildNumber
if ($os.ProductType -ne 1 -or ($build -ne 19045 -and $build -lt 22000) -or
    $env:PROCESSOR_ARCHITECTURE -ne 'AMD64' -or
    ($env:PROCESSOR_ARCHITEW6432 -and $env:PROCESSOR_ARCHITEW6432 -ne 'AMD64') -or
    ![Environment]::UserInteractive) {
    throw 'An interactive native x64 Windows 10 22H2 or Windows 11 client is required, not Server or emulation.'
}
Add-Type -AssemblyName System.Windows.Forms
if ($SingleDisplaySanity -and $WatchPhysicalDisconnect) { throw 'Single-display sanity cannot be combined with physical disconnect.' }
$screens = @([Windows.Forms.Screen]::AllScreens)
$secondary = @($screens | Where-Object { !$_.Primary }).Count
if ([Windows.Forms.SystemInformation]::TerminalServerSession -or
    ($SingleDisplaySanity -and ($screens.Count -ne 1 -or $secondary -ne 0)) -or
    (!$SingleDisplaySanity -and $secondary -ne 1)) {
    throw 'A local console with the selected display configuration is required.'
}

function Assert-LocalDirectory([string]$Path) {
    $full = [IO.Path]::GetFullPath($Path)
    if (![IO.Directory]::Exists($full) -or [IO.DriveInfo]::new([IO.Path]::GetPathRoot($full)).DriveType -ne 'Fixed') {
        throw 'A local, fixed directory is required.'
    }
    for ($d = [IO.DirectoryInfo]::new($full); $d; $d = $d.Parent) {
        if ($d.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected directory is not supported.' }
    }
}

$installer = (Resolve-Path -LiteralPath $InstallerPath).ProviderPath
Assert-LocalDirectory (Split-Path -Parent $installer)
if (!(Test-Path -LiteralPath $installer -PathType Leaf) -or
    ((Get-Item -LiteralPath $installer).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash -ne $ExpectedSha256) {
    throw 'Installer is not the expected non-redirected file.'
}
$report = [IO.Path]::GetFullPath($ReportPath)
if ((Test-Path -LiteralPath $report) -or !(Test-Path -LiteralPath (Split-Path -Parent $report) -PathType Container)) {
    throw 'The report must be a new file in an existing output folder.'
}

Assert-LocalDirectory (Split-Path -Parent $report)

$registry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NEXORA-Desktop-PerUser_is1'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$profilePath = Join-Path $env:LOCALAPPDATA 'NEXORA'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'NEXORA.lnk'
$defaultInstall = Join-Path $env:LOCALAPPDATA 'Programs\NEXORA'

function Assert-CleanAccount {
    if ((Test-Path -LiteralPath $registry) -or (Test-Path -LiteralPath $profilePath) -or
        (Test-Path -LiteralPath $shortcut) -or (Test-Path -LiteralPath $defaultInstall) -or
        (Get-ItemProperty -LiteralPath $runKey -Name NEXORA -ErrorAction SilentlyContinue) -or
        (Get-Process Nexora -ErrorAction SilentlyContinue)) {
        throw 'Existing NEXORA installation or profile; no test changes made to it.'
    }
}

function Invoke-OwnedProcess([string]$Executable, [string]$Arguments, [int]$Seconds) {
    $p = Start-Process -FilePath $Executable -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    try {
        if (!$p.WaitForExit($Seconds * 1000)) {
            Stop-Process -InputObject $p -Force
            throw "Timed out: $([IO.Path]::GetFileName($Executable))"
        }
        if ($p.ExitCode -ne 0) { throw "$([IO.Path]::GetFileName($Executable)) exit $($p.ExitCode)" }
    } finally { $p.Dispose() }
}

function Wait-ObserverMarker([System.Diagnostics.Process]$Process,[string]$Path,[int]$Seconds) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path -LiteralPath $Path -PathType Leaf) -and !$Process.HasExited -and $clock.Elapsed.TotalSeconds -lt $Seconds) {
        Start-Sleep -Milliseconds 150
    }
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "No observer marker: $([IO.Path]::GetFileName($Path)). Disconnect was not accepted." }
}

Assert-CleanAccount
$temp = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())
Assert-LocalDirectory $temp
$tag = [Guid]::NewGuid().ToString('N')
$root = Join-Path $temp "NEXORA-DockCandidate-$tag"
$qa = Join-Path $temp "NEXORA-dock-qa-$tag"
$hotplug = Join-Path $temp "NEXORA-dock-hotplug-$tag"
$install = Join-Path $root 'installed'
$package = Join-Path $root 'package'
$staged = Join-Path $package 'setup.exe'
$start = Get-Date
$defenderLog = 'Microsoft-Windows-Windows Defender/Operational'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$elevated = [Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$record = [ordered]@{
    result = 'incomplete'; platform = $os.Caption; build = $build; architecture = 'native AMD64'; elevated = $elevated
    sha256 = $ExpectedSha256.ToLowerInvariant(); checkedUtc = $start.ToUniversalTime().ToString('o')
    defenderScan = $null; dock = $null; hotplug = $null; uninstall = $null
    notCovered = @('real monitor detach','mixed DPI','real Explorer restart','actual external app or Settings launch','pointer preview')
}
if ($SingleDisplaySanity) { $record.notCovered += 'secondary-display placement' }
New-Item -ItemType Directory -Path $package | Out-Null
try {
    Copy-Item -LiteralPath $installer -Destination $staged
    if ((Get-FileHash -LiteralPath $staged -Algorithm SHA256).Hash -ne $ExpectedSha256) { throw 'Staged copy hash mismatch.' }
    $platform = Join-Path $env:ProgramData 'Microsoft\Windows Defender\Platform'
    $scanner = Get-ChildItem -LiteralPath $platform -Directory | Sort-Object Name -Descending |
        ForEach-Object { Join-Path $_.FullName 'MpCmdRun.exe' } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (!$scanner) { throw 'No Microsoft Defender scanner found.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $scanner
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Microsoft') {
        throw 'Microsoft Defender signature could not be validated.'
    }
    $scanStart = Get-Date
    Invoke-OwnedProcess $scanner "-Scan -ScanType 3 -File `"$package`" -CpuThrottling 20" 60
    $end = $null
    for ($i = 0; $i -lt 12 -and !$end; $i++) {
        $events = @(Get-WinEvent -FilterHashtable @{ LogName=$defenderLog;Id=1000,1001,1116,1117,1118,1119;StartTime=$scanStart } -ErrorAction SilentlyContinue)
        if ($events | Where-Object { $_.Id -ge 1116 -and $_.ToXml().Contains($tag) }) { throw 'Defender reported a candidate match; no launch.' }
        $begin = $events | Where-Object { $_.Id -eq 1000 -and $_.ToXml().Contains($tag) } | Select-Object -First 1
        if ($begin) {
            [xml]$xml = $begin.ToXml()
            $id = ($xml.Event.EventData.Data | Where-Object { $_.Name -eq 'Scan ID' } | Select-Object -First 1).'#text'
            if ($id) {
                $end = $events | Where-Object {
                    if ($_.Id -ne 1001 -or $_.TimeCreated -lt $begin.TimeCreated) { return $false }
                    [xml]$doc = $_.ToXml()
                    ($doc.Event.EventData.Data | Where-Object { $_.Name -eq 'Scan ID' } | Select-Object -First 1).'#text' -eq $id
                } | Select-Object -First 1
            }
        }
        if (!$end) { Start-Sleep -Milliseconds 500 }
    }
    if (!$end) { throw 'No completed scoped Defender scan event; no launch.' }
    $record.defenderScan = $id

    Assert-CleanAccount
    if ((Get-FileHash -LiteralPath $staged -Algorithm SHA256).Hash -ne $ExpectedSha256) { throw 'Installer changed after scan.' }
    Invoke-OwnedProcess $staged "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /DIR=`"$install`" /LOG=`"$root\install.log`"" 105
    $exe = Join-Path $install 'Nexora.exe'
    if ((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -notmatch '^0\.4\.0(?:$|[+.-])') {
        throw 'Unexpected installed version.'
    }
    $dockMode = if ($SingleDisplaySanity) { '--qa-dock-single-display' } else { '--qa-dock-secondary' }
    $expectedDisplay = if ($SingleDisplaySanity) { 'only local display (single-display subset)' } else { 'secondary display' }
    Invoke-OwnedProcess $exe "$dockMode --data-dir `"$qa`"" 20
    $result = Get-Content -LiteralPath (Join-Path $qa 'dock-result.txt') -Raw
    if (!$result.StartsWith("PASS: optional dock opened and closed on $expectedDisplay;", [StringComparison]::Ordinal) -or
        $result -notmatch 'Settings button routing verified without opening Windows Settings; foreground unchanged; external application not launched') {
        throw 'Display-specific placement proof is incomplete.'
    }
    $record.dock = $result
    if ($WatchPhysicalDisconnect) {
        $observer = Start-Process -FilePath $exe -ArgumentList "--qa-dock-client-hotplug-observer --data-dir `"$hotplug`"" -WindowStyle Hidden -PassThru
        try {
            Wait-ObserverMarker $observer (Join-Path $hotplug 'dock-hotplug-ready.txt') 15
            Write-Host 'READY: only if agreed, unplug the second display cable. Do not disconnect or change the primary display.'
            Wait-ObserverMarker $observer (Join-Path $hotplug 'dock-hotplug-detached.txt') 55
            Write-Host 'OBSERVED: the second screen left and the Dock closed. Reconnect the second screen.'
            if (!$observer.WaitForExit(45000) -or $observer.ExitCode -ne 0) { throw 'Native monitor reconnection was not confirmed.' }
            $readout = Get-Content -LiteralPath (Join-Path $hotplug 'dock-hotplug-result.txt') -Raw
            if ($readout -notmatch '^PASS: native secondary disconnected and reconnected; same primary geometry; Dock closed without reopening\.$') {
                throw 'No exact native hotplug evidence.'
            }
            $record.hotplug = $readout
            $record.notCovered = @($record.notCovered | Where-Object { $_ -ne 'real monitor detach' })
        } finally {
            if (!$observer.HasExited) { Stop-Process -InputObject $observer -Force }
            $observer.Dispose()
        }
    }
} finally {
    try {
        $uninstaller = Join-Path $install 'unins000.exe'
        if (Test-Path -LiteralPath $uninstaller -PathType Leaf) {
            $entry = Get-ItemProperty -LiteralPath $registry
            if ($entry.InstallLocation.TrimEnd('\') -ne $install) { throw 'Installation does not belong to this acceptance run.' }
            Invoke-OwnedProcess $uninstaller "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /LOG=`"$root\uninstall.log`"" 90
            for ($i = 0; $i -lt 26 -and (Test-Path -LiteralPath $install); $i++) { Start-Sleep -Milliseconds 500 }
        }
        Assert-CleanAccount
        if (Test-Path -LiteralPath $install) { throw 'Temporary install remains.' }
        $record.uninstall = 'verified'
        $hits = @(Get-WinEvent -FilterHashtable @{LogName=$defenderLog;Id=1116,1117,1118,1119;StartTime=$start} -ErrorAction SilentlyContinue |
            Where-Object { $_.ToXml().Contains($tag) })
        if ($hits.Count) { throw 'Defender reported a test match; retain only for incident review.' }
        if ($record.dock -and $record.defenderScan -and (!$WatchPhysicalDisconnect -or $record.hotplug)) {
            $record.result = if ($record.hotplug) { 'passed-secondary-with-native-hotplug' }
                elseif ($SingleDisplaySanity) { 'passed-single-display-subset' }
                else { 'passed-nonactivating-subset' }
        }
    } finally {
        $resultFile = [IO.FileStream]::new($report,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        $writer = [IO.StreamWriter]::new($resultFile)
        try { $writer.Write(($record | ConvertTo-Json -Depth 4)) } finally { $writer.Dispose() }
        Write-Host "Owned fixture paths (inspect then remove separately): $root and $qa"
        if ($WatchPhysicalDisconnect) { Write-Host "Owned observer path: $hotplug" }
    }
}
