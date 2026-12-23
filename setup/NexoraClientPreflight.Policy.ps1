Set-StrictMode -Version Latest

function Test-NexoraClientPreflightFacts {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$InstallationType,
        [Parameter(Mandatory)][int]$Build,
        [Parameter(Mandatory)][string]$Architecture,
        [Parameter(Mandatory)][bool]$Interactive,
        [Parameter(Mandatory)][bool]$RemoteSession,
        [Parameter(Mandatory)][int]$SecondaryCount,
        [Parameter(Mandatory)][int]$SecondaryWidth,
        [Parameter(Mandatory)][int]$SecondaryHeight,
        [Parameter(Mandatory)][bool]$ExistingNexoraState,
        [Parameter(Mandatory)][ValidateSet('enabled','disabled','unknown')][string]$DefenderState
    )
    $reasons = [Collections.Generic.List[string]]::new()
    if ($InstallationType -cne 'Client' -or $Build -ne 19045 -or $Architecture -cne 'X64') {
        $reasons.Add('requires-windows-10-19045-x64-client')
    }
    if (!$Interactive -or $RemoteSession) { $reasons.Add('requires-local-interactive-session') }
    if ($SecondaryCount -ne 1 -or $SecondaryWidth -lt 680 -or $SecondaryHeight -lt 620) {
        $reasons.Add('requires-exactly-one-suitable-secondary-monitor')
    }
    if ($ExistingNexoraState) { $reasons.Add('another-install-or-profile-is-present') }
    if ($DefenderState -cne 'enabled') { $reasons.Add('defender-readiness-not-confirmed') }
    [pscustomobject][ordered]@{
        result = if ($reasons.Count -eq 0) { 'preflight-eligible' } else { 'preflight-stop' }
        blockers = $reasons.ToArray()
        actualInstallerVerified = $false
        actualScanCompleted = $false
        acceptanceExecuted = $false
    }
}
