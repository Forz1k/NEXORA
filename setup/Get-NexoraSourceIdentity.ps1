[CmdletBinding()]
param([Parameter(Mandatory)][string]$RepositoryRoot)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Invoke-SourceGit {
    param([Parameter(Mandatory)][string[]]$Arguments)
    $result = & git -C $RepositoryRoot @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git could not establish build source identity: $($Arguments -join ' ')." }
    return ($result -join "`n").Trim()
}

function Get-GitId {
    param([Parameter(Mandatory)][string]$Revision)
    $objectId = Invoke-SourceGit @('rev-parse', '--verify', $Revision)
    if ($objectId -cnotmatch '^[a-f0-9]{40}$') { throw 'Invalid Git object identifier.' }
    return $objectId
}

$testedCommit = Get-GitId 'HEAD^{commit}'
$testedTree = Get-GitId 'HEAD^{tree}'
$sourceCommit = $testedCommit
$relationship = 'direct-checkout'
$tracked = Invoke-SourceGit @('status', '--porcelain=v1', '--untracked-files=no')
# Prevent a locally edited set of tracked source from passing as a commit tree.
if ($tracked) { throw 'The verified build requires a clean tracked worktree.' }
if ($env:GITHUB_ACTIONS -eq 'true') {
    if ($env:GITHUB_SHA -cne $testedCommit) { throw 'Checkout and GitHub event tested commit do not agree.' }
    if ($env:GITHUB_EVENT_NAME -eq 'pull_request') {
        $event = Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw | ConvertFrom-Json
        $sourceCommit = [string]$event.pull_request.head.sha
        if ($sourceCommit -cnotmatch '^[a-f0-9]{40}$') { throw 'Invalid pull request head identifier.' }
        if ($sourceCommit -cne $testedCommit) {
            # A depth-1 checkout still carries the literal parent IDs in the
            # commit object; rev-parse HEAD^2 cannot traverse that shallow boundary.
            $header = ((Invoke-SourceGit @('cat-file','commit',$testedCommit)) -split '\r?\n\r?\n', 2)[0]
            $parents = @($header -split '\r?\n' | Where-Object { $_ -cmatch '^parent [a-f0-9]{40}$' })
            if ($parents.Count -ne 2 -or $parents[1].Substring(7) -cne $sourceCommit) {
                throw 'The tested PR merge commit does not name this source head as its second parent.'
            }
            & git -C $RepositoryRoot cat-file -e "${sourceCommit}^{commit}" 2>$null
            if ($LASTEXITCODE -ne 0) {
                Invoke-SourceGit @('fetch','--no-tags','--depth=1','origin',$sourceCommit) | Out-Null
            }
            $relationship = 'pr-merge-second-parent'
        }
    }
}
$sourceTree = Get-GitId "${sourceCommit}^{tree}"
[ordered]@{
    schemaVersion = 2
    sourceCommit = $sourceCommit
    sourceTree = $sourceTree
    testedCommit = $testedCommit
    testedTree = $testedTree
    sourceRelationship = $relationship
    sourceTreeVerifiedByCheckout = $true
    treesEquivalent = ($sourceTree -ceq $testedTree)
    environment = if ($env:RUNNER_ENVIRONMENT -eq 'github-hosted') { 'github-hosted-windows' } else { 'local' }
    physicalAcceptance = $false
}
