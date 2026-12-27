Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'NexoraIntegratedProcessExit.ps1')
$owned=[pscustomobject]@{status='EXITED';exitSignaled=$true;processId=124;processCreatedFileTime='134000000000000001'}
function Observation([int]$id=124,[string]$name='Nexora',[string]$time='134000000000000001',[string]$path='EXACT_PAYLOAD_STUDIO',[Nullable[bool]]$signaled=$true){
 [pscustomobject]@{pid=$id;name=$name;creationFileTime=$time;pathScope=$path;signaled=$signaled}
}
if(!(Test-NexoraIntegratedRetiredProcess (Observation) $owned)){throw 'Exact known retired process was denied.'}
if(!(Test-NexoraIntegratedRetiredProcess (Observation -path UNAVAILABLE) $owned)){throw 'Image unloaded after exact signaled generation was denied.'}
foreach($bad in @((Observation -id 125),(Observation -name notepad),(Observation -time '134000000000000002'),
 (Observation -time ''),(Observation -path OTHER),(Observation -signaled $false),(Observation -signaled $null),(Observation -name unavailable))){
 if(Test-NexoraIntegratedRetiredProcess $bad $owned){throw 'Unknown, live or different process received a grace period.'}
}
$owned.exitSignaled=$false
if(Test-NexoraIntegratedRetiredProcess (Observation) $owned){throw 'Unsignaled prior exit was accepted.'}
$owned.exitSignaled=$true
if(Test-NexoraIntegratedRetiredProcess (Observation) $null){throw 'Preflight process was accepted.'}
'NEXORA_INTEGRATED_EXIT_TEST=12/12;exact_signaled_generation;no_process_started'
