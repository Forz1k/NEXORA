[CmdletBinding()]param([string]$Renderer,[string]$Signature)
$ErrorActionPreference='Stop'
if(!$IsWindows -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_REF -cne 'refs/heads/feature/gaming-hub-v1-1-display-probe-qa' -or $env:GITHUB_EVENT_NAME -cne 'push' -or $env:NexoraPresentMonV2Qa -cne 'true'){throw 'Only boxed v2 investigator within this hosted CI'}
$probe=$env:NEXORA_DISPLAY_PROBE
if($probe -cnotin @('v1-display','v2-no-frame-type')){throw 'Wrong diagnostic arm'}
$metric=if($probe -ceq 'v1-display'){'--v1_metrics'}else{'--v2_metrics'}
$dir=Join-Path $env:RUNNER_TEMP 'NX-Gaming-V2-QA'
if(Test-Path $dir){throw 'Fresh fixture required'}
[void](New-Item $dir -ItemType Directory)
$target=Join-Path $dir 'NexoraSyntheticPresent.exe';Copy-Item -LiteralPath $Renderer -Destination $target
$studio=(Resolve-Path "$env:RUNNER_TEMP/v2-final/Nexora.exe").Path
$guard=(Resolve-Path "$env:RUNNER_TEMP/v2-final/island/nexora-host.exe").Path
$provider=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'NEXORA-PresentMon/PresentMon-2.6.1-x64.exe'
$stages=@()
function Step($phase,$data){
 $script:stages+=@{phase=$phase;utc=[DateTimeOffset]::UtcNow.ToString('o');data=$data}
 [IO.File]::WriteAllText("$env:RUNNER_TEMP/GamingHub-v2-stages.json",($script:stages|ConvertTo-Json -Depth 7))
}
Step 'begin' @{probe=$probe;fixture_sha=(Get-FileHash $target).Hash; studio_sha=(Get-FileHash $studio).Hash; guard_sha=(Get-FileHash $guard).Hash;provider_sha=(Get-FileHash $provider).Hash;provider_signature_check=$Signature}
$r=Start-Process $target -PassThru -WorkingDirectory $dir;$s=$null;$watch=$null;$collector=$null;$trace=$null
try{
 [IO.File]::WriteAllText((Join-Path $dir 'renderer-pid.txt'),[string]$r.Id);Start-Sleep -Seconds 2
 $s=Start-Process $studio -ArgumentList '--qa-pm-v2-source' -PassThru
 for($i=0;$i -lt 100 -and !$trace -and !$s.HasExited;$i++){
  $children=@(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($s.Id)" -Property ProcessId,ParentProcessId,ExecutablePath,CommandLine)
  $p=@($children|Where-Object {$_.ExecutablePath -eq $provider});$w=@($children|Where-Object {$_.ExecutablePath -eq $guard})
  if($p.Count -gt 1 -or $w.Count -gt 1){throw 'Duplicate provider/guard'}
  if($p.Count -eq 1 -and $w.Count -eq 1){
   $cmd=$p[0].CommandLine
   $m=[regex]::Match($cmd,'(?:^| )--session_name (?<id>NEXORA-LIVE-[0-9a-f]{32})(?: |$)')
   if(!$m.Success -or $cmd -notmatch "(?:^| )--process_id $($r.Id)(?: |$)" -or $cmd -notmatch '(?:^| )--timed 30(?: |$)' -or $cmd -notmatch ('(?:^| )'+[regex]::Escape($metric)+'(?: |$)') -or $cmd -match '--track_frame_type|--no_track_display|--restart_as_admin' -or $w[0].CommandLine -notmatch '--owned-gaming-trace-watch-v1'){throw 'Wrong source'}
   $name=$m.Groups['id'].Value;$proof=Get-ExactTraceProof $name 0
   if($proof.success){
    $watch=Get-Process -Id $w[0].ProcessId;$collector=Get-Process -Id $p[0].ProcessId
    if($watch.Path -ine $guard -or $collector.Path -ine $provider -or $watch.StartTime -lt $s.StartTime -or $collector.StartTime -lt $s.StartTime){throw 'Wrong provider generation'}
    [void]$watch.Handle;[void]$collector.Handle;$trace=$name;Step 'exact-source-visible' $proof
   }
  }
  if(!$trace){Start-Sleep -Milliseconds 120}
 }
 if(!$s.WaitForExit(55000)){throw 'v2 source exceeded bound'}
 $state=if(Test-Path "$dir/state.txt"){Get-Content -Raw "$dir/state.txt"}else{'no-stage'}
 if($state -notmatch '^[A-Za-z0-9_-]{1,60}$'){$state='unclassified'}
 $schema=if(Test-Path "$dir/schema.txt"){Get-Content -Raw "$dir/schema.txt"}else{$null}
 if($schema -and ($schema.Length -gt 2500 -or $schema -notmatch '^[A-Za-z0-9]+(,[A-Za-z0-9]+){4,63}$')){$schema=$null}
 $count=$null
 if(Test-Path "$dir/quality-counts.json"){
  $q=Get-Content -Raw "$dir/quality-counts.json"|ConvertFrom-Json
  $count=@{known_header=[bool]$q.known_header;complete_lines=[int]$q.complete_lines;parsed_rows=[int]$q.parsed_rows;focus_observations=[int]$q.focus_observations;focused_observations=[int]$q.focused_observations}
 }
 Step 'studio-exit' @{exit=$s.ExitCode;stage=$state;observed_vendor_schema=$schema;source_counter=$count}
 if(!$trace -or $s.ExitCode -ne 0 -or $state -cne 'complete'){throw 'No qualified v2 source'}
 if(!$watch.WaitForExit(8500) -or $watch.ExitCode -ne 0 -or !$collector.WaitForExit(2000) -or $collector.ExitCode -ne 0 -or $r.HasExited){throw 'Scope lifetime failed'}
 $absent=Get-ExactTraceProof $trace 4201;Step 'exact-source-absent' $absent
 if(!$absent.success){throw 'Source still present or unknown'}
 if(!$r.CloseMainWindow() -or !$r.WaitForExit(4000) -or $r.ExitCode -ne 0){throw 'Owned renderer did not finish and flush'}
 python -B "$PSScriptRoot/verify_display_probe.py" $dir $env:RUNNER_TEMP $probe
 if($LASTEXITCODE){throw 'Independent display diagnostic receipt not qualified'}
 Step 'complete' @{source='Owned WARP only';physical='NOT_RUN'}
}finally{
 if($s){if(!$s.HasExited){$s.Kill($false);[void]$s.WaitForExit(4500)};$s.Dispose()}
 if($watch){$watch.Dispose()};if($collector){$collector.Dispose()}
 if(!$r.HasExited){$r.CloseMainWindow()|Out-Null;if(!$r.WaitForExit(3000)){$r.Kill($false);[void]$r.WaitForExit(2000)}};$r.Dispose()
 if($trace){$final=Get-ExactTraceProof $trace 4201;Step 'final-query' $final;if(!$final.success){throw 'Cleanup unconfirmed; no unrelated session stopped'}}
 if(Test-Path -LiteralPath "$dir/calls.csv"){
  # Independent target evidence even when Intel emitted zero records. This does NOT qualify a display or game FPS.
  python -B "$PSScriptRoot/verify_v2.py" --direct-only $dir $env:RUNNER_TEMP
  if($LASTEXITCODE){throw 'Independent own-target observer receipt rejected'}
 }
}
