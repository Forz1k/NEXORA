[CmdletBinding()]
param([Parameter(Mandatory)][string]$PayloadDirectory,[Parameter(Mandatory)][string]$EvidenceDirectory,
 [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$SourceCommit,
 [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$SourceTree,
 [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$ManifestSha256,
 [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$StudioExeSha256,
 [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{64}$')][string]$StudioAssemblySha256)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# No package producer, arbitrary executable/command or real desktop action.
# Only the one exact newly built normal app-local payload in the same direct
# hosted job, with closed existing owned QA entry points and synthetic profiles.
if(!$IsWindows -or ![Environment]::Is64BitProcess -or $env:GITHUB_ACTIONS -cne 'true' -or
 $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or
 $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_EVENT_NAME -cne 'push' -or
 $env:GITHUB_REF -cnotin @('refs/heads/feature/nexora-integrated-app-local','refs/heads/integration/intelligent-desktop-v59','refs/heads/integration/intelligent-desktop-v61','refs/heads/integration/intelligent-desktop-rc','refs/heads/feature/nexora-connect-normal-monitor')){throw 'Exact isolated integrated hosted push required.'}
$event=Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw|ConvertFrom-Json
if($event.repository.full_name -cne $env:GITHUB_REPOSITORY -or $event.ref -cne $env:GITHUB_REF -or $event.after -cne $env:GITHUB_SHA -or $event.deleted -ne $false){throw 'Wrong source event.'}
$root=Split-Path -Parent $PSScriptRoot
$identity=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $root
if($identity.sourceCommit -cne $SourceCommit -or $identity.testedCommit -cne $env:GITHUB_SHA -or $identity.sourceCommit -cne $env:GITHUB_SHA -or
 $identity.sourceTree -cne $SourceTree -or $identity.testedTree -cne $SourceTree -or $identity.sourceRelationship -cne 'direct-checkout' -or
 $identity.treesEquivalent -ne $true -or $identity.sourceTreeVerifiedByCheckout -ne $true){throw 'Exact integrated source required.'}
. (Join-Path $PSScriptRoot 'native-pilot-bench/Invoke-NexoraQaChild.ps1')
. (Join-Path $PSScriptRoot 'NexoraPrivateInstallerEvent.ps1')
. (Join-Path $PSScriptRoot 'NexoraIntegratedProcessExit.ps1')
$runner=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($env:RUNNER_TEMP))
$temp=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))
$payload=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($PayloadDirectory))
$scratch=Split-Path -Parent $payload
$evidence=[IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($EvidenceDirectory))
if((Split-Path -Leaf $payload) -cne 'payload' -or (Split-Path -Parent $scratch) -ine $runner -or
 (Split-Path -Leaf $scratch) -cnotmatch '^nexora-connect-package-[0-9a-f]{32}$' -or
 $evidence -ine (Join-Path $scratch 'evidence')){throw 'Only producer-owned fixed package/evidence directories may be used.'}
function RequirePlain([string]$path){
 if(![IO.Path]::IsPathFullyQualified($path) -or $path.StartsWith('\\')){throw 'Fixed local directory required.'}
 $drive=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($path))
 if($drive.DriveType -ne [IO.DriveType]::Fixed -or $drive.DriveFormat -cne 'NTFS'){throw 'Fixed NTFS required.'}
 for($p=[IO.DirectoryInfo]::new($path);$null -ne $p;$p=$p.Parent){
  if(!$p.Exists -or ($p.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Missing or redirected fixture ancestor.'}
 }
}
function RequireFile([string]$path,[long]$maximum=33554432){
 RequirePlain (Split-Path -Parent $path)
 if(!(Test-Path -LiteralPath $path -PathType Leaf)){throw 'Missing owned fixture leaf.'}
 $item=Get-Item -LiteralPath $path -Force
 if(($item.Attributes -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Offline -bor [IO.FileAttributes]::Device)) -or
  $item.Length -le 0 -or $item.Length -gt $maximum){throw 'Unexpected owned file identity or bound.'}
}
$exe=Join-Path $payload 'Nexora.exe'
function RequireNoWorker([string]$phase='preflight',$completed=$null){
 # No blanket wait/retry for other processes. If the OS briefly still lists
 # the same exact signaled generation, dispose enumeration handles and
 # require an empty list in a bounded window. Do not send any termination.
 $settle=[Diagnostics.Stopwatch]::StartNew()
 $observed=$false
 do{
  $remaining=@(Get-Process -Name Nexora,nexora-host,Nexora.Connect,notepad -ErrorAction SilentlyContinue)
  if(!$remaining.Count){break}
  try{
   if($remaining.Count -gt 16){throw 'Unexpected product process enumeration bound.'}
   $observations=@(foreach($p in $remaining){Get-NexoraIntegratedProcessObservation $p $exe})
   Write-Host ('INTEGRATED_PROCESS_OBSERVATION='+([ordered]@{phase=$phase;completedPid=$(if($null -ne $completed){$completed.processId});completedGeneration=$(if($null -ne $completed){$completed.processCreatedFileTime});remaining=$observations}|ConvertTo-Json -Compress -Depth 4))
   if($remaining.Count -ne 1 -or !(Test-NexoraIntegratedRetiredProcess $observations[0] $completed)){
    throw 'Unexpected remaining product/Notepad process; no broad termination.'
   }
   $observed=$true
  }finally{foreach($p in $remaining){$p.Dispose()}}
  if($settle.ElapsedMilliseconds -ge 2000){throw 'Exact retired Studio still enumerated after bounded settle.'}
  Start-Sleep -Milliseconds 50
 }while($true)
 if($observed){Write-Host ('INTEGRATED_EXACT_RETIRED_PROCESS_SETTLED='+([ordered]@{phase=$phase;pid=$completed.processId;creationFileTime=$completed.processCreatedFileTime;elapsedMs=$settle.ElapsedMilliseconds}|ConvertTo-Json -Compress))}
 foreach($pattern in @('NEXORA-native-fixture-*','NEXORA-v19-observed-*')){
  if(@(Get-ChildItem -LiteralPath $temp -Directory -Force -Filter $pattern).Count){throw 'Existing or remaining exact native QA scratch.'}
 }
}
RequirePlain $runner;RequirePlain $temp;RequirePlain $payload;RequirePlain $evidence;RequireNoWorker
function RequireAnchor {
 foreach($leaf in @('Nexora.exe','Nexora.dll','nexora-app-local.sha256','native-runtime/nexora-host.exe','native-pilot/nexora_native_ffi.dll','connect/Nexora.Connect.exe','hostfxr.dll','coreclr.dll')){
  RequireFile (Join-Path $payload $leaf) (64MB)
 }
 if((Get-NexoraQaSha256 $exe) -cne $StudioExeSha256 -or (Get-NexoraQaSha256 (Join-Path $payload 'Nexora.dll')) -cne $StudioAssemblySha256 -or
  (Get-NexoraQaSha256 (Join-Path $payload 'nexora-app-local.sha256')) -cne $ManifestSha256){throw 'Package anchor bytes changed.'}
}
RequireAnchor
# Assert the private installer guard actually refuses this integrated lane
# before any installer build or installation, even on a private-origin event.
$privateRefused=$false
try{Assert-NexoraPrivateInstallerEvent}catch{$privateRefused=$true}
if(!$privateRefused){throw 'Integrated package lane must never authorize the private installer.'}
$native=[Collections.Generic.List[object]]::new()
$studio=[Collections.Generic.List[object]]::new()
function Native([string]$name,[string[]]$argv,[int]$exit,[int]$timeout,[string[]]$required=@(),[string]$errorText=''){
 RequireAnchor;RequireNoWorker ("before_"+$name)
 $r=Invoke-NexoraQaChild -File $exe -Arguments $argv -TimeoutMilliseconds $timeout -MaximumCharacters 65536 -CaptureProcessIdentity -RequireSignaledExit
 Write-Host ('INTEGRATED_NATIVE_EXIT='+([ordered]@{name=$name;status=$r.status;pid=$r.processId;creationFileTime=$r.processCreatedFileTime;exit=$r.exitCode;exitSignaled=$r.exitSignaled}|ConvertTo-Json -Compress))
 $out=([string]$r.stdout).Trim();$err=([string]$r.stderr).Trim();$lines=@($out -split '\r?\n')
 if($r.status -cne 'EXITED' -or $r.exitSignaled -ne $true -or $r.exitCode -ne $exit -or $r.processId -le 0 -or
  $r.processCreatedFileTime -cnotmatch '^[1-9][0-9]{1,18}$' -or $err -cne $errorText){
  Write-Host "Integrated native fixture $name stdout: $out";Write-Host "stderr: $err";throw "Unexpected exact native $name outcome."
 }
 foreach($line in $required){if($lines -cnotcontains $line){throw "Missing exact native proof for $name."}}
 if($exit -ne 0 -and $out.Length){throw 'Denied fixture returned positive evidence.'}
 RequireNoWorker ("after_"+$name) $r
 $native.Add([ordered]@{name=$name;pid=$r.processId;creationFileTime=$r.processCreatedFileTime;exit=$r.exitCode;exitSignaled=$r.exitSignaled;elapsedMs=$r.elapsedMilliseconds;stdout=$out;stderr=$err})
 Write-Host ('INTEGRATED_NATIVE_CASE='+($native[$native.Count-1]|ConvertTo-Json -Compress))
 return $lines
}
# Actual production FFI fixture: no user files or large benchmark flag.
$null=Native 'actual_packaged_read_only_ffi' @('--qa-native-v10') 0 120000 @(
 'NEXORA streaming scanner proof: recursive small batches, managed cancellation, and repeat after close.',
 'NEXORA V10 native Windows proof: ABI, diagnostics parity, read-only scan, memory, process and monotonic counters.',
 'NEXORA Care V16: full normalized MSI and application dump plans agree; malformed, fresh, unrelated leaves preserved.')
$null=Native 'normal_owned_lab_refused' @('--qa-v19-owned-diagnostics','--confirm-two-generated-files') 2 10000
$null=Native 'unprepared_physical_studio_refused' @('--desktop-studio-v19-qa') 2 10000
$null=Native 'unprepared_physical_worker_refused' @('--desktop-worker-v19-qa') 2 10000
# Identical native launcher and full app-local closure; no real Explorer,
# taskbar UI, or desktop. Existing V18/V20 owned child/IPC/crash proof checks
# the actual local CLR while canary variables are stripped by the native Host.
$sentinels=@('DOTNET_NEXORA_V18_CANARY','COREHOST_NEXORA_V18_CANARY','CORECLR_NEXORA_V18_CANARY','COMPLUS_NEXORA_V18_CANARY','COR_NEXORA_V18_CANARY')
$prior=[ordered]@{};foreach($s in $sentinels){$prior[$s]=[Environment]::GetEnvironmentVariable($s)}
try{
 foreach($s in $sentinels){[Environment]::SetEnvironmentVariable($s,(Join-Path $scratch 'intentionally-absent'))}
 $reopen=@(Native 'actual_packaged_native_reopen_ipc_crash' @('--qa-v18-app-local-reopen') 0 150000 @(
  'NEXORA V18 proof: native owned launcher reopened the exact local CLR without inherited overrides.',
  'NEXORA V20 desktop control: ACK 64/128/1000; STOP; EOF; owned worker/job failure; malformed frame rejected.'))
 if($reopen.Count -ne 4 -or $reopen[0] -cne 'NEXORA V18 proof: native owned launcher reopened the exact local CLR without inherited overrides.' -or
  $reopen[2] -cne 'NEXORA V20 desktop control: ACK 64/128/1000; STOP; EOF; owned worker/job failure; malformed frame rejected.') {throw 'Exact app-local reopen/IPC receipt incomplete.'}
 $auto=[regex]::Match($reopen[1],'^NEXORA V19 auto game observer: pid=(?<pid>[1-9][0-9]{0,9}) creationFileTime=(?<generation>[1-9][0-9]{1,18}) childExit=0 hold=1 release=1$')
 $crash=[regex]::Match($reopen[3],'^NEXORA V20 owned crash: hostPid=(?<host>[1-9][0-9]{0,9}) hostGeneration=(?<hostTime>[1-9][0-9]{1,18}) hostExit=86 workerPid=(?<worker>[1-9][0-9]{0,9}) workerGeneration=(?<workerTime>[1-9][0-9]{1,18}) workerExited=1$')
 if(!$auto.Success -or !$crash.Success -or $crash.Groups['host'].Value -eq $crash.Groups['worker'].Value -or
  [long]$crash.Groups['hostTime'].Value -ge [long]$crash.Groups['workerTime'].Value){throw 'Missing exact owned observation/crash identity.'}
 # One harmless extra leaf in the owned package, held against alteration,
 # demonstrates the native whole-closure guard (not an installer or code edit).
 $marker=Join-Path $payload 'unexpected-integrated-app-local-v59.txt'
 if(Test-Path -LiteralPath $marker){throw 'Owned negative marker collision.'}
 $markerBytes=[Text.Encoding]::ASCII.GetBytes('NEXORA owned integrated closure negative fixture; inert.')
 $held=[IO.File]::Open($marker,[IO.FileMode]::CreateNew,[IO.FileAccess]::ReadWrite,[IO.FileShare]::Read)
 try{
  $held.Write($markerBytes,0,$markerBytes.Length);$held.Flush($true)
  $null=Native 'unlisted_inert_leaf_refused' @('--qa-v18-app-local-reopen') 1 48000 @() 'NEXORA local-tray owned exit: 2'
 }finally{
  $held.Dispose()
  RequireFile $marker 1024
  if(![Linq.Enumerable]::SequenceEqual([byte[]][IO.File]::ReadAllBytes($marker),[byte[]]$markerBytes)){throw 'Owned negative marker changed; refuse deletion.'}
  [IO.File]::Delete($marker)
  if(Test-Path -LiteralPath $marker){throw 'Exact negative marker remains.'}
 }
}finally{foreach($s in $sentinels){[Environment]::SetEnvironmentVariable($s,$prior[$s])}}
RequireAnchor;RequireNoWorker
# Fixed existing actual Studio QA entry points. Each starts a new exact
# process and fresh temp GUID profile. Only the durable reopen deliberately
# reuses its own first process's exact typed catalog/settings bytes.
function StartStudio([string]$flag,[string]$dir,[string]$marker,[string]$errorName,[int]$timeout){
 RequireAnchor;RequireNoWorker
 $p=Start-Process -FilePath $exe -ArgumentList @($flag,'--data-dir',('"'+$dir+'"')) -PassThru
 try{
  $null=$p.Handle;$pidOwned=$p.Id;$created=$p.StartTime.ToUniversalTime().ToFileTimeUtc().ToString([Globalization.CultureInfo]::InvariantCulture)
  if(!$p.WaitForExit($timeout)){throw "Owned Studio $flag timed out."}
  $log=Join-Path $dir 'nexora.log'
  if(Test-Path -LiteralPath $log){RequireFile $log 4MB;Get-Content -LiteralPath $log|Out-Host}
  if($p.ExitCode -ne 0){$errorFile=Join-Path $dir $errorName;if(Test-Path -LiteralPath $errorFile){RequireFile $errorFile 1MB;Get-Content -LiteralPath $errorFile|Out-Host};throw "Owned Studio $flag failed: $($p.ExitCode)"}
  RequireFile $log 4MB
  if(!(Select-String -Quiet -LiteralPath $log -Pattern (' '+[regex]::Escape($marker)+'$'))){throw 'Missing exact Studio receipt marker.'}
  $receipt=[pscustomobject]@{status='EXITED';exitSignaled=$true;processId=$pidOwned;processCreatedFileTime=$created}
  # Release the exact owned handle before checking enumeration.
  $p.Dispose();$p=$null
  RequireNoWorker ("after_"+$flag) $receipt
  return [ordered]@{flag=$flag;pid=$pidOwned;creationFileTime=$created;exit=0;marker=$marker}
 }finally{
  if($null -ne $p){
   if(!$p.HasExited){$p.Kill();if(!$p.WaitForExit(5000)){throw 'Exact owned Studio still alive.'}}
   if(!$p.WaitForExit(2000)){throw 'Exact owned Studio exit unconfirmed.'}
   $p.Dispose();RequireNoWorker ("failed_"+$flag)
  }
 }
}
function CleanProfile([string]$dir){
 RequireNoWorker
 if(Test-Path -LiteralPath $dir){
  if((Split-Path -Parent $dir) -ine $temp -or (Split-Path -Leaf $dir) -cnotmatch '^NEXORA-(smart-modes|independent-playlist|local-workflow)-[0-9a-f]{32}$'){throw 'Refuse cleanup of unknown profile.'}
  RequirePlain $dir
  $stack=[Collections.Generic.Stack[string]]::new();$stack.Push($dir);$count=0
  while($stack.Count){foreach($item in Get-ChildItem -LiteralPath ($stack.Pop()) -Force){
   if(++$count -gt 100000 -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Refuse cleanup of redirected/oversized owned fixture.'}
   if($item.PSIsContainer){$stack.Push($item.FullName)}
  }}
  [IO.Directory]::Delete($dir,$true)
 }
 if(Test-Path -LiteralPath $dir){throw 'Owned synthetic profile remains.'}
}
function ReadReceipt([string]$dir,[string]$name){
 $path=Join-Path $dir $name;RequireFile $path 1MB
 $r=Get-Content -LiteralPath $path -Raw|ConvertFrom-Json
 if($r.commit -cne $SourceCommit -or $r.physical -ne $false){throw 'Receipt exact source or scope mismatch.'}
 return $r
}
function RequireChecks($r,[string[]]$required,[int]$minimum){
 if(@($r.checks).Count -lt $minimum){throw 'Insufficient owned Studio checks.'}
 foreach($check in $required){if($r.checks -cnotcontains $check){throw "Missing owned Studio check: $check"}}
}
function SaveEvidence([string]$dir,[string]$name,[string[]]$files,[Collections.IDictionary]$playlistRgb=$null){
 $out=Join-Path $evidence $name
 if(Test-Path -LiteralPath $out){throw 'Fresh fixture evidence required.'}
 [void](New-Item -ItemType Directory -Path $out)
 foreach($file in $files){
  if($file -cnotmatch '^[a-z0-9][a-z0-9-]*\.(json|png)$'){throw 'Unapproved evidence file.'}
  $path=Join-Path $dir $file;RequireFile $path
  $playlistFrame=$name -ceq 'playlist' -and $file -cin @('playlist-first.png','playlist-video.png','playlist-last.png')
  if($file.EndsWith('.png') -and !$playlistFrame){
   # Preserve the existing UI screenshot minimum/signature requirement.
   $bytes=[IO.File]::ReadAllBytes($path)
   if($bytes.Length -lt 1000 -or [BitConverter]::ToString($bytes,0,8) -cne '89-50-4E-47-0D-0A-1A-0A'){throw 'Missing actual PNG receipt.'}
  }
  $digest=Get-NexoraQaSha256 $path
  Copy-Item -LiteralPath $path -Destination $out
  $copied=Join-Path $out $file
  if((Get-NexoraQaSha256 $copied) -cne $digest -or (Get-NexoraQaSha256 $path) -cne $digest){throw 'Owned evidence copy changed.'}
  if($playlistFrame){
   if($null -eq $playlistRgb -or $playlistRgb.Count -ne 3 -or !$playlistRgb.Contains($file)){throw 'Missing exact playlist render receipt.'}
   $verified=& python -B (Join-Path $PSScriptRoot 'verify_integrated_playlist_png.py') $copied ([int]$playlistRgb[$file]).ToString([Globalization.CultureInfo]::InvariantCulture)
   if($LASTEXITCODE -ne 0 -or $verified -cnotmatch ('^NEXORA_INTEGRATED_PLAYLIST_PNG='+[regex]::Escape($file)+';[1-9][0-9]{0,5};192x144;'+([int]$playlistRgb[$file]).ToString('X6')+'$')){
    throw 'Exact owned playlist PNG decode or receipt mismatch.'
   }
   Write-Host $verified
  }
  Get-FileHash -LiteralPath $path -Algorithm SHA256|Out-Host
 }
}
$dir=Join-Path $temp ('NEXORA-smart-modes-'+[Guid]::NewGuid().ToString('N'))
if(Test-Path -LiteralPath $dir){throw 'Fresh Smart Modes profile required.'}
try{
 $p=StartStudio '--qa-smart-modes-hosted' $dir 'smart_modes_studio_hosted_verified' 'smart-modes-error.txt' 120000
 $r=ReadReceipt $dir 'smart-modes-result.json'
 if($r.syntheticClockPower -ne $true -or $r.realClockRead -ne $true -or $r.actualWpfControls -ne $true -or
  $r.windowResourceOverlay -ne $true -or $r.appGlobalResourcesUnchanged -ne $true -or $r.automaticWrites -ne $false -or
  (!$r.keyboardFocus -and !$r.logicalFocus) -or $r.count -ne @($r.checks).Count -or @($r.contrast).Count -ne 2 -or
  @($r.contrast|Where-Object {$_.labelMinimum -lt 4.5 -or $_.catalogHeader -lt 4.5 -or $_.password -lt 4.5 -or $_.wholeBridgeRow -ne $true}).Count -or
  @($r.editorViews).Count -ne 3 -or @($r.editorViews|Where-Object {$_.entireCard -ne $true -or $_.controls -ne 14 -or $_.headingContrast -lt 4.5 -or
   $_.rowCount -ne 3 -or @($_.rowContrasts).Count -ne 3 -or @($_.rowContrasts|Where-Object {$_ -lt 4.5}).Count -or
   $_.selectedContrast -lt 4.5 -or $_.selectedDisabled -ne $_.active -or (!$_.active -and !$_.selectedFocus)}).Count){throw 'Incomplete packaged Smart Modes receipt.'}
 RequireChecks $r @('off by default and no polling','actual dark overlay stable tie and one-minute demand','actual light battery winner after interval changes',
  'no match restores exact base while enabled','confirmed no battery is false not guessed true','unknown source fails closed and clears overlay',
  'one-click stop remains visible on another page','lock cancels actual session','suspend cancels actual session','gaming guard cancels without starting game',
  'owned minimize cancels actual session','owned hide cancels actual session','external profile conflict never overwritten',
  'explicit manual saved edit disarms overlay','battery-only uses existing event not polling','dark actual Modes labels/password contrast masking and keyboard eligibility',
  'light actual Modes labels/password contrast masking and keyboard eligibility','dark actual catalog header contrast and whole bridge input row visible',
  'light actual catalog header contrast and whole bridge input row visible','draft actual Smart Modes editor fully visible','dark actual Smart Modes editor fully visible',
  'light actual Smart Modes editor fully visible','draft actual three rule rows contrast and selected state','dark actual three rule rows contrast and selected state',
  'light actual three rule rows contrast and selected state') 30
 SaveEvidence $dir 'smart-modes' @('smart-modes-result.json','studio-smart-modes-dark.png','studio-smart-modes-light.png','studio-smart-modes-editor-draft.png','studio-smart-modes-editor-dark.png','studio-smart-modes-editor-light.png')
 $studio.Add([ordered]@{name='smart_modes';process=$p;checks=$r.count})
}finally{CleanProfile $dir}
$dir=Join-Path $temp ('NEXORA-independent-playlist-'+[Guid]::NewGuid().ToString('N'))
if(Test-Path -LiteralPath $dir){throw 'Fresh playlist profile required.'}
try{
 $p=StartStudio '--qa-independent-playlist-hosted' $dir 'independent_playlist_worker_hosted_verified' 'independent-playlist-error.txt' 150000
 $r=ReadReceipt $dir 'playlist-worker-result.json'
 if($r.actualWindowsDecoders -ne $true -or $r.actualSharedRotation -ne $true -or $r.actualOwnedChild -ne $true -or $r.actualStudioMapper -ne $true -or
  $r.actualExplorerAttachment -ne $false -or $r.fullProtectedWorker -ne $false -or $r.studioClosedPhysical -ne $false -or
  $r.checkedScenarios -ne @($r.checks).Count -or $r.opens -ne 3 -or $r.retired -ne 3){throw 'Incomplete packaged playlist receipt.'}
 RequireChecks $r @('actual_product_playlist_panel_and_no_unanchored_write','direct_unanchored_clicks_denied','actual_legacy_v19_scope_denies_playlist',
  'actual_11s_hold_no_rotation_no_frame_activity','actual_resume_one_generation_and_remaining_clock','held_time_excluded_from_actual_due',
  'tampered_import_rejected_before_decoder','actual_media_foundation_rgb_frame','one_live_decoder_mixed_rotation',
  'disable_after_real_open_invalidates_pending_before_show','cancelled_source_never_opens_renderer','all_exact_inputs_unpinned_settings_and_original_preserved') 25
 $expected=[ordered]@{first_gif_palette_render=16711680;mp4_rgb_render=3227617;last_gif_palette_render=14729216};$colors=@()
 foreach($name in $expected.Keys){
  $marker=@($r.events|Where-Object {$_.kind -ceq $name})
  if($marker.Count -ne 1 -or $marker[0].expectedRgb -ne $expected[$name] -or $marker[0].decodedRgb -ne $marker[0].renderedRgb -or
   $marker[0].samples -lt 1 -or $marker[0].commit -lt 1 -or ('actual_'+$name+'_unique_rendered') -cnotin $r.checks){throw 'Missing exact owned renderer color proof.'}
  $color=[int]$marker[0].decodedRgb;$target=[int]$expected[$name];$tol=if($name -eq 'mp4_rgb_render'){16}else{0}
  foreach($shift in @(0,8,16)){if([Math]::Abs((($color -shr $shift)-band 255)-(($target -shr $shift)-band 255)) -gt $tol){throw 'Decoded color outside known synthetic fixture range.'}}
  $colors+=$color
 }
 if(@($colors|Sort-Object -Unique).Count -ne 3){throw 'Three actual distinct owned frames required.'}
 $playlistRgb=[ordered]@{'playlist-first.png'=$colors[0];'playlist-video.png'=$colors[1];'playlist-last.png'=$colors[2]}
 SaveEvidence $dir 'playlist' @('playlist-worker-result.json','playlist-first.png','playlist-video.png','playlist-last.png') $playlistRgb
 $studio.Add([ordered]@{name='playlist';process=$p;checks=$r.checkedScenarios;opens=$r.opens;retired=$r.retired;renderedRgb=$colors})
}finally{CleanProfile $dir}
$dir=Join-Path $temp ('NEXORA-local-workflow-'+[Guid]::NewGuid().ToString('N'))
if(Test-Path -LiteralPath $dir){throw 'Fresh durable workflow profile required.'}
try{
 $p=StartStudio '--qa-local-workflow-hosted' $dir 'local_workflow_studio_hosted_verified' 'local-workflow-error.txt' 150000
 $r=ReadReceipt $dir 'workflow-result.json'
 if($r.syntheticPower -ne $true -or $r.actualWpfControls -ne $true -or $r.actualDelay -ne $true -or $r.actualFixedNotepad -ne $true -or
  $r.exactOwnedNormalClose -ne $true -or $r.automaticWrites -ne $false -or $r.remote -ne $false -or $r.userProfile -ne $false -or
  $r.persistentRecipes -ne $true -or $r.count -ne @($r.checks).Count){throw 'Exact durable V58 workflow required, not the former session-only fixture.'}
 RequireChecks $r @('no automatic recipe or process','actual add update reordering typed actions','duplicate phrase refused','actual data-only manual export',
  'hostile exchange did not change draft or run','valid exchange opens only draft','normalized exact phrase opens complete typed preview only',
  'decline and replay cannot launch','actual draft edit revokes review','revoked confirmation cannot launch','expired review has no effects',
  'unknown source no effect','condition mismatch no effect','power drift no launch, truthful not-run history',
  'explicit cancellation leaves completed route and no launch','manual route preserved, no launch','resume never replays','show never replays',
  'external state preserved, remaining steps not run','actual bounded elapsed delay measured','actual built-in preview shown without applying preferences',
  'truthful exact per-step result sequence','actual original owned Notepad HWND and native path verified','actual original Notepad normal close verified',
  'consumed authorization cannot launch twice','actual durable recipe removal','exact owned process cleanup, saved profile unmodified by recipe',
  'studio-workflow-editor visible actual editor surface','studio-workflow-review visible actual editor surface','studio-workflow-result visible actual editor surface',
  'explicit local profile recipe save','exact durable typed bytes written only by Save','duplicate retained exact persisted bytes',
  'actual replace decline preserved bytes','actual replace saved new typed condition','actual replacement reversion uses new revision',
  'manual JSON import never writes catalog','durable catalog drift revokes reviewed recipe','no stale launch or write after catalog drift',
  'stale UI save rejected without retry','locked snapshot cannot authorize remaining launch','corrupt catalog preserved and controls unavailable',
  'explicit refresh restored valid synthetic catalog without replay','retained recipe remains on disk without authorization') 35
 $catalog=Join-Path $dir 'local-workflows.json';$settings=Join-Path $dir 'settings.json'
 RequireFile $catalog 36KB;RequireFile $settings 16KB
 $catalogHash=(Get-FileHash -LiteralPath $catalog -Algorithm SHA256).Hash;$settingsHash=(Get-FileHash -LiteralPath $settings -Algorithm SHA256).Hash
 if($r.catalogSha256 -cne $catalogHash -or $r.settingsSha256 -cne $settingsHash){throw 'First workflow receipt did not bind exact profile bytes.'}
 # Process has exited; exact same synthetic profile is the ONLY reopen.
 $second=StartStudio '--qa-local-workflow-reopen' $dir 'local_workflow_reopen_hosted_verified' 'local-workflow-error.txt' 45000
 $reopen=ReadReceipt $dir 'workflow-reopen-result.json'
 if([long]$second.creationFileTime -le [long]$p.creationFileTime -or $reopen.freshProcess -ne $true -or $reopen.actualWpfControls -ne $true -or
  $reopen.automaticLaunch -ne $false -or $reopen.persistentConsent -ne $false -or $reopen.userProfile -ne $false -or
  $reopen.catalogSha256 -cne $catalogHash -or $reopen.settingsSha256 -cne $settingsHash -or $reopen.count -ne @($reopen.checks).Count -or
  (Get-FileHash -LiteralPath $catalog -Algorithm SHA256).Hash -cne $catalogHash -or (Get-FileHash -LiteralPath $settings -Algorithm SHA256).Hash -cne $settingsHash){throw 'Fresh packaged workflow reopen changed bytes or omitted authorization fence.'}
 RequireChecks $reopen @('fresh Studio loaded recipe only, no automatic launch or consent/history','actual reopened recipe editor restored all typed steps',
  'actual reopened catalog and draft controls visible','fresh explicit review required after restart','reopened decline did not write or execute') 5
 foreach($name in @('.nexora-workflows-pending.tmp','local-workflows.replace-backup.json','local-workflows.recovery.json')){
  if(Test-Path -LiteralPath (Join-Path $dir $name)){throw 'Unexpected workflow recovery artifact after confirmed success.'}
 }
 SaveEvidence $dir 'workflow' @('workflow-result.json','studio-workflow-editor.png','studio-workflow-review.png','studio-workflow-result.png','workflow-reopen-result.json','studio-workflow-reopened.png')
 $studio.Add([ordered]@{name='durable_workflow';process=$p;checks=$r.count;reopenProcess=$second;reopenChecks=$reopen.count;catalogSha256=$catalogHash;settingsSha256=$settingsHash})
}finally{CleanProfile $dir}
RequireAnchor;RequireNoWorker
$summary=[ordered]@{schema='nexora.integrated-package-fixtures.v59';commit=$SourceCommit;tree=$SourceTree;manifestSha256=$ManifestSha256;
 appHostSha256=$StudioExeSha256;studioAssemblySha256=$StudioAssemblySha256;native=$native.ToArray();studio=$studio.ToArray();
 privateInstallerRefused=$privateRefused;profilesCleaned=$true;actualExplorer=$false;installed=$false;physical=$false;phone=$false;provider=$false}
$summary|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $evidence 'integration-proof.json')
Write-Output ('NEXORA_INTEGRATED_FIXTURES='+($summary|ConvertTo-Json -Depth 8 -Compress))
