[CmdletBinding()]param([string]$Renderer)
$ErrorActionPreference='Stop'
if(!$IsWindows -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_REF -cnotin @('refs/heads/feature/gaming-hub-v6-guarded-capture','refs/heads/feature/gaming-hub-v7-frame-chart','refs/heads/feature/gaming-hub-v9-profile-insights') -or $env:GITHUB_EVENT_NAME -cne 'push' -or $env:NexoraPresentMonLongQa -or $env:RUSTFLAGS){throw 'Ordinary guarded run scope only'}
$root=Join-Path $env:RUNNER_TEMP 'NX-Gaming-Short-QA'
if(Test-Path $root){throw 'Need fresh isolated workload'}
[void](New-Item $root -ItemType Directory)
$target=Join-Path $root 'NexoraSyntheticPresent.exe';Copy-Item -LiteralPath $Renderer -Destination $target
if((Get-FileHash $target).Hash -cne (Get-FileHash $Renderer).Hash){throw 'Incorrect fixture copy'}
$studio=(Resolve-Path "$env:RUNNER_TEMP/short-final/Nexora.exe").Path
$noAnchor=(Resolve-Path "$env:RUNNER_TEMP/short-unanchored/Nexora.exe").Path
$watch=(Resolve-Path "$env:RUNNER_TEMP/short-final/island/nexora-host.exe").Path
$provider=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'NEXORA-PresentMon/PresentMon-2.6.1-x64.exe'
$env:NEXORA_GAMING_30S_PROOF='1';$env:NEXORA_ISOLATED_CLIPBOARD_QA='1'
if($env:NEXORA_GAMING_ISLAND_LINK_QA){throw 'Unrelated fixture active'}
$invalid=0
foreach($own in @(0,$PID)){
 $psi=[Diagnostics.ProcessStartInfo]::new($watch);$psi.UseShellExecute=$false;$psi.CreateNoWindow=$true
 $psi.RedirectStandardInput=$true;$psi.RedirectStandardOutput=$true
 foreach($x in @('--owned-gaming-trace-watch-v1',[string]$own,('a'*64))){[void]$psi.ArgumentList.Add($x)}
 $g=[Diagnostics.Process]::Start($psi)
 try{$g.StandardInput.Close();if(!$g.WaitForExit(3500) -or $g.ExitCode -ne 2 -or $g.StandardOutput.BaseStream.ReadByte() -ne -1){throw 'Unexpected watchdog origin accepted'};$invalid++}
 finally{if(!$g.HasExited){$g.Kill($false);[void]$g.WaitForExit(1500)};$g.Dispose()}
}
# Enumerate only children of the retained, generation-checked, fixture-owned Studio, never general command lines.
function Witness($owner,$ownTarget){
 for($i=0;$i -lt 100 -and !$owner.HasExited;$i++){
  $children=@(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($owner.Id)" -Property ProcessId,ParentProcessId,ExecutablePath,CommandLine)
  $p=@($children|Where-Object {$_.ExecutablePath -eq $provider});$w=@($children|Where-Object {$_.ExecutablePath -eq $watch})
  if($p.Count -gt 1 -or $w.Count -gt 1){throw 'Duplicate owned collector/guard'}
  if($p.Count -eq 1 -and $w.Count -eq 1){
   $cmd=$p[0].CommandLine;$m=[regex]::Match($cmd,'(?:^| )--session_name (?<id>NEXORA-LIVE-[0-9a-f]{32})(?: |$)')
   if(!$m.Success -or $cmd -notmatch "(?:^| )--process_id $($ownTarget.Id)(?: |$)" -or $cmd -notmatch '(?:^| )--timed 30(?: |$)' -or $w[0].CommandLine -notmatch '--owned-gaming-trace-watch-v1'){throw 'Not exact 30-second source'}
   $trace=$m.Groups['id'].Value;& "$env:SystemRoot/System32/logman.exe" query $trace -ets |Out-Null
   if($LASTEXITCODE -eq 0){
    $typed=Get-ExactTraceProof $trace 0
    Stage 'exact-positive-witness' $typed
    if(!$typed.success){throw 'Provider command and logman identified an owner trace but independent exact query did not see it'}
    $pp=Get-Process -Id $p[0].ProcessId;$ww=Get-Process -Id $w[0].ProcessId
    if($pp.Path -ne $provider -or $ww.Path -ne $watch -or $pp.StartTime -lt $owner.StartTime -or $ww.StartTime -lt $owner.StartTime){throw 'Child generation changed'}
    [void]$pp.Handle;[void]$ww.Handle;return @{collector=$pp;watch=$ww;trace=$trace}
   }
  }
  Start-Sleep -Milliseconds 180
 }
 throw 'No exact active provider/ETW scope was witnessed'
}
function NoTrace([string]$exact=''){
 if($exact){
  $proof=Get-ExactTraceProof $exact 4201;Stage 'exact-stop-queried' $proof
  if(!$proof.success){throw 'Exact observed logger not confirmed absent; no global or unrelated trace stopped'}
 }else{
  $inventory=Get-ProjectLoggers;Stage 'global-inventory' $inventory
  if(!$inventory.success -or $inventory.project_count -ne 0){throw 'Global visible project logger pre/postcondition unknown or not empty'}
 }
}
$evidence=@()
$script:guardStages=@();$script:guardMode='preflight'
function Stage([string]$step,$fact=$null){
 $script:guardStages+=@{arm=$script:guardMode;stage=$step;time_utc=[DateTimeOffset]::UtcNow.ToString('o');fact=$fact}
 $obj=@{scope='hosted ordinary synthetic 30s; each entry is only the named observation';stages=$script:guardStages}
 [IO.File]::WriteAllText((Join-Path $env:RUNNER_TEMP 'GamingHub-Guarded-30s-Stages.json'),($obj|ConvertTo-Json -Depth 9))
 Write-Host ("GH30 "+$script:guardMode+" "+$step+" "+($fact|ConvertTo-Json -Compress -Depth 5))
}
Stage 'starting' @{foreign_parent_controls=$invalid}
NoTrace
$modes=if($env:GITHUB_REF -cin @('refs/heads/feature/gaming-hub-v7-frame-chart','refs/heads/feature/gaming-hub-v9-profile-insights')){@('positive')}else{@('without-anchor','positive','cancel','crash')}
foreach($mode in $modes){
 $script:guardMode=$mode;Stage 'arm-begin'
 $env:NX_GH_SHORT_ARM=$mode;$held=$null;$run=if($mode -ceq 'without-anchor'){$noAnchor}else{$studio}
 $r=Start-Process $target -PassThru
 try{
  [IO.File]::WriteAllText((Join-Path $root 'renderer-pid.txt'),[string]$r.Id)
  Start-Sleep -Milliseconds 1000
  $dir=Join-Path ([IO.Path]::GetTempPath()) ('NEXORA-clipboard-island-'+[Guid]::NewGuid().ToString('N'))
  $s=Start-Process $run -ArgumentList @('--qa-clipboard-island-package-hosted','--data-dir',('"'+$dir+'"')) -PassThru
  try{
   if($mode -cne 'without-anchor'){$held=Witness $s $r}
   if($mode -ceq 'crash'){$s.Kill($false)}
   if(!$s.WaitForExit(65000)){throw "Ordinary Studio exceeded bound: $mode"}
   Stage 'studio-exit' @{code=$s.ExitCode;witnessed=($null -ne $held)}
   if($held){
    if(!$held.watch.WaitForExit(8500) -or $held.watch.ExitCode -ne 0 -or !$held.collector.WaitForExit(1500)){throw "Child or guard not verified closed: $mode"}
    Stage 'children-exited' @{watch=$held.watch.ExitCode;collector=$held.collector.ExitCode}
    NoTrace $held.trace
   }else{NoTrace}
   if($r.HasExited){throw "Renderer terminated: $mode"}
   if($mode -cne 'crash'){
    $rec=Get-Content -Raw (Join-Path $dir 'receipt.json')|ConvertFrom-Json
    Stage 'product-receipt' @{status=$rec.positive;passed=$rec.passed}
    if($s.ExitCode -ne 0 -or !$rec.passed -or $rec.mode -cne $mode){throw "Ordinary product route failed: $mode / $($rec.positive)"}
    if($mode -ceq 'positive'){
     $raw=Join-Path $dir 'intervals.json'
     python -B "$PSScriptRoot/verify_receipt.py" (Join-Path $dir 'receipt.json') $raw
     if($LASTEXITCODE){throw 'Independent raw interval audit failed'}
     Copy-Item (Join-Path $dir 'receipt.json') "$env:RUNNER_TEMP/GamingHub-Hosted-PresentMon.json"
     Copy-Item $raw "$env:RUNNER_TEMP/GamingHub-Hosted-Intervals.json"
     $dest=Join-Path $env:RUNNER_TEMP 'nx-gh-measured-report';[void](New-Item $dest -ItemType Directory)
     foreach($n in 'gaming-hub-frame-windows-v1.json','gaming-hub-history-v1.json','gaming-hub-frame-events-v1.json'){Copy-Item (Join-Path $dir $n) $dest}
    }
    $status=$rec.positive
   }else{$status='independently-hard-stopped-parent'}
   Stage 'arm-complete'
   $evidence+=@{scenario=$mode;status=$status;exact_trace_quiescent=$true;renderer_survived=$true;guard_exited=$(if($held){$true}else{$null});collector_exited=$(if($held){$true}else{$null})}
  }catch{
   Stage 'arm-failed'
   if($mode -ceq 'positive'){
    foreach($n in 'receipt','intervals'){
     $file=Join-Path $dir ($n+'.json')
     if(Test-Path -LiteralPath $file){$info=Get-Item -LiteralPath $file;if($info.Length -gt 0 -and $info.Length -lt 6MB -and !($info.Attributes -band [IO.FileAttributes]::ReparsePoint)){
      Copy-Item -LiteralPath $file -Destination (Join-Path $env:RUNNER_TEMP ('GamingHub-Guarded-30s-Partial-'+$n+'.json'))
     }}
    }
   };throw
  }finally{if(!$s.HasExited){$s.Kill($false);[void]$s.WaitForExit(5000)};$s.Dispose();if($held){$held.watch.Dispose();$held.collector.Dispose()}}
 }finally{if(!$r.HasExited){$r.CloseMainWindow()|Out-Null;if(!$r.WaitForExit(2000)){$r.Kill($false);[void]$r.WaitForExit(2000)}};$r.Dispose()}
}
$script:guardMode='postflight';NoTrace
$admin=([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
@{schema=1;fixture='ordinary uninstrumented Studio/host and synthetic D3D11 WARP; no physical games';hosted_admin=$admin;privileges_changed=$false;physical_nonadmin='NOT_RUN';exact_parent_negative_cases=$invalid;provider_sha=(Get-FileHash $provider).Hash;watch_sha=(Get-FileHash $watch).Hash;studio_sha=(Get-FileHash $studio).Hash;scenarios=$evidence}|ConvertTo-Json -Depth 6|Set-Content "$env:RUNNER_TEMP/GamingHub-Guarded-30s.json"
