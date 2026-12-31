# Narrow numeric profiling ONLY. Baseline sources and renderer work stay pinned;
# neither binary/measurement is the ordinary final timing arm.
$ErrorActionPreference='Stop'
$root=(Get-Location).Path;$head=$env:GITHUB_SHA
if($env:GITHUB_ACTIONS -cne 'true' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or
   $env:GITHUB_REF -cne 'refs/heads/design/island-3-1-9-measured-performance-recovery' -or $env:GITHUB_EVENT_NAME -cne 'push' -or
   $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:RUNNER_ARCH -cne 'X64' -or
   $head -cnotmatch '^[0-9a-f]{40}$' -or (git rev-parse HEAD).Trim() -cne $head -or @(git status --porcelain=v1 --untracked-files=all).Count){throw 'Unexpected hosted profile scope'}
foreach($k in 'RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER'){if([Environment]::GetEnvironmentVariable($k)){throw "Unexpected compiler override: $k"}}
$f='209b5d015b7a6e231658c9d0a91253891e5d94cf';$ft='29840dc00f0619136f404a124f953dd90235c77c'
$b='fa8a72726ecb59a65a612118d5a50139c355ebe4';$bt='dcee321372c09c169b44b8daf6d744ed903fd12b'
$k='e474b119d70181064c284e8b1d03305121464fd9';$kt='d2736f1043e41fd55a99d9a20d39f8bcd49598c8'
foreach($pin in @(@($f,$ft),@($b,$bt),@($k,$kt))){git merge-base --is-ancestor $pin[0] $head;if($LASTEXITCODE -or (git rev-parse "$($pin[0])^{tree}").Trim() -cne $pin[1]){throw 'Wrong pinned ancestry'}}
$export=Join-Path $env:RUNNER_TEMP 'nx319-profile-data';[void](New-Item -ItemType Directory -Path $export)
. (Join-Path $PSScriptRoot '../../island316/process.ps1')
$trees=@{f=$f;v316=$b;k=$k};$treeHash=@{f=$ft;v316=$bt;k=$kt};$src=@{};$exes=@{};$bins=@{};$geometry=$null
$pins=Get-Content -Raw (Join-Path $PSScriptRoot 'pins.json')|ConvertFrom-Json -AsHashtable
$overlayTrees=$pins.trees;$overlayHashes=$pins.sha256
$prefix='native/crates/nexora-host/src/tray/island/'
$names='behavior.rs','glass.rs','layer.rs','liquid.rs','mod.rs','morph_text.rs','paint.rs','perf_qa.rs','profile_qa.rs','typography.rs'
$originalAppData=$env:LOCALAPPDATA;if(!$originalAppData){throw 'Missing compiler profile'}
Add-Type -AssemblyName System.Windows.Forms
$rect=[Windows.Forms.Screen]::PrimaryScreen.Bounds
$plan=(powercfg /getactivescheme|Out-String).Trim();if($LASTEXITCODE){$plan='UNAVAILABLE'}
@{run_sha=$head;run_tree=(git rev-parse 'HEAD^{tree}').Trim();refs=$trees;trees=$treeHash;branch=$env:GITHUB_REF;run=$env:GITHUB_RUN_ID;attempt=$env:GITHUB_RUN_ATTEMPT;runner_image=$env:ImageOS;image_version=$env:ImageVersion;os=[Environment]::OSVersion.VersionString;compiler=(rustc +1.100.1 -Vv|Out-String).Trim();cargo=(cargo +1.100.1 -V);capture='OFF';power_plan=$plan;screen=@{width=$rect.Width;height=$rect.Height};order='v316/f/k then k/f/v316';phase_counts=@{open_close=12;tabs=10;reversals=6;routes=5;cycles_per_route=3;rgb08_ms=2200;rgb09_ms=2200};measure='instrumented own synchronous thread inclusive/exclusive WALL only; process kernel+user CPU separate; no display FPS; empty-probe overhead not globally subtracted';physical='NOT_RUN'}|ConvertTo-Json -Depth 5|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'environment.json')
foreach($v in 'v316','f','k'){
    $source=Join-Path $env:RUNNER_TEMP "nx319-profile-source-$v";$src[$v]=$source
    if(Test-Path -LiteralPath $source){throw 'Fresh source required'}
    git -c core.autocrlf=false worktree add --detach $source $trees[$v];if($LASTEXITCODE){throw 'Pinned worktree failed'}
    if((git -C $source rev-parse HEAD).Trim() -cne $trees[$v] -or (git -C $source rev-parse 'HEAD^{tree}').Trim() -cne $treeHash[$v] -or @(git -C $source status --porcelain).Count){throw 'Source not pristine'}
    # Read exact committed bytes, independent of Windows checkout EOL settings.
    if($PSVersionTable.PSVersion -lt [Version]'7.4'){throw 'Native byte-preserving redirection required'}
    $patch=Join-Path $export "overlay-$v.patch"
    git cat-file blob "${head}:tests/benchmark/island319/profile/$v.patch" > $patch
    if($LASTEXITCODE -or (Get-FileHash $patch -Algorithm SHA256).Hash.ToLowerInvariant() -cne $overlayHashes[$v]){throw 'Wrong exact overlay bytes'}
    git -C $source -c core.autocrlf=false apply --unidiff-zero --index --check -- $patch;if($LASTEXITCODE){throw 'Patch does not exactly apply'}
    git -C $source -c core.autocrlf=false apply --unidiff-zero --index -- $patch;if($LASTEXITCODE){throw 'Profile overlay failed'}
    $wanted=@($names|ForEach-Object{"$prefix$_"});if($v -ceq 'v316'){$wanted+=@("${prefix}perf_316_scope.rs","${prefix}perf_317_scope.rs")}
    $changed=@(git -C $source diff --cached --name-only HEAD);if($changed.Count -ne $wanted.Count -or @(Compare-Object $changed $wanted -CaseSensitive).Count){throw 'Wrong instrument overlay inventory'}
    git -C $source diff --quiet;if($LASTEXITCODE){throw 'Unexpected unstaged source edits'}
    $stagedTree=(git -C $source write-tree).Trim();if($LASTEXITCODE -or $stagedTree -cne $overlayTrees[$v]){throw 'Wrong staged overlay tree'}
    $patchCopy=$patch
    $target=Join-Path $env:RUNNER_TEMP "nx319-profile-target-$v";if(Test-Path -LiteralPath $target){throw 'Fresh target required'}
    Push-Location -LiteralPath $source
    try{
      $old=[Environment]::GetEnvironmentVariable('CARGO_INCREMENTAL','Process')
      try{$env:CARGO_INCREMENTAL='0';$messages=@(cargo +1.100.1 test --release --no-run --locked --offline --manifest-path native/media-experiment/Cargo.toml --bin nexora-host --target x86_64-pc-windows-msvc --target-dir $target --message-format=json --color never);$rc=$LASTEXITCODE}
      finally{[Environment]::SetEnvironmentVariable('CARGO_INCREMENTAL',$old,'Process')}
      if($rc){$messages|Out-Host;throw "Profile build failed $v"}
      $exe=Resolve-OwnedTestExecutable $messages $source $target
      $bins[$v]=@{sha256=(Get-FileHash $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant();bytes=$exe.Length;commit=$trees[$v];tree=$treeHash[$v];staged_overlay_tree=$stagedTree;overlay_sha256=(Get-FileHash $patchCopy -Algorithm SHA256).Hash.ToLowerInvariant()};$exes[$v]=$exe
    }finally{Pop-Location}
}
$bins|ConvertTo-Json -Depth 4|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'binaries.json')
$oldProfile=[Environment]::GetEnvironmentVariable('NEXORA_ISLAND_PROFILE_319','Process')
try{
  $env:NEXORA_ISLAND_PROFILE_319='1'
  foreach($slot in 'profile-ab','profile-ba'){
    $order=if($slot -ceq 'profile-ab'){'v316','f','k'}else{'k','f','v316'}
    foreach($v in $order){
      $local=Join-Path $env:RUNNER_TEMP "nx319-profile-local-$slot-$v"
      $text=Invoke-OwnedPerfBinary $exes[$v] $src[$v] $local $v $slot
      if($env:LOCALAPPDATA -cne $originalAppData -or (Get-FileHash $exes[$v].FullName).Hash.ToLowerInvariant() -cne $bins[$v].sha256){throw 'Driver profile or executable changed'}
      if($text -cnotmatch "NX319_PROFILE_SOURCE variant=$v slot=$slot commit=$($trees[$v]) tree=$($treeHash[$v]) run=$head" -or
        $text -cnotmatch 'NX319_PROFILE_WORK routes=5 cycles_each=3 rgb08_ms=2200 rgb09_ms=2200 capture=OFF providers=OFF' -or
        $text -cnotmatch 'NX319_PROFILE_COMPLETE cycles=12 tabs=10 reversals=6 presents=\d+ desktop=NOT_CAPTURED providers=OFF capture=OFF' -or
        $text -cnotmatch 'test result: ok\. 1 passed; 0 failed' -or $text -cnotmatch 'NX315_PERF_GEOMETRY dpi=(\d+) compact=(\d+x\d+) expanded=(\d+x\d+)'){throw "Profile workload not established $slot $v"}
      $now=$Matches[0];if($now -cnotmatch '^NX315_PERF_GEOMETRY dpi=96 ' -or ($geometry -and $geometry -cne $now)){throw 'Viewport/DPI mismatch'};$geometry=$now
    }
  }
}finally{[Environment]::SetEnvironmentVariable('NEXORA_ISLAND_PROFILE_319',$oldProfile,'Process')}
python tests/benchmark/island319/profile/reduce.py $export;if($LASTEXITCODE){throw 'Profile reduction failed'}
$rows=@(Get-ChildItem -LiteralPath $export -File -Recurse | ForEach-Object{@{name=[IO.Path]::GetRelativePath($export,$_.FullName).Replace('\','/');bytes=$_.Length;sha256=(Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}})
@{run_sha=$head;run_tree=(git rev-parse 'HEAD^{tree}').Trim();source='exact instrumented K/F/V316 test overlays; non-timing-arm synchronous wall profile and separate process CPU';capture='OFF';physical='NOT_RUN';files=$rows}|ConvertTo-Json -Depth 6|Set-Content -Encoding utf8 -LiteralPath (Join-Path $export 'manifest.json')
