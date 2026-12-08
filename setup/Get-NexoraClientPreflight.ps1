[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'NexoraClientPreflight.Policy.ps1')
if (!$IsWindows) { throw 'Windows client preflight must run on Windows.' }

$nt = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$build = 0
[void][int]::TryParse([string]$nt.CurrentBuildNumber, [ref]$build)
Add-Type -AssemblyName System.Windows.Forms
$secondary = @([Windows.Forms.Screen]::AllScreens | Where-Object { !$_.Primary })
$width = if ($secondary.Count -eq 1) { $secondary[0].WorkingArea.Width } else { 0 }
$height = if ($secondary.Count -eq 1) { $secondary[0].WorkingArea.Height } else { 0 }

$normal = Join-Path $env:LOCALAPPDATA 'NEXORA'
$standard = Join-Path $env:LOCALAPPDATA 'Programs\NEXORA'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'NEXORA.lnk'
$hasRegistration = Test-Path -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NEXORA-Desktop-PerUser_is1'
$runEntry = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name NEXORA -ErrorAction SilentlyContinue
$ownProcessPresent = $null -ne (Get-Process -Name Nexora -ErrorAction SilentlyContinue)
$existing = (Test-Path -LiteralPath $normal) -or (Test-Path -LiteralPath $standard) -or
    (Test-Path -LiteralPath $shortcut) -or $hasRegistration -or $null -ne $runEntry -or $ownProcessPresent
$defender = 'unknown'
try {
    if (Get-Command -Name Get-MpComputerStatus -ErrorAction SilentlyContinue) {
        $status = Get-MpComputerStatus
        if ($null -ne $status) {
            $defender = if ($status.AMServiceEnabled -and $status.AntivirusEnabled -and $status.RealTimeProtectionEnabled) {
                'enabled'
            } else { 'disabled' }
        }
    }
} catch { $defender = 'unknown' }

Test-NexoraClientPreflightFacts -InstallationType $nt.InstallationType -Build $build -Architecture ([string][Runtime.InteropServices.RuntimeInformation]::OSArchitecture) -Interactive ([Environment]::UserInteractive) -RemoteSession ([Windows.Forms.SystemInformation]::TerminalServerSession) -SecondaryCount $secondary.Count -SecondaryWidth $width -SecondaryHeight $height -ExistingNexoraState $existing -DefenderState $defender
