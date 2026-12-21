[CmdletBinding()]
param([string]$OutputPath)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'NexoraPrivateProfileCheckpoint.ps1')
$root=Join-Path ([IO.Path]::GetTempPath()) ('nexora-private-profile-fixture-'+[guid]::NewGuid().ToString('N'))
function Must-Decline([scriptblock]$action){$declined=$false;try {& $action}catch {$declined=$true};if (!$declined){throw 'Expected refusal did not occur.'}}
[void](New-Item -ItemType Directory -Path $root)
$active=Join-Path $root 'NEXORA'
[void](New-Item -ItemType Directory -Path $active)
$layout=Join-Path $active 'desktop-widgets-v1.json'
$old='[{"Kind":"clock","Display":"synthetic-QHD","X":18,"Y":26,"Scale":125,"Locked":true}]'
$new='[{"Kind":"clock","Display":"synthetic-QHD","X":18,"Y":26,"Scale":125,"Locked":true,"Slot":1,"Panel":2,"Font":1},{"Kind":"clock","Display":"synthetic-QHD","X":45,"Y":50,"Scale":100,"Locked":false,"Slot":2}]'
[IO.File]::WriteAllText($layout,$old)
$oldMap=Get-RcProfileDigests $active
$saved=Join-Path $root 'old-checkpoint';$keep=Join-Path $root 'retained-new-profile'
Save-RcProfileCheckpoint $active $saved $oldMap
Must-Decline {Save-RcProfileCheckpoint $active $saved $oldMap}
[IO.File]::WriteAllText($layout,$new)
$modernMap=Get-RcProfileDigests $active
Must-Decline {Restore-RcFixtureWithoutLoss $active (Join-Path $root 'absent') $keep $oldMap $modernMap}
[IO.File]::AppendAllText($layout,' ')
Must-Decline {Restore-RcFixtureWithoutLoss $active $saved $keep $oldMap $modernMap}
[IO.File]::WriteAllText($layout,$new)
[IO.File]::WriteAllText((Join-Path $active 'unrecognized-profile-file'),'preserve')
Must-Decline {Restore-RcFixtureWithoutLoss $active $saved $keep $oldMap $modernMap}
[IO.File]::Delete((Join-Path $active 'unrecognized-profile-file'))
[IO.File]::AppendAllText((Join-Path $saved 'desktop-widgets-v1.json'),'broken')
Must-Decline {Restore-RcFixtureWithoutLoss $active $saved $keep $oldMap $modernMap}
[IO.File]::WriteAllText((Join-Path $saved 'desktop-widgets-v1.json'),$old)
Restore-RcFixtureWithoutLoss $active $saved $keep $oldMap $modernMap
Must-Decline {Restore-RcFixtureWithoutLoss $active $saved $keep $oldMap $oldMap}
if ([IO.File]::ReadAllText($layout) -cne $old -or [IO.File]::ReadAllText((Join-Path $keep 'desktop-widgets-v1.json')) -cne $new){throw 'Modern or legacy bytes were not retained.'}
$result=[ordered]@{schema='nexora.disposable-profile.checkpoint.v1';hostOS=[Environment]::OSVersion.ToString();powerShell=$PSVersionTable.PSVersion.ToString();unitTests=@('snapshot','snapshot-collision','missing-original','independent-edit','unknown-file','corrupt-original','restore-and-retain-modern','second-restore-collision');count=8;result='AUTOMATED_QA_PASSED';scope='byte-exact synthetic profile checkpoint and restore only';installedUpdate=$false;physicalAcceptance=$false}
$json=$result|ConvertTo-Json -Depth 4
if ($OutputPath){if(Test-Path -LiteralPath $OutputPath){throw 'Output already exists.'};[IO.File]::WriteAllText([IO.Path]::GetFullPath($OutputPath),$json)}
$json
