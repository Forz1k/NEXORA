# Exact original 428-frame K replay. Same two isolated worktrees, fixture, typography, and gate; no performance arms.
$ErrorActionPreference='Stop'
$root=(Get-Location).Path;$run=$env:GITHUB_SHA
$k='e474b119d70181064c284e8b1d03305121464fd9';$kt='d2736f1043e41fd55a99d9a20d39f8bcd49598c8';$branch='refs/heads/feature/gaming-hub-v1-island-snapshot'
if($env:GITHUB_REF -cin @('refs/heads/feature/gaming-hub-v5-live-alerts','refs/heads/feature/gaming-hub-v7-frame-chart','refs/heads/feature/gaming-hub-v8-lifecycle','refs/heads/feature/gaming-hub-v9-profile-insights','refs/heads/feature/gaming-hub-v10-foreground-lease','refs/heads/feature/gaming-hub-v11-hardware-and-reports','refs/heads/feature/gaming-hub-v13-device-slots','refs/heads/feature/gaming-hub-v14-integration-qualification','refs/heads/feature/gaming-hub-v1-1-physical-visual')){$branch=$env:GITHUB_REF}
if($env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_ACTIONS -cne 'true' -or $env:GITHUB_EVENT_NAME -cne 'push' -or $env:GITHUB_REF -cne $branch -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:RUNNER_ARCH -cne 'X64' -or $run -cnotmatch '^[0-9a-f]{40}$' -or (git rev-parse HEAD).Trim() -cne $run -or @(git status --porcelain --untracked-files=all).Count){throw 'Wrong hosted scope'}
foreach($e in 'RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER','NEXORA_ISLAND_PROFILE_319','NEXORA_ISLAND_PROFILE_318'){if([Environment]::GetEnvironmentVariable($e)){throw "Unexpected override $e"}}
git merge-base --is-ancestor $k HEAD
if($LASTEXITCODE -or (git rev-parse "${k}^{tree}").Trim() -cne $kt -or $PSVersionTable.PSVersion -lt [Version]'7.4'){throw 'Pinned K/PS not established'}
python -B ./tests/benchmark/island319/narrow/build_fixture.py --check
if($LASTEXITCODE){throw 'Shared test fixture differs from committed K-derived recipe'}
. (Join-Path $PSScriptRoot '../benchmark/island316/process.ps1')
$export=Join-Path $env:RUNNER_TEMP 'nx319-narrow-data';[void](New-Item -ItemType Directory -Path $export)
$orig=$env:LOCALAPPDATA;$src=@{};$exes=@{};$bins=@{};$pins=@{k=$k;cand=$run}
$pfx='native/crates/nexora-host/src/tray/island';$geometry=$null
@{candidate=$run;candidate_tree=(git rev-parse 'HEAD^{tree}').Trim();k=$k;k_tree=$kt;providers='OFF';physical='NOT_RUN';run=$env:GITHUB_RUN_ID;method='428 controlled synthetic own-HWND fixed frames; BGRA bytes + control metadata';compiler=(rustc +1.100.1 -Vv|Out-String).Trim()}|ConvertTo-Json|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'environment.json')
python -B ./tests/gaming-island/fixture_identity.py
if($LASTEXITCODE){throw 'Fixed QA recipe changed outside branch binding'}
foreach($v in 'k','cand'){
 $source=Join-Path $env:RUNNER_TEMP "nx319-narrow-source-$v";$src[$v]=$source
 if(Test-Path -LiteralPath $source){throw 'Fresh source required'}
 git -c core.autocrlf=false worktree add --detach $source $pins[$v];if($LASTEXITCODE -or (git -C $source rev-parse HEAD).Trim() -cne $pins[$v] -or @(git -C $source status --porcelain).Count){throw 'Exact source not established'}
 $historical=(git rev-parse "${k}:$pfx/perf_qa.rs").Trim()
 $candidateProbe=(git -C $source rev-parse "HEAD:$pfx/perf_qa.rs").Trim()
 if($candidateProbe -cne $historical){
   if($v -cne 'cand' -or $branch -cnotin @('refs/heads/feature/gaming-hub-v14-integration-qualification','refs/heads/feature/gaming-hub-v1-1-physical-visual') -or $historical -cne '220cd3156ccef267acc4e7a5f43f834014f4784d'){throw 'Product source modified underlying historical fixture'}
   # Only this exact integration gate allows reproducible rustfmt output of the unchanged historical probe.
   # The replay still overlays the ORIGINAL unmodified fixture on both arms.
   $formatted=Join-Path $env:RUNNER_TEMP 'nx-gh14-original-perf-formatted.rs'
   if(Test-Path -LiteralPath $formatted){throw 'Fresh formatted witness required'}
   git cat-file blob "${k}:$pfx/perf_qa.rs" > $formatted
   if($LASTEXITCODE -or (git hash-object --no-filters $formatted).Trim() -cne $historical){throw 'Historical fixture bytes changed'}
   rustfmt +1.100.1 --edition 2024 --config skip_children=true,newline_style=Unix $formatted
   if($LASTEXITCODE -or (git hash-object --no-filters $formatted).Trim() -cne '8a0191419d653a717d715b74c9da55a2d1010aa8' -or $candidateProbe -cne '8a0191419d653a717d715b74c9da55a2d1010aa8'){throw 'Exact mechanical formatting differed'}
   Remove-Item -LiteralPath $formatted
 }
 $refs=@{'perf_qa.rs'='perf_qa.rs';'perf_319_narrow.rs'='scope.rs';'handoff_318_qa.rs'='handoff_318_qa.rs'}
 foreach($name in $refs.Keys){
   $blob="${run}:tests/benchmark/island319/narrow/$($refs[$name])"
   if($name -ceq 'handoff_318_qa.rs'){$blob="${run}:tests/gaming-island/fixed_qa.rs"}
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
