# The caller already proved this is a fresh hosted x64 runner, with the exact upstream file in a
# newly-created admin-owned directory. Only our own freshly-built synthetic WARP process is observed.
[CmdletBinding()]param([Parameter(Mandatory)][string]$Renderer)
$ErrorActionPreference='Stop'
if(!$IsWindows -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted'){throw 'Not hosted'}
$root=Join-Path $env:RUNNER_TEMP 'NX-Gaming-Stream-QA'
if(Test-Path $root){throw 'Fresh fixture required'}
[void](New-Item $root -ItemType Directory)
$target=Join-Path $root 'NexoraSyntheticPresent.exe';Copy-Item -LiteralPath $Renderer -Destination $target
if((Get-FileHash $target).Hash -cne (Get-FileHash $Renderer).Hash){throw 'Renderer copy'}
$studio=(Resolve-Path "$env:RUNNER_TEMP/stream-final/Nexora.exe").Path
$correct=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'NEXORA-PresentMon/PresentMon-2.6.1-x64.exe'
# Direct host invocation by this unverified script parent is never a channel. Neither case may emit an
# authenticated reply, nor cause an existing logger to be stopped or a new scoped one to be created.
$hostpath=Join-Path $env:RUNNER_TEMP 'stream-final/island/nexora-host.exe'
# write bounded, non-identifying progress even when a later validation fails
$stageLog=@()
function Stage([string]$name,$fact=$null){
    $script:stageLog+=@{stage=$name;arm=$script:mode;utc=[DateTimeOffset]::UtcNow.ToString('o');fact=$fact}
    [IO.File]::WriteAllText((Join-Path $env:RUNNER_TEMP 'PresentMon-Soak-Stages.json'),($script:stageLog|ConvertTo-Json -Depth 5))
    Write-Host ("LEASE "+$name+" "+($fact|ConvertTo-Json -Compress))
}
$mode='preflight'; Stage 'preflight-start'
$foreignRefused=0
foreach($ownerId in @(0,$PID)){
  $start=[Diagnostics.ProcessStartInfo]::new($hostpath);$start.UseShellExecute=$false
  $start.RedirectStandardInput=$true;$start.RedirectStandardOutput=$true;$start.CreateNoWindow=$true
  foreach($arg in @('--owned-gaming-trace-watch-qa-v1',[string]$ownerId,('a'*64))){[void]$start.ArgumentList.Add($arg)}
  $obj=[Diagnostics.Process]::Start($start)
  try {$obj.StandardInput.Close()
    if(!$obj.WaitForExit(3500) -or $obj.ExitCode -ne 2 -or $obj.StandardOutput.BaseStream.ReadByte() -ne -1){throw 'Unverified watchdog origin was not rejected cleanly'}
    $foreignRefused++
  }finally{if(!$obj.HasExited){$obj.Kill($false);[void]$obj.WaitForExit(1000)};$obj.Dispose()}
}
$inventory=Get-ProjectLoggers;Stage 'preflight-etw' $inventory
if(!$inventory.success -or $inventory.project_count -ne 0){throw 'Cannot prove zero visible project traces after refused parent; none force-stopped'}
function Witness {
  $arm=Get-Content (Join-Path $root 'arm.json') -Raw|ConvertFrom-Json
  if($arm.trace -cnotmatch '^NEXORA-LIVE-[0-9a-f]{32}$'){throw 'Unexpected trace identity'}
  $guard=Get-Process -Id $arm.guard -ErrorAction Stop
  if($guard.StartTime.ToUniversalTime().ToFileTimeUtc() -ne $arm.guardBorn -or !$guard.Path.Equals("$env:RUNNER_TEMP\stream-final\island\nexora-host.exe",[StringComparison]::OrdinalIgnoreCase)){throw 'Watchdog identity mismatch'}
  $pm=@(Get-Process -Name 'PresentMon-2.6.1-x64' -ErrorAction SilentlyContinue|Where-Object {$_.Path -eq [IO.Path]::GetFullPath($correct)})
  if($pm.Count -ne 1){throw 'Not exactly one owned provider'}
  $proof=Get-ExactTraceProof $arm.trace 0;Stage 'active-owned-source' $proof
  if(!$proof.success){throw 'Exact source could not be confirmed active'}
  [void]$guard.Handle;[void]$pm[0].Handle # retain exact process generation across the induced parent crash
  return @{guard=$guard;provider=$pm[0];trace=$arm.trace}
}
$full=$env:GITHUB_REF -ceq 'refs/heads/feature/gaming-hub-full-lease-qa' -and $env:GITHUB_EVENT_NAME -ceq 'push'
if($env:NX_GH_FULL_LEASE){throw 'Caller may not override the lease arm'}
$results=@()
$modes=if($full){@('hard-stop','full')}else{@('bounded','hard-stop')}
foreach($mode in $modes){
  Stage 'arm-start'
  if($mode -ceq 'full'){$env:NX_GH_FULL_LEASE='1';$r=Start-Process $target -ArgumentList '--owned-full-lease' -PassThru}
  else{$r=Start-Process $target -PassThru}
  try{
    [IO.File]::WriteAllText((Join-Path $root 'renderer-pid.txt'),[string]$r.Id)
    Start-Sleep -Milliseconds 1000
    $s=Start-Process $studio -ArgumentList '--qa-bounded-present-live-v1' -PassThru
    try{
      $armPath=Join-Path $root 'arm.json'
      for($i=0;$i -lt 100 -and !(Test-Path $armPath) -and !$s.HasExited;$i++){Start-Sleep -Milliseconds 200}
      if(!(Test-Path $armPath)){
        $result=if(Test-Path (Join-Path $root 'done.json')){(Get-Content (Join-Path $root 'done.json') -Raw|ConvertFrom-Json).Status}else{'not-signaled'}
        if($result -cnotmatch '^[a-z][a-z0-9-]{0,60}$'){$result='unreported'}
        throw "Collector and scope not confirmed: $result"
      }
      $held=Witness
      $readings=@();$time=[Diagnostics.Stopwatch]::StartNew()
      if($mode -ceq 'full'){
        $children=@(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($s.Id)" -Property ProcessId,ParentProcessId,ExecutablePath,CommandLine)
        $p=@($children|Where-Object {$_.ProcessId -eq $held.provider.Id -and $_.ExecutablePath -eq $correct})
        $g=@($children|Where-Object {$_.ProcessId -eq $held.guard.Id -and $_.ExecutablePath -eq $hostpath})
        if($p.Count -ne 1 -or $g.Count -ne 1 -or $p[0].CommandLine -notmatch '(?:^| )--timed 600(?: |$)' -or
           $p[0].CommandLine -notmatch "(?:^| )--session_name $($held.trace)(?: |$)" -or $p[0].CommandLine -notmatch "(?:^| )--process_id $($r.Id)(?: |$)" -or
           $g[0].CommandLine -notmatch '--owned-gaming-trace-watch-qa-v1'){throw 'Not exact 600s QA collector and guard for the retained target'}
        # Sample only the held children and Studio; no whole-machine or gameplay performance claims.
        while(!$s.HasExited -and $time.Elapsed.TotalSeconds -lt 620){
          if($time.Elapsed.TotalSeconds -le 580 -and ($held.provider.HasExited -or $held.guard.HasExited)){throw 'Early child exit'}
          if(!$held.guard.HasExited -and !$held.provider.HasExited){
            $s.Refresh();$held.guard.Refresh();$held.provider.Refresh()
            $readings+=@{elapsed=[Math]::Round($time.Elapsed.TotalSeconds,2);studio_private=$s.PrivateMemorySize64;provider_private=$held.provider.PrivateMemorySize64;guard_private=$held.guard.PrivateMemorySize64;studio_handles=$s.HandleCount;provider_handles=$held.provider.HandleCount;guard_handles=$held.guard.HandleCount}
          }
          if($s.WaitForExit(15000)){break}
        }
        if($readings.Count -lt 37 -or $readings.Count -gt 43){throw 'Incomplete bounded resource survey'}
      }
      if($mode -eq 'hard-stop'){
        # Keep the separate watchdog, target and actual PM untouched. Terminate *only* our known process handle.
        $s.Kill($false)
      }
      if(!$s.WaitForExit($(if($mode -ceq 'full'){1000}else{55000}))){throw 'Studio deadline'}
      if(!$held.guard.WaitForExit(8000) -or $held.guard.ExitCode -ne 0){throw 'Watchdog cleanup failed'}
      if(!$held.provider.WaitForExit(1500)){throw 'Orphaned PresentMon'}
      $ended=Get-ExactTraceProof $held.trace 4201;Stage 'source-quiescence' $ended
      if(!$ended.success){throw 'Previously observed ETW session not confirmed absent; no stop attempted'}
      if($r.HasExited){throw 'Target terminated while collector stopped'}
      if($mode -in @('bounded','full')){
        $done=Get-Content (Join-Path $root 'done.json') -Raw|ConvertFrom-Json
        Stage 'product-receipt' @{status=$done.Status;passed=$done.passed;wall_seconds=$done.wall_s}
        if($mode -ceq 'full'){
          Copy-Item (Join-Path $root 'done.json') "$env:RUNNER_TEMP/PresentMon-Soak-Raw-Receipt.json"
          if(Test-Path (Join-Path $root 'long-source.json')){Copy-Item (Join-Path $root 'long-source.json') "$env:RUNNER_TEMP/PresentMon-Soak-Source.json"}
        }
        if($s.ExitCode -ne 0 -or !$done.passed){throw 'Full/short qualification as labelled was not met'}
        if($mode -ceq 'full'){
          $source=Join-Path $root 'long-source.json'
          python -B "$PSScriptRoot/verify_long.py" (Join-Path $root 'done.json') $source "$env:RUNNER_TEMP/PresentMon-Soak-Source-Audit.json"
          if($LASTEXITCODE){throw 'Independent arithmetic / focus / stall / coverage did not match'}
        }
        $results+=@{scenario=$mode;resource_observations=$readings;receipt=$done;trace_absent=$true;provider_quiescent=$true;guard_exited=$true}
      }else{$results+=@{scenario=$mode;trace_absent=$true;provider_quiescent=$true;guard_exited=$true;target_survived=$true}}
      Stage 'arm-complete';[IO.File]::Delete($armPath);$held.guard.Dispose();$held.provider.Dispose()
    }finally{if(!$s.HasExited){$s.Kill($false);[void]$s.WaitForExit(3000)};$s.Dispose()}
  }finally{if(!$r.HasExited){[void]$r.CloseMainWindow();if(!$r.WaitForExit(2000)){$r.Kill($false);[void]$r.WaitForExit(2000)}};$r.Dispose()}
}
@{scope=$(if($full){'hosted synthetic WARP, full 600s CLI timing, natural end, forced own-window minimization/stall, separate real parent crash; not physical gameplay'}else{'hosted synthetic configured 10m; timed cut at 43s; not a 600s soak'});invalid_owner_refused=$foreignRefused;results=$results}|ConvertTo-Json -Depth 6|Set-Content "$env:RUNNER_TEMP/PresentMon-LongProof.json"
