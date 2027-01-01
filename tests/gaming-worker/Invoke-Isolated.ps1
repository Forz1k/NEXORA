# A single disposable v19 QA profile with an unattachable synthetic display.
# Verifies absence of Studio during a real process session. Never contacts an existing tray.
param([Parameter(Mandatory)][string]$Root,[Parameter(Mandatory)][string]$Fixture)
$ErrorActionPreference='Stop'
if($env:OS -cne 'Windows_NT' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:GITHUB_REF -cne 'refs/heads/feature/gaming-hub-v5-live-alerts' -or $env:NEXORA_OWN_WORKER_MENU_QA -cne '1'){throw 'Only isolated CI'}
$rootPath=(Resolve-Path $Root).Path
if(([IO.DirectoryInfo]::new($rootPath)).Parent.FullName -ine [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -or ([IO.DirectoryInfo]::new($rootPath)).Name -cnotmatch '^NEXORA-v19-desktop-[0-9a-f]{32}$'){throw 'Not a V19 isolated profile'}
$profilePath=Join-Path $rootPath 'profile'
if(Test-Path $profilePath){throw 'Fresh profile required'}
[void][IO.Directory]::CreateDirectory($profilePath)
$stage=[Collections.Generic.List[string]]::new()
function Mark([string]$code){$stage.Add($code);Write-Host $code}
function Until([scriptblock]$test,[int]$seconds){
  $sw=[Diagnostics.Stopwatch]::StartNew()
  while($sw.Elapsed.TotalSeconds -lt $seconds){if((& $test)){return};Start-Sleep -Milliseconds 200}
  throw ('Timeout after stage '+($stage -join ','))
}
function NewText([string]$leaf,[string]$data){[IO.File]::WriteAllText((Join-Path $profilePath $leaf),$data,[Text.UTF8Encoding]::new($false))}
$cards=@('clock','cpu','ram','gpu','vram')|ForEach-Object{[ordered]@{Kind=$_;Display='Unattached synthetic display';X=5;Y=5;Scale=80;Locked=$true}}
NewText 'desktop-widgets-v1.json' (ConvertTo-Json -InputObject @($cards) -Compress)
NewText 'desktop-widgets-worker-v19.txt' ('NEXORA-WIDGETS-V19:'+(Get-FileHash (Join-Path $profilePath 'desktop-widgets-v1.json')).Hash)
NewText 'v19-desktop-qa.scope' 'V19-SYNTHETIC-SECONDARY'
$fixturePath=(Resolve-Path $Fixture).Path
if([IO.Path]::GetFileName($fixturePath) -cne 'NexoraHubTestOnly.exe'){throw 'Not our fixture'}
$grant=[guid]::NewGuid().ToString()
$lib=[ordered]@{Games=@([ordered]@{Name='Synthetic background session';Executable=$fixturePath;Auto=$false;AlternateExecutable=$null;RecordSessions=$true;WorkerGrant=$grant});History=@()}
NewText 'gaming-library-v1.json' ($lib|ConvertTo-Json -Depth 6 -Compress)
$exe=(Resolve-Path (Join-Path $rootPath 'app-local/Nexora.exe')).Path
$runtime=(Resolve-Path (Join-Path $rootPath 'app-local/native-runtime/nexora-host.exe')).Path
$studio=$game=$hostProcess=$workerProcess=$null;$duration=$null;$workerStopped=$false;$hostStopped=$false
try{
  $studio=Start-Process $exe -ArgumentList '--desktop-studio-v19-qa' -PassThru
  Mark 'ISOLATED_STUDIO_STARTED'
  Until {@(Get-CimInstance Win32_Process -Filter "Name='nexora-host.exe' and ParentProcessId=$($studio.Id)"|Where-Object {$_.ExecutablePath -ieq $runtime}).Count -eq 1} 22
  $owned=@(Get-CimInstance Win32_Process -Filter "Name='nexora-host.exe' and ParentProcessId=$($studio.Id)"|Where-Object {$_.ExecutablePath -ieq $runtime})
  if($owned.Count -ne 1){throw 'Exact isolated native parent absent'}
  $hostProcess=[Diagnostics.Process]::GetProcessById([int]$owned[0].ProcessId);[void]$hostProcess.SafeHandle
  if($hostProcess.MainModule.FileName -ine $runtime -or $hostProcess.StartTime.ToUniversalTime() -lt $studio.StartTime.ToUniversalTime()){throw 'Wrong native generation'}
  Until {@(Get-CimInstance Win32_Process -Filter "Name='Nexora.exe' and ParentProcessId=$($hostProcess.Id)"|Where-Object {$_.ExecutablePath -ieq $exe -and $_.CommandLine -match '--desktop-worker-v19-qa"?$'}).Count -eq 1} 25
  $workers=@(Get-CimInstance Win32_Process -Filter "Name='Nexora.exe' and ParentProcessId=$($hostProcess.Id)"|Where-Object {$_.ExecutablePath -ieq $exe -and $_.CommandLine -match '--desktop-worker-v19-qa"?$'})
  if($workers.Count -ne 1){throw 'Exact worker absent'}
  $workerProcess=[Diagnostics.Process]::GetProcessById([int]$workers[0].ProcessId);[void]$workerProcess.SafeHandle
  if($workerProcess.MainModule.FileName -ine $exe -or $workerProcess.StartTime.ToUniversalTime() -lt $hostProcess.StartTime.ToUniversalTime()){throw 'Wrong worker generation'}
  Until {Test-Path (Join-Path $profilePath 'gaming-hub-worker-owner-v1.lock')} 15
  Mark 'EXACT_NATIVE_WORKER'
  [void]$studio.CloseMainWindow();if(!$studio.WaitForExit(8000)){throw 'Synthetic Studio did not close normally'}
  Mark 'STUDIO_CLOSED'
  $game=Start-Process $fixturePath -ArgumentList '--synthetic-worker-observation' -PassThru
  if(!$game.WaitForExit(24000) -or $game.ExitCode -ne 0){throw 'Game stand-in exit'}
  Mark 'SYNTHETIC_PROCESS_NATURAL_EXIT'
  $inbox=Join-Path $profilePath 'gaming-hub-worker-receipts-v1.json'
  Until {Test-Path $inbox} 17
  $q=[IO.File]::ReadAllText($inbox)|ConvertFrom-Json
  if($q.Schema -ne 1 -or @($q.Items).Count -ne 1 -or $q.Items[0].Grant -ne $grant -or (Test-Path (Join-Path $profilePath 'gaming-hub-history-v1.json'))){throw 'Worker receipt or writer boundary'}
  $r=$q.Items[0].Row
  if($r.Game -cne 'Synthetic background session' -or $r.End -ne 1 -or $r.ElapsedSeconds -lt 7 -or $r.ElapsedSeconds -gt 24 -or $r.ForegroundSeconds -ne 0){throw 'Unexpected observed metadata'}
  $duration=$r.ElapsedSeconds;Mark 'DURABLE_BACKGROUND_END'
  if(!$studio.HasExited -or $hostProcess.HasExited){throw 'Lifetime boundary'}
}finally{
  if($null-ne $game){if(!$game.HasExited){$game.Kill()};$game.Dispose()}
  if($null-ne $studio){if(!$studio.HasExited){[void]$studio.CloseMainWindow();if(!$studio.WaitForExit(2000)){$studio.Kill()}};$studio.Dispose()}
  try{
    if($null-ne $hostProcess){
      if(!$hostProcess.HasExited){$hostProcess.Kill()};$hostStopped=$hostProcess.WaitForExit(5000)
    }
    if($null-ne $workerProcess){$workerStopped=$workerProcess.WaitForExit(5000)}
    if($hostStopped -and $workerStopped){Mark 'OWN_HOST_AND_WORKER_EXIT_CONFIRMED'}
  }finally{
    if($null-ne $workerProcess){$workerProcess.Dispose()};if($null-ne $hostProcess){$hostProcess.Dispose()}
    [ordered]@{schema=1;stages=$stage.ToArray();elapsed_observed_seconds=$duration;verified_host_exited=$hostStopped;verified_worker_exited=$workerStopped;real_game=$false;physical=$false;fps_collected=$false}|ConvertTo-Json|Set-Content (Join-Path $env:RUNNER_TEMP 'GamingHub-Worker-Proof.json')
  }
  if(!$workerStopped -or !$hostStopped){throw 'Exact isolated host and owned worker closure unconfirmed'}
}
