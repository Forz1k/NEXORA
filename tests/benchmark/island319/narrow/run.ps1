# Prespecified diagnostic only: same K vs candidate, four AB/BA/BA/AB pairs, 20 identical cycles per route.
$ErrorActionPreference='Stop'
$root=(Get-Location).Path;$run=$env:GITHUB_SHA
$k='e474b119d70181064c284e8b1d03305121464fd9';$kt='d2736f1043e41fd55a99d9a20d39f8bcd49598c8';$branch='refs/heads/design/island-3-1-9-measured-performance-recovery'
if($env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_ACTIONS -cne 'true' -or $env:GITHUB_EVENT_NAME -cne 'push' -or $env:GITHUB_REF -cne $branch -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:RUNNER_ARCH -cne 'X64' -or $run -cnotmatch '^[0-9a-f]{40}$' -or (git rev-parse HEAD).Trim() -cne $run -or @(git status --porcelain --untracked-files=all).Count){throw 'Wrong hosted scope'}
foreach($e in 'RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER','NEXORA_ISLAND_PROFILE_319','NEXORA_ISLAND_PROFILE_318'){if([Environment]::GetEnvironmentVariable($e)){throw "Unexpected override $e"}}
git merge-base --is-ancestor $k HEAD
if($LASTEXITCODE -or (git rev-parse "${k}^{tree}").Trim() -cne $kt -or $PSVersionTable.PSVersion -lt [Version]'7.4'){throw 'Pinned K/PS not established'}
python -B ./tests/benchmark/island319/narrow/build_fixture.py --check
if($LASTEXITCODE){throw 'Shared test fixture differs from committed K-derived recipe'}
. (Join-Path $PSScriptRoot '../../island316/process.ps1')
$export=Join-Path $env:RUNNER_TEMP 'nx319-narrow-data';[void](New-Item -ItemType Directory -Path $export)
$orig=$env:LOCALAPPDATA;$src=@{};$exes=@{};$bins=@{};$pins=@{k=$k;cand=$run}
$pfx='native/crates/nexora-host/src/tray/island';$geometry=$null
Add-Type -AssemblyName System.Windows.Forms
$rect=[Windows.Forms.Screen]::PrimaryScreen.Bounds;$plan=(powercfg /getactivescheme|Out-String).Trim();if($LASTEXITCODE){$plan='UNAVAILABLE'}
@{candidate=$run;candidate_tree=(git rev-parse 'HEAD^{tree}').Trim();k=$k;k_tree=$kt;capture='OFF';providers='OFF';instrumentation='OFF';physical='NOT_RUN';run=$env:GITHUB_RUN_ID;attempt=$env:GITHUB_RUN_ATTEMPT;runner=$env:ImageOS;image_version=$env:ImageVersion;os=[Environment]::OSVersion.VersionString;compiler=(rustc +1.100.1 -Vv|Out-String).Trim();cargo=(cargo +1.100.1 -V);cycle_count=20;order='AB/BA/BA/AB';screen=@{width=$rect.Width;height=$rect.Height};power_plan=$plan;warmup='one Home open/close in each fresh process';method='real owned HWND and kernel+user process CPU in release test binary; ordinary non-test release not measured; unchanged route fixture, no profiling or capture'}|ConvertTo-Json -Depth 4|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'environment.json')
foreach($v in 'k','cand'){
 $source=Join-Path $env:RUNNER_TEMP "nx319-narrow-source-$v";$src[$v]=$source
 if(Test-Path -LiteralPath $source){throw 'Fresh source required'}
 git -c core.autocrlf=false worktree add --detach $source $pins[$v];if($LASTEXITCODE -or (git -C $source rev-parse HEAD).Trim() -cne $pins[$v] -or @(git -C $source status --porcelain).Count){throw 'Exact source not established'}
 if((git -C $source rev-parse "HEAD:$pfx/perf_qa.rs").Trim() -cne (git rev-parse "${k}:$pfx/perf_qa.rs").Trim()){throw 'Product source modified underlying historical fixture'}
 $refs=@{'perf_qa.rs'='perf_qa.rs';'perf_319_narrow.rs'='scope.rs';'handoff_318_qa.rs'='handoff_318_qa.rs'}
 foreach($name in $refs.Keys){
   $blob="${run}:tests/benchmark/island319/narrow/$($refs[$name])"
   $dest=Join-Path $source "$pfx/$name";git cat-file blob $blob > $dest;if($LASTEXITCODE){throw 'Cannot materialize exact fixture blob'}
   git -C $source -c core.autocrlf=false add -- "$pfx/$name";if($LASTEXITCODE -or (git -C $source rev-parse ":$pfx/$name").Trim() -cne (git rev-parse $blob).Trim()){throw 'Fixture blob identity mismatch'}
 }
 $changed=@(git -C $source diff --cached --name-only HEAD)
 if($changed.Count -ne 3 -or @(Compare-Object $changed @("$pfx/perf_qa.rs","$pfx/perf_319_narrow.rs","$pfx/handoff_318_qa.rs") -CaseSensitive).Count){throw 'Wrong source overlay'}
 git -C $source diff --quiet;if($LASTEXITCODE){throw 'Unexpected unstaged source edits'}
 $staged=(git -C $source write-tree).Trim();$tree=(git -C $source rev-parse 'HEAD^{tree}').Trim()
 $patch=Join-Path $export "overlay-$v.patch";git -C $source diff --cached --binary --no-ext-diff "--output=$patch" HEAD
 if($LASTEXITCODE){throw 'Missing exact overlay evidence'}
 $target=Join-Path $env:RUNNER_TEMP "nx319-narrow-target-$v";if(Test-Path -LiteralPath $target){throw 'Fresh target required'}
 Push-Location $source
 try{
  $old=[Environment]::GetEnvironmentVariable('CARGO_INCREMENTAL','Process')
  try{$env:CARGO_INCREMENTAL='0';$messages=@(cargo +1.100.1 test --release --no-run --locked --offline --manifest-path native/media-experiment/Cargo.toml --bin nexora-host --target x86_64-pc-windows-msvc --target-dir $target --message-format=json --color never);$rc=$LASTEXITCODE}
  finally{[Environment]::SetEnvironmentVariable('CARGO_INCREMENTAL',$old,'Process')}
  if($rc){$messages|Out-Host;throw "Build failed $v"}
  $exe=Resolve-OwnedTestExecutable $messages $source $target
  $exes[$v]=$exe;$bins[$v]=@{sha256=(Get-FileHash $exe.FullName).Hash.ToLowerInvariant();bytes=$exe.Length;commit=$pins[$v];tree=$tree;staged_tree=$staged;overlay_sha256=(Get-FileHash $patch).Hash.ToLowerInvariant()}
 }finally{Pop-Location}
}
$bins|ConvertTo-Json -Depth 5|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'binaries.json')
$fixed=Join-Path $env:RUNNER_TEMP 'nx319-fixed';[void](New-Item -ItemType Directory -Path $fixed)
foreach($v in 'k','cand'){
 $local=Join-Path $env:RUNNER_TEMP "nx319-narrow-local-fixed-$v";[void](New-Item -ItemType Directory -Path $local)
 $info=[Diagnostics.ProcessStartInfo]::new();$info.FileName=$exes[$v].FullName;$info.WorkingDirectory=$src[$v];$info.UseShellExecute=$false
 $info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true
 foreach($arg in 'tray::island::liquid_qa::handoff318::owned_handoff_matrix','--exact','--ignored','--test-threads=1','--nocapture'){$info.ArgumentList.Add($arg)}
 $info.Environment['LOCALAPPDATA']=$local;$info.Environment['NEXORA_ISLAND_HOSTED_HWND']='1';$info.Environment['NEXORA_V319_VISUAL_ARM']=$v
 $proc=[Diagnostics.Process]::new();$proc.StartInfo=$info
 try{
  if(!$proc.Start()){throw 'Could not start exact capture process'};$so=$proc.StandardOutput.ReadToEndAsync();$se=$proc.StandardError.ReadToEndAsync()
  $timeout=!$proc.WaitForExit(360000);if($timeout){$proc.Kill($true);$proc.WaitForExit()};$log=$so.GetAwaiter().GetResult();$err=$se.GetAwaiter().GetResult()
  @{arm=$v;exit_code=$proc.ExitCode;timed_out=$timeout;stdout=$log;stderr=$err}|ConvertTo-Json|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export "fixed-$v-process.json")
  if($timeout -or $proc.ExitCode -ne 0 -or $log -cnotmatch "NX319_FIXED_SOURCE slot=fixed arm=$v head=$($pins[$v]) tree=$($bins[$v].tree) run=$run" -or $log -cnotmatch 'NX318_HANDOFF_DONE fixed=240 rgb=180 restrictions=4 reentrant=4 providers=OFF desktop=NOT_CAPTURED OS_DPI=96 controlled_only' -or $log -cnotmatch 'test result: ok\. 1 passed; 0 failed'){$log|Out-Host;$err|Out-Host;throw "Exact fixed fixture failed $v"}
 }finally{$proc.Dispose()}
}
python -B ./tests/benchmark/island319/narrow/compare_fixed.py $fixed (Join-Path $export 'fixed-per-frame.csv')
if($LASTEXITCODE){throw 'Fixed raw pixel/controls regression; narrow not permitted'}
foreach($slot in 'ab1','ba1','ba2','ab2'){
 $order=if($slot.StartsWith('ab')){'k','cand'}else{'cand','k'}
 foreach($v in $order){
  $local=Join-Path $env:RUNNER_TEMP "nx319-narrow-local-$slot-$v"
  $log=Invoke-OwnedPerfBinary $exes[$v] $src[$v] $local $v $slot
  if($env:LOCALAPPDATA -cne $orig -or (Get-FileHash $exes[$v].FullName).Hash.ToLowerInvariant() -cne $bins[$v].sha256){throw 'Unexpected binary or driver profile change'}
  if($log -cnotmatch "NX319_NARROW_SOURCE slot=$slot arm=$v head=$($pins[$v]) tree=$($bins[$v].tree) run=$run" -or $log -cnotmatch 'NX319_NARROW_COMPLETE routes=4 cycles_each=20 presents=\d+ desktop=NOT_CAPTURED providers=OFF capture=OFF' -or $log -cnotmatch 'test result: ok\. 1 passed; 0 failed' -or $log -cnotmatch 'NX315_PERF_GEOMETRY dpi=96 compact=(\d+x\d+) expanded=(\d+x\d+)'){throw 'Incomplete or invalid owned arm'}
  $now=$Matches[0];if($geometry -and $geometry -cne $now){throw 'Different compared viewport'};$geometry=$now
 }
}
python -B ./tests/benchmark/island319/narrow/reduce.py $export;if($LASTEXITCODE){throw 'Narrow reduction failed'}
$meta=@(Get-ChildItem -LiteralPath $export -File -Recurse|ForEach-Object{@{name=[IO.Path]::GetRelativePath($export,$_.FullName).Replace('\','/');bytes=$_.Length;sha256=(Get-FileHash $_.FullName).Hash.ToLowerInvariant()}})
@{run_sha=$run;run_tree=(git rev-parse 'HEAD^{tree}').Trim();base=$k;arms=8;duration='20 identical route cycles';files=$meta}|ConvertTo-Json -Depth 4|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'manifest.json')
