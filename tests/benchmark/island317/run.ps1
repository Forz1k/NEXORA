# V317: compare exact V316 directly against the candidate. NO previous calibration arms.
$ErrorActionPreference='Stop'
$root=(Get-Location).Path;$head=$env:GITHUB_SHA
$base='fa8a72726ecb59a65a612118d5a50139c355ebe4';$bt='dcee321372c09c169b44b8daf6d744ed903fd12b'
if($env:GITHUB_ACTIONS -cne 'true' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or
   $env:GITHUB_REF -cne 'refs/heads/design/island-3-1-7-visual-perfection' -or $env:GITHUB_EVENT_NAME -cne 'push' -or
   $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or $env:RUNNER_ARCH -cne 'X64' -or
   $head -cnotmatch '^[0-9a-f]{40}$' -or (git rev-parse HEAD).Trim() -cne $head -or @(git status --porcelain=v1 --untracked-files=all).Count){throw 'Unexpected hosted comparison scope'}
foreach($k in 'RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER'){if([Environment]::GetEnvironmentVariable($k)){throw "Unexpected compiler override: $k"}}
git merge-base --is-ancestor $base $head; if($LASTEXITCODE -or (git rev-parse "$base^{tree}").Trim() -cne $bt){throw 'Not exact V316 ancestry'}
$export=Join-Path $env:RUNNER_TEMP 'nx317-perf-data'
[void](New-Item -ItemType Directory -Path $export)
$baselinePath=Join-Path $env:RUNNER_TEMP 'nx317-source-v316'
if(Test-Path -LiteralPath $baselinePath){throw 'Fresh baseline source required'}
git -c core.autocrlf=false worktree add --detach $baselinePath $base; if($LASTEXITCODE){throw 'Baseline checkout failed'}
if((git -C $baselinePath rev-parse HEAD).Trim() -cne $base -or (git -C $baselinePath rev-parse 'HEAD^{tree}').Trim() -cne $bt -or @(git -C $baselinePath status --porcelain).Count){throw 'Baseline not pristine'}
$dir='native/crates/nexora-host/src/tray/island'
$overlay=@("$dir/perf_316_scope.rs","$dir/perf_317_scope.rs","$dir/perf_qa.rs")
git -C $baselinePath restore "--source=$head" --staged --worktree -- $overlay; if($LASTEXITCODE){throw 'Exact test-only overlay failed'}
$changed=@(git -C $baselinePath diff --cached --name-only HEAD)
if($changed.Count -ne 3 -or @(Compare-Object $changed $overlay -CaseSensitive).Count){throw 'Unexpected baseline test overlay inventory'}
foreach($path in $overlay){if((git -C $baselinePath rev-parse ":$path").Trim() -cne (git rev-parse "${head}:$path").Trim()){throw 'Test overlay differs across arms'}}
git -C $baselinePath diff --cached --binary --no-ext-diff "--output=$(Join-Path $export 'overlay-v316.patch')" HEAD
if($LASTEXITCODE){throw 'Could not materialize baseline overlay'}
. (Join-Path $PSScriptRoot '../island316/process.ps1')
$originalAppData=$env:LOCALAPPDATA;if(!$originalAppData){throw 'Missing compiler profile'}
$trees=@{v316=$base;cand=$head};$src=@{v316=$baselinePath;cand=$root};$exes=@{};$bins=@{};$geometry=$null
Add-Type -AssemblyName System.Windows.Forms
$rect=[Windows.Forms.Screen]::PrimaryScreen.Bounds
$plan=(powercfg /getactivescheme|Out-String).Trim();if($LASTEXITCODE){$plan='UNAVAILABLE'}
@{candidate=$head;tree=(git rev-parse 'HEAD^{tree}').Trim();v316=$base;v316_tree=$bt;branch=$env:GITHUB_REF;run=$env:GITHUB_RUN_ID;attempt=$env:GITHUB_RUN_ATTEMPT;
  runner_image=$env:ImageOS;image_version=$env:ImageVersion;os=[Environment]::OSVersion.VersionString;compiler=(rustc +1.100.1 -Vv|Out-String).Trim();cargo=(cargo +1.100.1 -V);
  capture='OFF';power_plan=$plan;screen=@{width=$rect.Width;height=$rect.Height};order='AB/BA/BA/AB';warmup='one full expand-close per fresh process';
  phase_counts=@{open_close=100;tabs=50;reversal=12;additional_routes=5;cycles_per_route=5;expanded_rgb08_ms=5500;expanded_rgb09_ms=5500};
  measure='own successful presents, process user/kernel CPU and 500 ms process resources; inclusive wall interval not display FPS';
  acceptance='four paired deltas untrimmed; flag median CPU/op >5% or p95 >1ms plus p99/max and resources for inspection; no automatic artistic PASS';physical='NOT_RUN'
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $export 'environment.json') -Encoding utf8
foreach($v in 'v316','cand'){
    $target=Join-Path $env:RUNNER_TEMP "nx317-target-$v"
    if(Test-Path -LiteralPath $target){throw 'Fresh target required'}
    Push-Location -LiteralPath $src[$v]
    try{
        $old=[Environment]::GetEnvironmentVariable('CARGO_INCREMENTAL','Process')
        try{
            $env:CARGO_INCREMENTAL='0'
            $messages=@(cargo +1.100.1 test --release --no-run --locked --offline --manifest-path native/media-experiment/Cargo.toml --bin nexora-host --target x86_64-pc-windows-msvc --target-dir $target --message-format=json --color never)
            $rc=$LASTEXITCODE
        }finally{[Environment]::SetEnvironmentVariable('CARGO_INCREMENTAL',$old,'Process')}
        if($rc){$messages|Out-Host;throw "Build failed for $v"}
        $exe=Resolve-OwnedTestExecutable $messages $src[$v] $target
        $bins[$v]=@{sha256=(Get-FileHash $exe.FullName -Algorithm SHA256).Hash.ToLowerInvariant();bytes=$exe.Length;commit=$trees[$v]}
        $exes[$v]=$exe
    }finally{Pop-Location}
}
$bins | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $export 'binaries.json') -Encoding utf8
$group='final';$a='v316';$b='cand'
    foreach($pair in 'ab1','ba1','ba2','ab2') {
        $order=if($pair.StartsWith('ab')){$a,$b}else{$b,$a}
        foreach($v in $order) {
            $slot="$group-$pair"
            $profile=Join-Path $env:RUNNER_TEMP "nx317-profile-$slot-$v"
            $text=Invoke-OwnedPerfBinary $exes[$v] $src[$v] $profile $v $slot
            if($env:LOCALAPPDATA -cne $originalAppData -or (Get-FileHash $exes[$v].FullName).Hash.ToLowerInvariant() -cne $bins[$v].sha256){throw 'Driver profile or test executable changed'}
            if($text -cnotmatch "NX317_PERF_SOURCE slot=$slot variant=$v commit=$($trees[$v]) tree=[0-9a-f]{40} run_sha=$head" -or
               $text -cnotmatch 'NX315_PERF_PASS cycles=100 tabs=50 reversals=12 presents=\d+ desktop=NOT_CAPTURED providers=OFF capture=OFF' -or
               $text -cnotmatch 'NX317_ADDITIONAL_WORK routes=5 cycles_each=5 rgb08_ms=5500 rgb09_ms=5500 capture=OFF providers=OFF' -or
               $text -cnotmatch 'test result: ok\. 1 passed; 0 failed' -or
               $text -cnotmatch 'NX315_PERF_GEOMETRY dpi=(\d+) compact=(\d+x\d+) expanded=(\d+x\d+)'){throw "Incomparable run $slot $v"}
            $now=$Matches[0]; if($geometry -and $geometry -cne $now){throw 'Viewport/DPI mismatch'}; $geometry=$now
        }
    }
python tests/benchmark/island317/analyze.py $export; if($LASTEXITCODE){throw 'Independent raw reduction failed'}
& {
    $timedExport=$export
    $export=Join-Path $env:RUNNER_TEMP 'nx316-soak-data'
    [void](New-Item -ItemType Directory -Path $export)
    $profile=Join-Path $env:RUNNER_TEMP 'nx316-soak-child'
    $hash=(Get-FileHash $exes['cand'].FullName).Hash.ToLowerInvariant()
    if($hash -cne $bins['cand'].sha256){throw 'Candidate binary changed before soak'}
    $text=Invoke-OwnedPerfBinary $exes['cand'] $root $profile 'cand' 'soak'
    $end=Get-Content -LiteralPath (Join-Path $export 'final.txt') -Raw
    if($end -cnotmatch '^NX316_SOAK_COMPLETE duration_ms=(\d+) cycles=30 layouts=10/10/10 presents=\d+ own_window_closed=YES capture=OFF providers=OFF\s*$' -or [long]$Matches[1] -lt 900000 -or [long]$Matches[1] -ge 913000 -or
       $text -cnotmatch 'test result: ok\. 1 passed; 0 failed'){throw 'Unfinished bounded soak'}
    if($env:LOCALAPPDATA -cne $originalAppData){throw 'Driver profile changed'}
    python tests/benchmark/island316/soak_summary.py $export; if($LASTEXITCODE){throw 'Invalid raw soak trace'}
    @{candidate=$head;tree=(git rev-parse 'HEAD^{tree}').Trim();exe_sha256=$hash;physical='NOT_RUN';scope='900 s synthetic hosted own Island; numeric only; not a long-term leak test'}|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $export 'manifest.json') -Encoding utf8
    $export=$timedExport
}
