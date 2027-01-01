[CmdletBinding()]param([string]$Renderer)
$ErrorActionPreference='Stop'
$race=$env:GITHUB_REF -cin @('refs/heads/feature/gaming-hub-v12-clean-prefix','refs/heads/feature/gaming-hub-v1-1-physical-visual')
$history=$env:GITHUB_REF -ceq 'refs/heads/feature/gaming-hub-v11-hardware-and-reports'
if(!$IsWindows -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or (!$race -and !$history -and $env:GITHUB_REF -cne 'refs/heads/feature/gaming-hub-v10-foreground-lease') -or $env:GITHUB_EVENT_NAME -cne 'push' -or $env:NexoraPresentMonLongQa -or $env:NexoraPresentMonV2Qa -or $env:RUSTFLAGS){throw 'Only boxed ordinary profile fixture permitted'}
$dir=Join-Path $env:RUNNER_TEMP 'NX-Gaming-Profile-QA'
if(Test-Path $dir){throw 'Fresh fixture required'}
[void](New-Item $dir -ItemType Directory)
$target=Join-Path $dir 'NexoraSyntheticPresent.exe';Copy-Item -LiteralPath $Renderer -Destination $target
$studio=(Resolve-Path "$env:RUNNER_TEMP/gh10-final/Nexora.exe").Path
$guard=(Resolve-Path "$env:RUNNER_TEMP/gh10-final/island/nexora-host.exe").Path
$provider=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'NEXORA-PresentMon/PresentMon-2.6.1-x64.exe'
if($env:NEXORA_GAMING_ISLAND_LINK_QA -or $env:NEXORA_GAMING_30S_PROOF){throw 'Another fixture active'}
$stages=@()
function Step($phase,$data){
 $script:stages+=@{phase=$phase;utc=[DateTimeOffset]::UtcNow.ToString('o');data=$data}
 [IO.File]::WriteAllText("$env:RUNNER_TEMP/GamingHub-e10-stages.json",($script:stages|ConvertTo-Json -Depth 7))
}
function WaitFile($file,$owner,$sec){
 $sw=[Diagnostics.Stopwatch]::StartNew()
 while(!(Test-Path -LiteralPath $file) -and !$owner.HasExited -and $sw.Elapsed.TotalSeconds -lt $sec){Start-Sleep -Milliseconds 150}
 if(!(Test-Path -LiteralPath $file)){throw ('Missing marker '+[IO.Path]::GetFileName($file))}
}
Add-Type -TypeDefinition @'
using System;using System.Runtime.InteropServices;
public static class OwnWarpWindow10 {
 [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
 [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
 public static bool IsOwnForeground(IntPtr h,int e){return h!=IntPtr.Zero && e>0 && GetForegroundWindow()==h && GetWindowThreadProcessId(h,out uint p)!=0 && p==e;}
 [DllImport("user32.dll",EntryPoint="PostMessageW")]private static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);
 public static void RequestNormalFixtureExit(IntPtr h,int expected){
  if(h==IntPtr.Zero || expected<=0 || GetWindowThreadProcessId(h,out uint p)==0 || p!=expected || !PostMessage(h,0x8000+286,IntPtr.Zero,IntPtr.Zero))
   throw new InvalidOperationException("Exact fixture HWND did not accept its private exit marker");
 }
 [DllImport("user32.dll")]private static extern bool ShowWindowAsync(IntPtr h,int cmd);
 public static bool Minimize(IntPtr h,int expected){uint p;return h!=IntPtr.Zero && expected>0 && GetWindowThreadProcessId(h,out p)!=0 && p==expected && ShowWindowAsync(h,6);}
}
'@
function Witness($owner,$ownTarget){
 for($j=0;$j -lt 65 -and !$owner.HasExited;$j++){
  $children=@(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($owner.Id)" -Property ProcessId,ParentProcessId,ExecutablePath,CommandLine)
  $p=@($children|Where-Object {$_.ExecutablePath -eq $provider});$w=@($children|Where-Object {$_.ExecutablePath -eq $guard})
  if($p.Count -gt 1 -or $w.Count -gt 1){throw 'Duplicate provider/guard'}
  if($p.Count -eq 1 -and $w.Count -eq 1){
   $cmd=$p[0].CommandLine;$m=[regex]::Match($cmd,'(?:^| )--session_name (?<id>NEXORA-LIVE-[0-9a-f]{32})(?: |$)')
   if(!$m.Success -or $cmd -notmatch "(?:^| )--process_id $($ownTarget.Id)(?: |$)" -or $cmd -notmatch '(?:^| )--timed 600(?: |$)' -or $cmd -notmatch '(?:^| )--v1_metrics(?: |$)' -or $cmd -match '--restart_as_admin' -or $w[0].CommandLine -notmatch '(?:^| )--owned-gaming-profile-trace-v1(?: |$)'){throw 'Not exact ordinary 600s profile source'}
   $name=$m.Groups['id'].Value;$proof=Get-ExactTraceProof $name 0
   if($proof.success){
    $watch=Get-Process -Id $w[0].ProcessId;$collector=Get-Process -Id $p[0].ProcessId
    if($watch.Path -ine $guard -or $collector.Path -ine $provider -or $watch.StartTime -lt $owner.StartTime -or $collector.StartTime -lt $owner.StartTime){throw 'Child generation changed'}
    [void]$watch.Handle;[void]$collector.Handle
    return @{trace=$name;watch=$watch;collector=$collector;proof=$proof}
   }
  }
  Start-Sleep -Milliseconds 150
 }
 throw 'No exact live source'
}
Step 'begin' @{fixture_sha=(Get-FileHash $target).Hash;studio_sha=(Get-FileHash $studio).Hash;guard_sha=(Get-FileHash $guard).Hash;provider_sha=(Get-FileHash $provider).Hash}
$ordinaryScopePassed=$false
if($race){
 & "$env:SystemRoot/System32/WindowsPowerShell/v1.0/powershell.exe" -STA -NoProfile -File "$PSScriptRoot/../gaming-hub-profile-v12/Read-OrdinaryControl.ps1" -Studio $studio -Target $target
 $ordinaryScopePassed=($LASTEXITCODE -eq 0);Step 'ordinary-visible-control' @{success=$ordinaryScopePassed;proceed_with_independent_collector_arms=$true}
}
$env:NEXORA_GAMING_PROFILE_LEASE_PROOF='1';$env:NEXORA_ISOLATED_CLIPBOARD_QA='1'
$arms=if($race){,'race'}elseif($history){,'history'}else{@('crash','cycles')}
foreach($arm in $arms){
 $aux=$null
 $env:NEXORA_GAMING_PROFILE_ARM=$arm
 $dst=Join-Path ([IO.Path]::GetTempPath()) ('NEXORA-clipboard-island-'+[Guid]::NewGuid().ToString('N'))
 $s=Start-Process $studio -ArgumentList @('--qa-clipboard-island-package-hosted','--data-dir',('"'+$dst+'"')) -PassThru
 $indices=if($race){@(1,4)}elseif($history){,1}elseif($arm -ceq 'crash'){,0}else{@(1,2,3)}
 try{
  foreach($i in $indices){
   WaitFile (Join-Path $dst "ready-$i.json") $s 24
   $run=Join-Path $dir ('source-'+$i);[void](New-Item $run -ItemType Directory)
   $r=Start-Process $target -PassThru -WorkingDirectory $run;$held=$null;$sw=[Diagnostics.Stopwatch]::StartNew()
   try{
    WaitFile (Join-Path $dst "start-$i.json") $s 28
    $mark=Get-Content -Raw (Join-Path $dst "start-$i.json")|ConvertFrom-Json
    if($r.Id -ne $mark.actual_pid -or $r.StartTime.ToUniversalTime().ToFileTimeUtc() -ne $mark.birth -or $r.Path -ine $target){throw 'Wrong target generation'}
    $held=Witness $s $r;Step "witness-$i" $held.proof
    if($i -eq 0){$s.Kill($false);if(!$s.WaitForExit(5500)){throw 'Only own parent did not stop'}}
    else{
     if($i -eq 1){
      Start-Sleep -Seconds 11;$r.Refresh()
      if($race){
       $focusExe=Join-Path $dir 'NexoraSyntheticFocusE12.exe';Copy-Item -LiteralPath $Renderer -Destination $focusExe
       $aux=Start-Process -FilePath $focusExe -ArgumentList '--focus-only' -PassThru -WorkingDirectory $dir;$fg=$false
       for($k=0;$k -lt 24 -and !$aux.HasExited;$k++){$aux.Refresh();if([OwnWarpWindow10]::IsOwnForeground($aux.MainWindowHandle,$aux.Id)){$fg=$true;break};Start-Sleep -Milliseconds 60}
       if(!$fg){throw 'No positively observed owned alternate foreground; do not treat unknown as background'}
      }elseif(![OwnWarpWindow10]::Minimize($r.MainWindowHandle,$r.Id)){throw 'Own window minimize not confirmed'}
     }
     if($race -and $i -eq 4){
      Start-Sleep -Seconds 11;$r.Refresh()
      [OwnWarpWindow10]::RequestNormalFixtureExit([IntPtr]$r.MainWindowHandle,[int]$r.Id)
      Step 'own-exit-command-accepted-4' @{own_hwnd=$true;expected_process=$true;command='private-end-of-loop'}
      if(!$r.WaitForExit(3500) -or $r.ExitCode -ne 0){throw 'Exact own target did not exit naturally with direct-call evidence'}
     }
     WaitFile (Join-Path $dst "cycle-$i.json") $s $(if($i -eq 3){627}else{34})
     $cycle=Get-Content -Raw (Join-Path $dst "cycle-$i.json")|ConvertFrom-Json
     Copy-Item (Join-Path $dst "cycle-$i.json") "$env:RUNNER_TEMP/GamingHub-e10-cycle-$i.json"
     if(!$cycle.passed){throw ('Product capture did not qualify: '+$cycle.source)}
    }
    if(!$held.watch.WaitForExit(8500) -or $held.watch.ExitCode -ne 0 -or !$held.collector.WaitForExit(1500) -or $r.HasExited -ne ($race -and $i -eq 4)){throw 'Guard/provider or target lifetime invalid'}
    $absent=Get-ExactTraceProof $held.trace 4201;Step "quiescent-$i" @{query=$absent;provider_exit=$held.collector.ExitCode;guard_exit=$held.watch.ExitCode;target_survived=!$r.HasExited;wall_s=$sw.Elapsed.TotalSeconds}
    if(!$absent.success){throw 'Unconfirmed ordinary trace cleanup'}
    if(!$r.HasExited -and (!$r.CloseMainWindow() -or !$r.WaitForExit(5000) -or $r.ExitCode -ne 0)){throw 'Controlled WARP did not close normally'}
    if($i -gt 0){
     WaitFile (Join-Path $dst "bins-$i.json") $s 3
     python -B "$PSScriptRoot/verify_profile.py" $run $dst $i "$env:RUNNER_TEMP/GamingHub-e10-direct-$i.json"
     if($LASTEXITCODE){throw 'Independent DXGI observation did not reconcile'}
    }
   }finally{
    if($aux){if(!$aux.HasExited){$aux.CloseMainWindow()|Out-Null;if(!$aux.WaitForExit(2000)){$aux.Kill($false);[void]$aux.WaitForExit(2000)}};$aux.Dispose();$aux=$null}
    if(!$r.HasExited){$r.CloseMainWindow()|Out-Null;if(!$r.WaitForExit(2000)){$r.Kill($false);[void]$r.WaitForExit(2000)}};$r.Dispose()
    if($held){$held.watch.Dispose();$held.collector.Dispose()}
   }
  }
  if($arm -ne 'crash' -and (!$s.WaitForExit(24000) -or $s.ExitCode -ne 0)){throw 'Ordinary scope did not complete'}
  if($history){
   foreach($file in @('long-report-dark.png','long-report-light.png','long-report.json','long-report.csv','long-reopen.json')){
    $src=Join-Path $dst $file;if(!(Test-Path -LiteralPath $src -PathType Leaf)){throw 'Missing actual report evidence'}
    Copy-Item -LiteralPath $src -Destination (Join-Path $env:RUNNER_TEMP ("GamingHub-E11-"+$file))
   }
   python -B "$PSScriptRoot/../gaming-hub-longreport/verify_reopen.py" $env:RUNNER_TEMP
   if($LASTEXITCODE){throw 'Independent long history/export mismatch'}
  }
 }finally{
  if(!$s.HasExited){$s.Kill($false);[void]$s.WaitForExit(5500)};$s.Dispose()
  if(Test-Path "$dst/e10-resources.json"){Copy-Item "$dst/e10-resources.json" "$env:RUNNER_TEMP/GamingHub-e10-memory-$arm.json"}
 }
}
Step 'finished' @{physical='NOT_RUN';ordinary_package=$true;real_game=$false}
if($race){
 $cycles=@(1,4 | ForEach-Object {Get-Content -Raw "$env:RUNNER_TEMP/GamingHub-e10-cycle-$_.json"|ConvertFrom-Json})
 if($cycles.Count -ne 2 -or @($cycles | Where-Object { !$_.quiet -or !$_.passed -or $_.hard_cancel -or $_.terminal_clear -ne 1}).Count -ne 0){throw 'Terminal handling failed'}
 if(@($cycles|Where-Object {$_.dispatcher_terminal_seen}).Count -eq 0){throw 'No concurrent dispatcher/collector closing callbacks witnessed'}
 if(!$ordinaryScopePassed){throw 'Separate actual ordinary UI scope probe did not qualify; source receipts retained'}
 return
}
if($history){return}
python -B "$PSScriptRoot/verify_profile.py" --memory "$env:RUNNER_TEMP/GamingHub-e10-memory-cycles.json"
if($LASTEXITCODE){throw 'Same-Studio resource series incomplete'}
