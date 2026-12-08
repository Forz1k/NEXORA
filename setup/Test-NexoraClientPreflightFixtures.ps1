Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'NexoraClientPreflight.Policy.ps1')
$facts = @{
    InstallationType = 'Client'; Build = 19045; Architecture = 'X64'
    Interactive = $true; RemoteSession = $false
    SecondaryCount = 1; SecondaryWidth = 1600; SecondaryHeight = 900
    ExistingNexoraState = $false; DefenderState = 'enabled'
}
$result = Test-NexoraClientPreflightFacts @facts
if ($result.result -ne 'preflight-eligible' -or $result.actualScanCompleted -or
    $result.actualInstallerVerified -or $result.acceptanceExecuted) {
    throw 'Preflight must not claim scanning, installer verification or acceptance.'
}
foreach ($fixture in @(
    @{ Key = 'InstallationType'; Value = 'Server'; Reason = 'requires-windows-10-19045-x64-client' },
    @{ Key = 'RemoteSession'; Value = $true; Reason = 'requires-local-interactive-session' },
    @{ Key = 'SecondaryCount'; Value = 2; Reason = 'requires-exactly-one-suitable-secondary-monitor' },
    @{ Key = 'SecondaryHeight'; Value = 600; Reason = 'requires-exactly-one-suitable-secondary-monitor' },
    @{ Key = 'ExistingNexoraState'; Value = $true; Reason = 'another-install-or-profile-is-present' },
    @{ Key = 'DefenderState'; Value = 'unknown'; Reason = 'defender-readiness-not-confirmed' }
)) {
    $changed = $facts.Clone()
    $changed[$fixture.Key] = $fixture.Value
    $result = Test-NexoraClientPreflightFacts @changed
    if ($result.result -ne 'preflight-stop' -or $fixture.Reason -cnotin $result.blockers) {
        throw 'Preflight permitted an unsupported or unconfirmed environment.'
    }
}
Write-Host 'Client preflight fixtures passed; no physical environment was queried.'
