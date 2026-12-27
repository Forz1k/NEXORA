[CmdletBinding()]
param([Parameter(Mandatory)][string]$PayloadDirectory,
 [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$HostSha256,
 [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$ConnectSha256)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# Exact normal binary anchor-only diagnostic. No listener, TLS, Host start,
# sampling, owner/device grant, existing profile or installer operation.
if(!$IsWindows -or ![Environment]::Is64BitProcess -or $env:GITHUB_ACTIONS -cne 'true' -or
 $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or
 $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_EVENT_NAME -cne 'push' -or
 $env:GITHUB_REF -cnotin @('refs/heads/feature/nexora-connect-normal-monitor','refs/heads/integration/intelligent-desktop-v61','refs/heads/integration/intelligent-desktop-rc','refs/heads/feature/nexora-integrated-app-local','refs/heads/integration/intelligent-desktop-v59')){throw 'Exact isolated hosted direct push required.'}
$event=Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw|ConvertFrom-Json
if($event.repository.full_name -cne $env:GITHUB_REPOSITORY -or $event.ref -cne $env:GITHUB_REF -or $event.after -cne $env:GITHUB_SHA -or $event.deleted -ne $false){throw 'Wrong source event.'}
$source=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot (Split-Path -Parent $PSScriptRoot)
if($source.sourceCommit -cne $env:GITHUB_SHA -or $source.sourceRelationship -cne 'direct-checkout' -or !$source.treesEquivalent){throw 'Exact source required.'}
. (Join-Path $PSScriptRoot 'native-pilot-bench/Invoke-NexoraQaChild.ps1')
. (Join-Path $PSScriptRoot 'NexoraIntegratedPackageInventory.ps1')
. (Join-Path $PSScriptRoot 'NexoraIntegratedProcessExit.ps1')
$runner=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($env:RUNNER_TEMP))
$payload=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($PayloadDirectory))
$scratch=Split-Path -Parent $payload
if((Split-Path -Leaf $payload) -cne 'payload' -or (Split-Path -Parent $scratch) -cne $runner -or
 (Split-Path -Leaf $scratch) -cnotmatch '^nexora-connect-package-[0-9a-f]{32}$'){throw 'Only producer-owned fixed package may be inspected.'}
$actual=Get-NexoraIntegratedInventory $payload
if($actual.files['native-runtime/nexora-host.exe'].sha256 -cne $HostSha256 -or $actual.files['connect/Nexora.Connect.exe'].sha256 -cne $ConnectSha256){throw 'Original exact Host/Connect anchor mismatch.'}
$connectExe=Join-Path $payload 'connect/Nexora.Connect.exe'
$hostExecutable=Join-Path $payload 'native-runtime/nexora-host.exe'
$checks=[Collections.Generic.List[object]]::new()
function RequireNoProduct($completed=$null,[string]$exactExe=''){
 $clock=[Diagnostics.Stopwatch]::StartNew()
 do{
  $processes=@(Get-Process -Name Nexora,nexora-host,Nexora.Connect -ErrorAction SilentlyContinue)
  if(!$processes.Count){return}
  try{
   if($null -eq $completed -or $processes.Count -ne 1){throw 'Unexpected product process; no broad termination.'}
   $o=Get-NexoraIntegratedProcessObservation $processes[0] $exactExe
   if($completed.status -cne 'EXITED' -or $completed.exitSignaled -ne $true -or $completed.processId -ne $o.pid -or
      $completed.processCreatedFileTime -cne $o.creationFileTime -or $o.name -ine 'Nexora.Connect' -or $o.signaled -ne $true -or
      $o.pathScope -cnotin @('EXACT_PAYLOAD_STUDIO','UNAVAILABLE')){throw 'Unexpected non-retired Connect generation.'}
  }finally{foreach($p in $processes){$p.Dispose()}}
  if($clock.ElapsedMilliseconds -ge 2000){throw 'Exact signaled Connect still enumerated.'}
  Start-Sleep -Milliseconds 50
 }while($true)
}
function Probe([string]$name,[string]$exe,[bool]$accepted) {
 RequireNoProduct
 if((Get-NexoraQaSha256 $exe) -cne $ConnectSha256){throw 'Normal diagnostic executable changed.'}
 $r=Invoke-NexoraQaChild -File $exe -Arguments @('--qa-normal-shared-monitor-anchor') -TimeoutMilliseconds 20000 -MaximumCharacters 1024 -CaptureProcessIdentity -RequireSignaledExit
 $expected=if($accepted){'NORMAL_SHARED_MONITOR_ANCHOR_VERIFIED;fixed_sibling;no_listener;no_sampling'}else{'NORMAL_SHARED_MONITOR_ANCHOR_REJECTED;no_listener'}
 if($r.status -cne 'EXITED' -or $r.exitSignaled -ne $true -or $r.exitCode -ne $(if($accepted){0}else{3}) -or
  $r.stdout.Trim() -cne $expected -or $r.stderr.Trim().Length -ne 0 -or $r.processId -le 0 -or
  $r.processCreatedFileTime -cnotmatch '^[1-9][0-9]{1,18}$'){throw "Exact normal diagnostic case failed: $name."}
 RequireNoProduct $r $exe
 $checks.Add([ordered]@{name=$name;accepted=$accepted;pid=$r.processId;creationFileTime=$r.processCreatedFileTime;exit=$r.exitCode;signaled=$r.exitSignaled})
}
Probe 'actual_normal_exact_original_sibling_anchor' $connectExe $true
# Same exact normal binary, but no Studio-owned child job/parent.
# Direct execution can prove the fixed anchor only, never owner authority.
$direct=Invoke-NexoraQaChild -File $connectExe -Arguments @('--qa-normal-shared-parent-fence') -TimeoutMilliseconds 20000 -MaximumCharacters 1024 -CaptureProcessIdentity -RequireSignaledExit
if($direct.status -cne 'EXITED' -or $direct.exitSignaled -ne $true -or $direct.exitCode -cnotin @(21,25,26,29,34,35,36,37,38,40,41) -or
  $direct.stdout.Trim() -cne ('NORMAL_SHARED_MONITOR_PARENT_REJECTED;reason='+$direct.exitCode+';no_listener') -or $direct.stderr.Trim().Length -ne 0){throw 'Direct normal parent fence not denied.'}
RequireNoProduct $direct $connectExe
# Negative diagnostics operate only on one newly created disposable COPY.
# Do not modify the original package or execute the changed Host.
$negative=Join-Path $runner ('nexora-connect-monitor-proof-'+[Guid]::NewGuid().ToString('N'))
if(Test-Path -LiteralPath $negative){throw 'Fresh negative fixture required.'}
[void](New-Item -ItemType Directory -Path $negative)
try{
 $copyPayload=Join-Path $negative 'payload';[void](New-Item -ItemType Directory -Path $copyPayload)
 Copy-Item -LiteralPath (Join-Path $payload 'connect') -Destination (Join-Path $copyPayload 'connect') -Recurse
 Copy-Item -LiteralPath (Join-Path $payload 'native-runtime') -Destination (Join-Path $copyPayload 'native-runtime') -Recurse
 Assert-NexoraIntegratedInventory (Get-NexoraIntegratedInventory (Join-Path $payload 'connect')) (Get-NexoraIntegratedInventory (Join-Path $copyPayload 'connect'))
 Assert-NexoraIntegratedInventory (Get-NexoraIntegratedInventory (Join-Path $payload 'native-runtime')) (Get-NexoraIntegratedInventory (Join-Path $copyPayload 'native-runtime'))
 $normal=Join-Path $copyPayload 'connect/Nexora.Connect.exe';$hostCopy=Join-Path $copyPayload 'native-runtime/nexora-host.exe'
 if((Get-NexoraQaSha256 $hostCopy) -cne $HostSha256){throw 'Owned negative Host copy differs.'}
 Probe 'exact_normal_copied_sibling_anchor' $normal $true
 $absent=Join-Path $copyPayload 'native-runtime/owned-host-absent.bin'
 [IO.File]::Move($hostCopy,$absent)
 try{Probe 'exact_normal_missing_sibling_denied' $normal $false}
 finally{[IO.File]::Move($absent,$hostCopy)}
 # The changed binary never starts and only the disposable copy is written.
 $changed=[IO.File]::Open($hostCopy,[IO.FileMode]::Append,[IO.FileAccess]::Write,[IO.FileShare]::None)
 try{$changed.WriteByte(0);$changed.Flush($true)}finally{$changed.Dispose()}
 if((Get-NexoraQaSha256 $hostCopy) -ceq $HostSha256){throw 'Negative digest did not change.'}
 Probe 'exact_normal_wrong_sibling_digest_denied' $normal $false
 [IO.File]::Delete($hostCopy);[IO.File]::Copy($hostExecutable,$hostCopy,$false)
 if((Get-NexoraQaSha256 $hostCopy) -cne $HostSha256){throw 'Negative copy restoration failed.'}
 $old=Join-Path $copyPayload 'connect';$moved=Join-Path $copyPayload 'relocated'
 [IO.Directory]::Move($old,$moved)
 Probe 'exact_normal_relocated_connect_denied' (Join-Path $moved 'Nexora.Connect.exe') $false
 [IO.Directory]::Move($moved,$old)
 Probe 'exact_normal_restored_copy_anchor' $normal $true
}finally{
 RequireNoProduct
 # Bound and deny redirections before cleaning this exact generated folder.
 $null=Get-NexoraIntegratedInventory $negative
 [IO.Directory]::Delete($negative,$true)
 if(Test-Path -LiteralPath $negative){throw 'Owned negative fixture remains.'}
}
Assert-NexoraIntegratedInventory $actual (Get-NexoraIntegratedInventory $payload)
$receipt=[ordered]@{schema='nexora.connect-normal-anchor.v1';commit=$source.sourceCommit;tree=$source.sourceTree;hostSha256=$HostSha256;connectSha256=$ConnectSha256;
 actualNormalExe=$true;fixedSibling=$true;listener=$false;sampling=$false;deviceGrant=$false;ownerSetup=$false;physical=$false;negativeCopyCleaned=$true;directParentFenceDenied=$true;directParentFenceDenialCode=$direct.exitCode;
 checks=$checks.ToArray()}
Write-Output ('NEXORA_NORMAL_SHARED_MONITOR_PROOF='+($receipt|ConvertTo-Json -Depth 5 -Compress))
