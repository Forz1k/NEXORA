# Pure event-shape tests: no installer, build, registry or Windows mutation.
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'NexoraPrivateInstallerEvent.ps1')
$sha='a'*40
$push=[pscustomobject]@{repository=[pscustomobject]@{full_name='Forz1k/NEXORA';private=$true};ref='refs/heads/feature/v22-installer-validation';after=$sha;deleted=$false}
$pr=[pscustomobject]@{repository=[pscustomobject]@{full_name='Forz1k/NEXORA';private=$true};number=41;pull_request=[pscustomobject]@{head=[pscustomobject]@{ref='feature/v18-product-runtime';repo=[pscustomobject]@{full_name='Forz1k/NEXORA'}};base=[pscustomobject]@{repo=[pscustomobject]@{full_name='Forz1k/NEXORA'}}}}
function Check([bool]$ok,[string]$name){if(!$ok){throw "Private installer event fixture: $name"}}
Check (Test-NexoraPrivateInstallerEventShape $push 'push' $push.ref $sha) 'existing private direct push'
Check (Test-NexoraPrivateInstallerEventShape $pr 'pull_request' 'refs/pull/41/merge' $sha) 'existing private same-origin PR'
$push.repository.private=$false;Check (!(Test-NexoraPrivateInstallerEventShape $push 'push' $push.ref $sha)) 'public push refused';$push.repository.private=$true
$pr.repository.private=$false;Check (!(Test-NexoraPrivateInstallerEventShape $pr 'pull_request' 'refs/pull/41/merge' $sha)) 'public PR refused';$pr.repository.private=$true
$push.ref='refs/heads/integration/intelligent-desktop-v59';Check (!(Test-NexoraPrivateInstallerEventShape $push 'push' $push.ref $sha)) 'integrated disposable lane refused';$push.ref='refs/heads/feature/v22-installer-validation'
Check (!(Test-NexoraPrivateInstallerEventShape $push 'push' $push.ref ('b'*40))) 'wrong source SHA refused'
$push.deleted=$true;Check (!(Test-NexoraPrivateInstallerEventShape $push 'push' $push.ref $sha)) 'deleted branch refused';$push.deleted=$false
$pr.pull_request.head.repo.full_name='other/NEXORA';Check (!(Test-NexoraPrivateInstallerEventShape $pr 'pull_request' 'refs/pull/41/merge' $sha)) 'fork refused';$pr.pull_request.head.repo.full_name='Forz1k/NEXORA'
Check (!(Test-NexoraPrivateInstallerEventShape $pr 'pull_request_target' 'refs/pull/41/merge' $sha)) 'external event refused'
Check (!(Test-NexoraPrivateInstallerEventShape ([pscustomobject]@{}) 'push' $push.ref $sha)) 'missing event schema refused'
$push.repository.private='true';Check (!(Test-NexoraPrivateInstallerEventShape $push 'push' $push.ref $sha)) 'non-boolean private refused';$push.repository.private=$true
$push.deleted='false';Check (!(Test-NexoraPrivateInstallerEventShape $push 'push' $push.ref $sha)) 'non-boolean deleted refused'
$push.deleted=$false
$push.ref='refs/heads/feature/island2-private-installer'
Check (Test-NexoraPrivateInstallerEventShape $push 'push' $push.ref $sha) 'exact private Island branch'
$push.repository.private=$false;Check (!(Test-NexoraPrivateInstallerEventShape $push 'push' $push.ref $sha)) 'public Island refused';$push.repository.private=$true
Check (!(Test-NexoraPrivateInstallerEventShape $push 'push' 'refs/heads/feature/island2-private-installer-other' $sha)) 'similar branch refused'
Write-Output 'NEXORA_PRIVATE_INSTALLER_EVENT_TEST=15/15;pure_event_shapes;no_installer'
