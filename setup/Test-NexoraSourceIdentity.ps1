[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('nexora-source-identity-' + [guid]::NewGuid().ToString('N'))
$repo = Join-Path $fixture 'git'
$event = Join-Path $fixture 'event.json'
$probe = Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1'
$names = @('GITHUB_ACTIONS','GITHUB_EVENT_NAME','GITHUB_EVENT_PATH','GITHUB_SHA','RUNNER_ENVIRONMENT')
$prior = @{}
foreach ($name in $names) { $prior[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }

function Git-Fixture([string[]]$Arguments) {
    $out = & git -C $repo @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Fixture git failed: $($Arguments -join ' ')" }
    return ($out -join "`n").Trim()
}

function Must-Fail([string]$Expected) {
    try { & $probe -RepositoryRoot $repo | Out-Null }
    catch {
        if ($_.Exception.Message.Contains($Expected)) { return }
        throw
    }
    throw "Invalid source accepted: expected '$Expected'."
}

function Assert-Fixture([bool]$Value, [string]$Case) {
    if (!$Value) { throw "Invalid provenance outcome: $Case" }
}

try {
    New-Item -ItemType Directory -Path $repo -Force | Out-Null
    Git-Fixture @('init','--initial-branch=main') | Out-Null
    Git-Fixture @('config','user.email','qa@example.invalid') | Out-Null
    Git-Fixture @('config','user.name','Nexora source QA') | Out-Null
    Set-Content -LiteralPath (Join-Path $repo 'baseline') -Value 'fixture'
    Git-Fixture @('add','--all') | Out-Null
    Git-Fixture @('commit','-m','baseline') | Out-Null
    $baseline = Git-Fixture @('rev-parse','HEAD')
    Git-Fixture @('switch','--create','topic') | Out-Null
    Set-Content -LiteralPath (Join-Path $repo 'topic') -Value 'fixture'
    Git-Fixture @('add','--all') | Out-Null
    Git-Fixture @('commit','-m','source') | Out-Null
    $headId = Git-Fixture @('rev-parse','HEAD')
    $env:GITHUB_ACTIONS = 'false'
    $direct = & $probe -RepositoryRoot $repo
    Assert-Fixture ($direct.sourceCommit -ceq $headId -and $direct.treesEquivalent) 'direct clean checkout'
    Git-Fixture @('switch','main') | Out-Null
    Git-Fixture @('merge','--no-ff','--no-edit','topic') | Out-Null
    $env:GITHUB_ACTIONS = 'true'
    $env:GITHUB_EVENT_NAME = 'pull_request'
    $env:GITHUB_SHA = Git-Fixture @('rev-parse','HEAD')
    $env:GITHUB_EVENT_PATH = $event
    @{pull_request = @{head = @{sha = $headId}}} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $event
    $equiv = & $probe -RepositoryRoot $repo
    Assert-Fixture ($equiv.sourceTreeVerifiedByCheckout -and $equiv.treesEquivalent -and
        $equiv.sourceRelationship -ceq 'pr-merge-second-parent') 'clean equivalent PR merge'
    $shallowRepo = Join-Path $fixture 'depth-one'
    & git clone --quiet --no-local --depth=1 --branch=main -- $repo $shallowRepo
    if ($LASTEXITCODE -ne 0) { throw 'Fixture shallow clone failed.' }
    $shallowProof = & $probe -RepositoryRoot $shallowRepo
    Assert-Fixture ($shallowProof.sourceTreeVerifiedByCheckout -and $shallowProof.treesEquivalent -and
        $shallowProof.testedCommit -ceq $env:GITHUB_SHA) 'depth-one merge with independently fetched parent object'
    Set-Content -LiteralPath (Join-Path $repo 'topic') -Value 'edited'
    Must-Fail 'clean tracked worktree'
    Git-Fixture @('restore','topic') | Out-Null
    @{pull_request = @{head = @{sha = $baseline}}} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $event
    Must-Fail 'second parent'
    @{pull_request = @{head = @{sha = $headId}}} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $event
    Git-Fixture @('switch','--create','different-base',$baseline) | Out-Null
    Set-Content -LiteralPath (Join-Path $repo 'unrelated') -Value 'other base'
    Git-Fixture @('add','--all') | Out-Null
    Git-Fixture @('commit','-m','base diverged') | Out-Null
    Git-Fixture @('merge','--no-ff','--no-edit','topic') | Out-Null
    $env:GITHUB_SHA = Git-Fixture @('rev-parse','HEAD')
    $different = & $probe -RepositoryRoot $repo
    Assert-Fixture ($different.sourceTreeVerifiedByCheckout -and !$different.treesEquivalent -and
        $different.sourceTree -cne $different.testedTree) 'different tree accurately labeled'
    $env:GITHUB_SHA = $baseline
    Must-Fail 'do not agree'
    Write-Output 'Source provenance: 7 isolated Git cases passed.'
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $prior[$name], 'Process') }
    if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Recurse -Force }
}
