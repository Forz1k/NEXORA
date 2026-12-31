# V318 final UNINSTRUMENTED timing: V316 and F each compared against the exact candidate.
$ErrorActionPreference='Stop'
$root=(Get-Location).Path;$head=$env:GITHUB_SHA
$base='fa8a72726ecb59a65a612118d5a50139c355ebe4';$bt='dcee321372c09c169b44b8daf6d744ed903fd12b'
$f='209b5d015b7a6e231658c9d0a91253891e5d94cf';$ft='29840dc00f0619136f404a124f953dd90235c77c'
if($env:GITHUB_ACTIONS -cne 'true' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or
   $env:GITHUB_REF -cne 'refs/heads/design/island-3-1-8-visual-performance' -or $env:GITHUB_EVENT_NAME -cne 'push' -or
   $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:RUNNER_ARCH -cne 'X64' -or
   $head -cnotmatch '^[0-9a-f]{40}$' -or (git rev-parse HEAD).Trim() -cne $head -or @(git status --porcelain=v1 --untracked-files=all).Count){throw 'Unexpected hosted comparison scope'}
foreach($k in 'RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER','NEXORA_ISLAND_PROFILE_318'){if([Environment]::GetEnvironmentVariable($k)){throw "Unexpected instrumentation/compiler override: $k"}}
foreach($pin in @(@{head=$base;tree=$bt},@{head=$f;tree=$ft})){
 git merge-base --is-ancestor $pin.head $head;if($LASTEXITCODE -or (git rev-parse "$($pin.head)^{tree}").Trim() -cne $pin.tree){throw 'Exact source ancestry missing'}
}
$export=Join-Path $env:RUNNER_TEMP 'nx318-timing-data';[void](New-Item -ItemType Directory -Path $export)
. (Join-Path $PSScriptRoot '../island316/process.ps1')
$originalAppData=$env:LOCALAPPDATA;if(!$originalAppData){throw 'Missing compiler profile'}
$trees=@{v316=$base;f=$f;cand=$head};$treeHash=@{v316=$bt;f=$ft;cand=(git rev-parse 'HEAD^{tree}').Trim()};$staged=@{cand=$treeHash.cand};$overlaySha=@{cand='NOT_APPLICABLE_CLEAN'}
$src=@{cand=$root};$exes=@{};$bins=@{};$geometry=$null
$dir='native/crates/nexora-host/src/tray/island';$overlay=@("$dir/perf_316_scope.rs","$dir/perf_317_scope.rs","$dir/perf_318_scope.rs","$dir/perf_qa.rs")
foreach($v in 'v316','f'){
 $source=Join-Path $env:RUNNER_TEMP "nx318-timing-source-$v";$src[$v]=$source
 if(Test-Path -LiteralPath $source){throw 'Fresh baseline source required'}
 git -c core.autocrlf=false worktree add --detach $source $trees[$v];if($LASTEXITCODE){throw 'Exact baseline checkout failed'}
 if((git -C $source rev-parse HEAD).Trim() -cne $trees[$v] -or (git -C $source rev-parse 'HEAD^{tree}').Trim() -cne $treeHash[$v] -or @(git -C $source status --porcelain).Count){throw 'Baseline not pristine'}
 git -c core.autocrlf=false -C $source restore "--source=$head" --staged --worktree -- $overlay;if($LASTEXITCODE){throw 'Exact test-only timing overlay failed'}
 $want=if($v -ceq 'v316'){$overlay}else{@("$dir/perf_316_scope.rs","$dir/perf_318_scope.rs","$dir/perf_qa.rs")}
 $changed=@(git -C $source diff --cached --name-only HEAD);if($changed.Count -ne $want.Count -or @(Compare-Object $changed $want -CaseSensitive).Count){throw 'Unexpected baseline test overlay inventory'}
 foreach($path in $overlay){if((git -C $source rev-parse ":$path").Trim() -cne (git rev-parse "${head}:$path").Trim()){throw 'Timing fixture differs across arms'}}
 git -C $source diff --quiet;if($LASTEXITCODE){throw 'Unstaged baseline changes'}
 $staged[$v]=(git -C $source write-tree).Trim();if($LASTEXITCODE -or $staged[$v] -cnotmatch '^[0-9a-f]{40}$'){throw 'Cannot record staged overlay tree'}
 $p=Join-Path $export "overlay-$v.patch";git -C $source diff --cached --binary --no-ext-diff "--output=$p" HEAD;if($LASTEXITCODE){throw 'Could not materialize exact baseline overlay'}
 $overlaySha[$v]=(Get-FileHash $p -Algorithm SHA256).Hash.ToLowerInvariant()
}
Add-Type -AssemblyName System.Windows.Forms
$rect=[Windows.Forms.Screen]::PrimaryScreen.Bounds;$plan=(powercfg /getactivescheme|Out-String).Trim();if($LASTEXITCODE){$plan='UNAVAILABLE'}
@{candidate=$head;tree=$treeHash.cand;v316=$base;v316_tree=$bt;f=$f;f_tree=$ft;branch=$env:GITHUB_REF;run=$env:GITHUB_RUN_ID;attempt=$env:GITHUB_RUN_ATTEMPT;runner_image=$env:ImageOS;image_version=$env:ImageVersion;os=[Environment]::OSVersion.VersionString;compiler=(rustc +1.100.1 -Vv|Out-String).Trim();cargo=(cargo +1.100.1 -V);capture='OFF';profile_instrumentation='OFF';power_plan=$plan;screen=@{width=$rect.Width;height=$rect.Height};order='AB/BA/BA/AB per group';groups=@('baseline','against-f');warmup='one full expand-close per fresh process';phase_counts=@{open_close=100;tabs=50;reversal=12;additional_routes=5;cycles_per_route=5;expanded_rgb08_ms=5500;expanded_rgb09_ms=5500};measure='actual process kernel+user CPU, raw resources, successful own updates; not display FPS';acceptance=@{key_cpu_median_delta_pct_max=5;p95_median_delta_ms_review=1;p99_median_delta_ms_review=1;max_median_delta_ms_review=5;all_pairs_preserved=$true;startup='absolute separately; no automatic pass from short quantized percentage'};physical='NOT_RUN'}|ConvertTo-Json -Depth 5|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'environment.json')
foreach($v in 'v316','f','cand'){
 $target=Join-Path $env:RUNNER_TEMP "nx318-timing-target-$v";if(Test-Path -LiteralPath $target){throw 'Fresh target required'}
 Push-Location -LiteralPath $src[$v]
 try{
  $old=[Environment]::GetEnvironmentVariable('CARGO_INCREMENTAL','Process')
  try{$env:CARGO_INCREMENTAL='0';$messages=@(cargo +1.100.1 test --release --no-run --locked --offline --manifest-path native/media-experiment/Cargo.toml --bin nexora-host --target x86_64-pc-windows-msvc --target-dir $target --message-format=json --color never);$rc=$LASTEXITCODE}
  finally{[Environment]::SetEnvironmentVariable('CARGO_INCREMENTAL',$old,'Process')}
  if($rc){$messages|Out-Host;throw "Build failed $v"}
  $exe=Resolve-OwnedTestExecutable $messages $src[$v] $target
  $bins[$v]=@{sha256=(Get-FileHash $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant();bytes=$exe.Length;commit=$trees[$v];tree=$treeHash[$v];staged_tree=$staged[$v];overlay_sha256=$overlaySha[$v]};$exes[$v]=$exe
 }finally{Pop-Location}
}
$bins|ConvertTo-Json -Depth 4|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'binaries.json')
foreach($config in @(@{name='baseline';base='v316'},@{name='against-f';base='f'})){
 foreach($pair in 'ab1','ba1','ba2','ab2'){
  $order=if($pair.StartsWith('ab')){$config.base,'cand'}else{'cand',$config.base}
  foreach($v in $order){
   $slot="$($config.name)-$pair";$local=Join-Path $env:RUNNER_TEMP "nx318-timing-local-$slot-$v"
   $text=Invoke-OwnedPerfBinary $exes[$v] $src[$v] $local $v $slot
   if($env:LOCALAPPDATA -cne $originalAppData -or (Get-FileHash $exes[$v].FullName).Hash.ToLowerInvariant() -cne $bins[$v].sha256){throw 'Driver profile or executable changed'}
   if($text -cnotmatch "NX318_TIMING_SOURCE slot=$slot variant=$v commit=$($trees[$v]) tree=$($treeHash[$v]) run_sha=$head" -or
      $text -cnotmatch 'NX315_PERF_PASS cycles=100 tabs=50 reversals=12 presents=\d+ desktop=NOT_CAPTURED providers=OFF capture=OFF' -or
      $text -cnotmatch 'NX317_ADDITIONAL_WORK routes=5 cycles_each=5 rgb08_ms=5500 rgb09_ms=5500 capture=OFF providers=OFF' -or
      $text -cnotmatch 'test result: ok\. 1 passed; 0 failed' -or $text -cnotmatch 'NX315_PERF_GEOMETRY dpi=(\d+) compact=(\d+x\d+) expanded=(\d+x\d+)'){throw "Invalid timing arm $slot $v"}
   $now=$Matches[0];if($geometry -and $geometry -cne $now){throw 'Viewport/DPI mismatch'};$geometry=$now
  }
 }
}
python tests/benchmark/island318/analyze.py $export;if($LASTEXITCODE){throw 'Independent raw timing reduction failed'}
# Preserve the existing actual owned 900-second candidate soak; no instrumentation.
&{
 $timedExport=$export;$export=Join-Path $env:RUNNER_TEMP 'nx316-soak-data';[void](New-Item -ItemType Directory -Path $export)
 $local=Join-Path $env:RUNNER_TEMP 'nx316-soak-child';$hash=(Get-FileHash $exes.cand.FullName).Hash.ToLowerInvariant();if($hash -cne $bins.cand.sha256){throw 'Candidate binary changed before soak'}
 $text=Invoke-OwnedPerfBinary $exes.cand $root $local 'cand' 'soak'
 $end=Get-Content -LiteralPath (Join-Path $export 'final.txt') -Raw
 if($end -cnotmatch '^NX316_SOAK_COMPLETE duration_ms=(\d+) cycles=30 layouts=10/10/10 presents=\d+ own_window_closed=YES capture=OFF providers=OFF\s*$' -or [long]$Matches[1] -lt 900000 -or [long]$Matches[1] -ge 913000 -or $text -cnotmatch 'test result: ok\. 1 passed; 0 failed'){throw 'Unfinished bounded soak'}
 if($env:LOCALAPPDATA -cne $originalAppData){throw 'Driver profile changed'}
 python tests/benchmark/island316/soak_summary.py $export;if($LASTEXITCODE){throw 'Invalid raw soak'}
 $meta=@(Get-ChildItem -LiteralPath $export -File -Recurse|ForEach-Object{@{name=[IO.Path]::GetRelativePath($export,$_.FullName).Replace('\','/');bytes=$_.Length;sha256=(Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}})
 @{candidate=$head;tree=$treeHash.cand;exe_sha256=$hash;physical='NOT_RUN';scope='900 s own Island numeric soak; not a claim of long-term leak absence';files=$meta}|ConvertTo-Json -Depth 5|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'manifest.json')
 $export=$timedExport
}
$meta=@(Get-ChildItem -LiteralPath $export -File -Recurse|ForEach-Object{@{name=[IO.Path]::GetRelativePath($export,$_.FullName).Replace('\','/');bytes=$_.Length;sha256=(Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}})
@{candidate=$head;tree=$treeHash.cand;baselines=@{v316=$base;f=$f};groups=2;pairs_per_group=4;arms=16;profile='OFF';physical='NOT_RUN';files=$meta}|ConvertTo-Json -Depth 6|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'manifest.json')
