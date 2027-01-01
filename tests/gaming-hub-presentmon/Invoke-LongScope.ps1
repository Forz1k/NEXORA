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
$scopes=& "$env:SystemRoot/System32/logman.exe" query -ets 2>&1
if($LASTEXITCODE -ne 0 -or ($scopes|Select-String -Quiet 'NEXORA-LIVE-[0-9a-f]{32}')){throw 'Unexpected trace after refused parent; none force-stopped'}
function Witness {
  $arm=Get-Content (Join-Path $root 'arm.json') -Raw|ConvertFrom-Json
  if($arm.trace -cnotmatch '^NEXORA-LIVE-[0-9a-f]{32}$'){throw 'Unexpected trace identity'}
  $guard=Get-Process -Id $arm.guard -ErrorAction Stop
  if($guard.StartTime.ToUniversalTime().ToFileTimeUtc() -ne $arm.guardBorn -or !$guard.Path.Equals("$env:RUNNER_TEMP\stream-final\island\nexora-host.exe",[StringComparison]::OrdinalIgnoreCase)){throw 'Watchdog identity mismatch'}
  $pm=@(Get-Process -Name 'PresentMon-2.6.1-x64' -ErrorAction SilentlyContinue|Where-Object {$_.Path -eq [IO.Path]::GetFullPath($correct)})
  if($pm.Count -ne 1){throw 'Not exactly one owned provider'}
  & "$env:SystemRoot/System32/logman.exe" query $arm.trace -ets |Out-Null
  if($LASTEXITCODE){throw 'Exact trace not running'}
  [void]$guard.Handle;[void]$pm[0].Handle # retain exact process generation across the induced parent crash
  return @{guard=$guard;provider=$pm[0];trace=$arm.trace}
}
$results=@()
foreach($mode in 'bounded','hard-stop'){
  $r=Start-Process $target -PassThru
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
      if($mode -eq 'hard-stop'){
        # Keep the separate watchdog, target and actual PM untouched. Terminate *only* our known process handle.
        $s.Kill($false)
      }
      if(!$s.WaitForExit(55000)){throw 'Studio deadline'}
      if(!$held.guard.WaitForExit(8000) -or $held.guard.ExitCode -ne 0){throw 'Watchdog cleanup failed'}
      if(!$held.provider.WaitForExit(1500)){throw 'Orphaned PresentMon'}
      $all=& "$env:SystemRoot/System32/logman.exe" query -ets 2>&1
      if($LASTEXITCODE -ne 0 -or ($all|Select-String -Quiet -SimpleMatch $held.trace)){throw 'Remaining exact logger or incomplete enumeration'}
      if($r.HasExited){throw 'Target terminated while collector stopped'}
      if($mode -eq 'bounded'){
        $done=Get-Content (Join-Path $root 'done.json') -Raw|ConvertFrom-Json
        if($s.ExitCode -ne 0 -or !$done.passed){throw 'No verified continuous >30s frame interval windows'}
        $results+=@{scenario=$mode;receipt=$done;trace_absent=$true;provider_quiescent=$true;guard_exited=$true}
      }else{$results+=@{scenario=$mode;trace_absent=$true;provider_quiescent=$true;guard_exited=$true;target_survived=$true}}
      [IO.File]::Delete($armPath);$held.guard.Dispose();$held.provider.Dispose()
    }finally{if(!$s.HasExited){$s.Kill($false);[void]$s.WaitForExit(3000)};$s.Dispose()}
  }finally{if(!$r.HasExited){[void]$r.CloseMainWindow();if(!$r.WaitForExit(2000)){$r.Kill($false);[void]$r.WaitForExit(2000)}};$r.Dispose()}
}
@{scope='hosted disposable synthetic 10-min configured lease; timed manual cut after 43s; no physical game';invalid_owner_refused=$foreignRefused;results=$results}|ConvertTo-Json -Depth 6|Set-Content "$env:RUNNER_TEMP/PresentMon-LongProof.json"
